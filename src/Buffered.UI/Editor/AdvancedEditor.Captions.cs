using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Buffered.UI;

/// <summary>Auto captions: the speech on the sound lanes the user picks becomes short captions, timed to the words, one caption lane (and colour) for each voice.</summary>
public partial class AdvancedEditor
{
    private bool _captioning;

    // a colour for each voice, so it is clear who says what: white, then yellow, cyan, pink
    private static readonly string[] CaptionColours = { "#FFFFFF", "#FFD84D", "#6FE3FF", "#FF8AD8" };

    private void AutoCaptions_Click(object sender, RoutedEventArgs e) => _ = AutoCaptionsAsync();

    private async Task AutoCaptionsAsync()
    {
        if (_captioning) return;
        var project = _h.Current;
        // the sound lanes that have something on them, named after what they hold (a clip's lanes are "Game", "Mic", "Discord"…)
        var lanes = project.Tracks.Where(t => t.Kind == TrackKind.Audio && t.Items.Count > 0).Select(t => (Track: t, Name: VoiceName(t))).ToList();
        if (lanes.Count == 0) { StatusText.Text = "Put a clip with sound on the timeline first"; return; }
        if (AskVoices(lanes.Select(l => l.Name).ToList()) is not { } answer || answer.Voices.Count == 0) return;
        var (picked, look) = answer;

        if (!Whisper.Ready && Dialogs is not null
            && !await Dialogs.ConfirmAsync("Download the speech recogniser?", $"Auto captions recognise speech on this PC with whisper.cpp; nothing is sent anywhere. It needs a one-time download of about {Whisper.DownloadMb} MB (from GitHub and Hugging Face).", "Download"))
            return;

        _captioning = true;
        CaptionsButton.IsEnabled = false;
        string work = Path.Combine(Path.GetTempPath(), "Buffered", "captions_" + Guid.NewGuid().ToString("N"));
        var progress = new ExportProgress(Window.GetWindow(this), "Auto captions", "Getting ready…");
        var cts = new CancellationTokenSource();
        progress.CancelRequested += () => cts.Cancel();
        void Report(double f, string what) => progress.Dispatcher.BeginInvoke(() => progress.Report(Math.Clamp(f, 0, 0.99), what));

        // what to recognise: each picked lane's sound items, with their decoded sound
        var jobs = new List<(int Voice, TimelineItem Item, string Pcm)>();
        for (int v = 0; v < picked.Count; v++)
            foreach (var it in lanes[picked[v]].Track.Items.OrderBy(i => i.Start))
                if (_mixer.PathOf($"{it.Source}#{it.Stream}") is { } pcm) jobs.Add((v, it, pcm));
        if (jobs.Count == 0) { StatusText.Text = "The sound is still being prepared: try again in a moment"; _captioning = false; CaptionsButton.IsEnabled = true; return; }

        var run = Task.Run(async () =>
        {
            if (!Whisper.Ready) await Whisper.EnsureAsync(f => Report(f, $"Downloading the speech recogniser (about {Whisper.DownloadMb} MB, only this once)…"), cts.Token);
            Directory.CreateDirectory(work);
            var found = new List<(int Voice, Captions.Line Line)>();
            for (int j = 0; j < jobs.Count; j++)
            {
                var (voice, it, pcm) = jobs[j];
                string name = lanes[picked[voice]].Name;
                Report((double)j / jobs.Count, $"Listening to {name}…");
                string wav = Path.Combine(work, $"part{j}.wav");
                Captions.WriteWav16k(pcm, it.SourceIn, it.SourceOut - it.SourceIn, wav);
                string json = await Whisper.TranscribeAsync(wav, f => Report((j + f) / jobs.Count, $"Listening to {name}…"), cts.Token);
                // the words' times are in the sound file: put them on the timeline (a faster item says them sooner)
                double speed = Math.Max(0.05, it.Props.Speed);
                foreach (var line in Captions.Group(Captions.ParseWhisperJson(json)))
                {
                    double s = it.Start + line.Start / speed, e = Math.Min(it.End, it.Start + line.End / speed);
                    var words = line.Words?.Select(w => new Captions.Word(it.Start + w.Start / speed, Math.Min(e, it.Start + w.End / speed), w.Text)).ToList();
                    if (e - s > 0.05) found.Add((voice, line with { Start = s, End = e, Words = words }));
                }
            }
            return found;
        }, cts.Token);
        _ = run.ContinueWith(_ => progress.Dispatcher.BeginInvoke(progress.Close));
        progress.ShowDialog();

        try
        {
            var found = await run;
            int added = AddCaptionLanes(found, picked.Select(i => lanes[i].Name).ToList(), look);
            StatusText.Text = added == 0 ? "No speech was found on those lanes" : $"Added {added} captions. Click one to fix its words; drag its edges to change when it shows";
        }
        catch (OperationCanceledException) { Dialogs?.Toast("Auto captions cancelled"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or System.Net.Http.HttpRequestException or UnauthorizedAccessException)
        {
            Dialogs?.Toast("Auto captions failed", ex.Message.Length > 140 ? ex.Message[..140] + "…" : ex.Message, error: true);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (IOException) { }
            _captioning = false; CaptionsButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Each voice's captions go on a new text lane of their own at the top, in that voice's colour and the chosen look, sized and placed for the shape of the video.
    /// Each caption keeps when its words are said, so the look's highlight can follow the voice word by word.
    /// </summary>
    private int AddCaptionLanes(List<(int Voice, Captions.Line Line)> found, List<string> names, TextStyles.Look look)
    {
        if (found.Count == 0) return 0;
        bool tall = _aspect < 0.8;
        // in a tall video the captions sit above the bottom third, where the apps put their buttons and the description; in a wide one, near the bottom
        double size = tall ? 0.05 : 0.075, down = tall ? 0.66 : 0.82;
        var p = _h.Current;
        int added = 0;
        for (int v = names.Count - 1; v >= 0; v--)   // the first voice ends up on the top lane
        {
            var lines = found.Where(f => f.Voice == v).Select(f => f.Line).ToList();
            if (lines.Count == 0) continue;
            p = p.AddTrack(TrackKind.Text, names.Count == 1 ? "Captions" : $"Captions: {names[v]}");
            foreach (var l in lines)
            {
                string? words = l.Words is { Count: > 0 } ws ? Captions.EncodeWords(ws.Select(w => (Math.Max(0, w.Start - l.Start), Math.Max(0, w.End - l.Start)))) : null;
                var props = TextStyles.Apply(new ItemProps(Text: l.Text, PosY: down, Color: CaptionColours[v % CaptionColours.Length], Words: words), look, size);
                if (p.Add(0, new TimelineItem(Guid.NewGuid(), ItemKind.Text, "", 0, l.End - l.Start, l.Start, props, null, l.Text)) is { } next) { p = next; added++; }
            }
        }
        _h.Apply(p);
        AfterEdit();
        return added;
    }

    /// <summary>The name of what a sound lane holds: the part after " - " in its items' names ("VRChat - Mic" is "Mic"), or the lane's own name.</summary>
    private static string VoiceName(Track t)
    {
        var names = t.Items.Select(i => i.Label ?? "").Select(l => l.Contains(" - ") ? l[(l.LastIndexOf(" - ", StringComparison.Ordinal) + 3)..] : l).Where(n => n.Length > 0).ToList();
        return names.GroupBy(n => n).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? t.Name;
    }

    /// <summary>Asks which sound lanes to caption. The microphone is ticked to start with (or every lane except the game's when there is none).</summary>
    private (List<int> Voices, TextStyles.Look Look)? AskVoices(List<string> names)
    {
        var win = new Window { Title = "Auto captions", Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 400, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock { Text = "Caption which voices?", FontSize = 18, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = "Each one gets its own lane and colour. Captioning the game's sound usually picks up noise.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 10) });
        bool anyMic = names.Any(n => n.Contains("mic", StringComparison.OrdinalIgnoreCase));
        var boxes = names.Select(n => new CheckBox
        {
            Content = n, Margin = new Thickness(0, 4, 0, 4),
            IsChecked = names.Count == 1 || (anyMic ? n.Contains("mic", StringComparison.OrdinalIgnoreCase) : !n.Contains("game", StringComparison.OrdinalIgnoreCase)),
        }).ToList();
        foreach (var b in boxes) stack.Children.Add(b);
        stack.Children.Add(new TextBlock { Text = "Look", Margin = new Thickness(0, 14, 0, 4), Opacity = 0.75 });
        var looks = new ComboBox { Height = 34 };
        foreach (var l in TextStyles.Looks) looks.Items.Add(l.Name);
        looks.SelectedIndex = Math.Clamp(LastLook(), 0, TextStyles.Looks.Length - 1);
        stack.Children.Add(looks);
        stack.Children.Add(new TextBlock { Text = "You can change the look later: select a caption and pick another in the Text panel.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.6, Margin = new Thickness(0, 6, 0, 0) });
        (List<int>, TextStyles.Look)? result = null;
        var go = new Button { Content = "Make captions", Height = 36, MinWidth = 120, Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.FindResource("PrimaryButton") };
        var cancel = new Button { Content = "Cancel", Height = 36, MinWidth = 84 };
        go.Click += (_, _) => { result = (boxes.Select((b, i) => (b, i)).Where(x => x.b.IsChecked == true).Select(x => x.i).ToList(), TextStyles.Looks[Math.Max(0, looks.SelectedIndex)]); RememberLook(looks.SelectedIndex); win.DialogResult = true; };
        cancel.Click += (_, _) => win.DialogResult = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(go); buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        win.Content = stack;
        win.ShowDialog();
        return result;
    }

    private static string LookFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buffered", "caption-look.txt");
    private static int LastLook() { try { return File.Exists(LookFile) && int.TryParse(File.ReadAllText(LookFile).Trim(), out var i) ? i : 0; } catch (IOException) { return 0; } }
    private static void RememberLook(int i) { try { Directory.CreateDirectory(Path.GetDirectoryName(LookFile)!); File.WriteAllText(LookFile, i.ToString()); } catch (IOException) { } }
}
