using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Buffered.UI;

/// <summary>
/// The advanced editor: a timeline with tracks you can cut, trim, move and delete items on, with undo and redo, a live picture of what is under the playhead, and a panel for the
/// selected item's opacity, volume, fades and speed. The edit itself is a <see cref="Project"/> (see TimelineModel.cs); this class connects it to the screen and to playback.
/// </summary>
public partial class AdvancedEditor : UserControl
{
    private const string Hint = "Space plays · S cuts · Delete removes · C razor · Ctrl+D duplicates · Q W trim to the playhead · Shift+wheel scrolls the lanes · M marks · L loops";

    public event Action? CloseRequested;

    private EditHistory _h = new(Project.Empty());
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private double _t, _baseT;
    private bool _playing, _videoPlaying, _uiBusy;
    private Guid? _selected;
    private string? _src;
    private double _pendingPos, _lastSpeed = 1;
    private TimelineMixer _mixer = new();
    private readonly List<string> _pcmFiles = new();
    private bool _seekHold;                // the picture was paused for a jump of the playhead: it shows the last picture until the new one is ready
    private bool _waiting;                 // playing, but the clocks are held until the picture has caught up
    private double _waitFor;               // where the picture must be before they go on
    private long _waitSince;
    private int _openId;
    private readonly List<string> _thumbDirs = new();
    private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private double _lastExpected;
    private bool _deferSync, _loop;
    private long _propsShownAt;

    public AdvancedEditor()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Tick();
        // the player only shows a picture for a new spot after it has run for a moment: after a jump while paused it is started briefly, then held at the spot
        _frameTimer.Tick += (_, _) =>
        {
            _frameTimer.Stop(); _frameTimer.Interval = TimeSpan.FromMilliseconds(130);
            if (_playing || !_videoPlaying) return;
            try { Video.Pause(); Video.Position = TimeSpan.FromSeconds(_lastExpected); } catch (InvalidOperationException) { }
            _videoPlaying = false;
        };
        Tl.SeekRequested += t => SetTime(t, true);
        Tl.SelectionChanged += id => { _selected = id; ShowProps(); RenderOverlay(); };
        InitMedia();
        InitProject();
        InitMore();
        InitEffects();
        InitScrub();
        Tl.Changing += p => { Tl.Project = p; PushLanesOf(p); Sync(false); };
        Tl.Committed += p => { _h.Apply(Magnetic(p)); AfterEdit(); };
        Tl.CutMade += p => { _h.Apply(p); AfterEdit(); };
        Tl.LaneFlagToggled += (lane, flag) =>
        {
            _h.Apply(_h.Current.SetTrack(lane, tr => flag == TimelineView.LaneFlag.Lock ? tr with { Locked = !tr.Locked }
                : flag == TimelineView.LaneFlag.Solo ? tr with { Solo = !tr.Solo }
                : tr.Kind == TrackKind.Audio ? tr with { Muted = !tr.Muted } : tr with { Hidden = !tr.Hidden }));
            AfterEdit();
        };
        Tl.LaneMenuRequested += lane =>
        {
            var menu = new ContextMenu();
            AddLaneItems(menu);
            if (lane >= 0 && lane < _h.Current.Tracks.Count)
            {
                var track = _h.Current.Tracks[lane];
                menu.Items.Add(new Separator());
                var remove = new MenuItem { Header = $"Remove the {track.Name} lane", IsEnabled = track.Items.IsEmpty, ToolTip = track.Items.IsEmpty ? null : "Only an empty lane can be removed" };
                remove.Click += (_, _) => { _h.Apply(_h.Current.RemoveTrack(lane)); AfterEdit(); };
                menu.Items.Add(remove);
            }
            menu.IsOpen = true;
        };
        Tl.ItemMenuRequested += id => ShowItemMenu();
        Tl.KeyframeMenuRequested += ShowKeyframeMenu;
        Tl.ViewChanged += UpdateScroll;
        Tl.SizeChanged += (_, _) => UpdateScroll();
        SizeChanged += (_, _) => UpdateScroll();
        PreviewKeyDown += Editor_KeyDown;
    }

    // ---- opening

    public async void Open(ClipItem clip)
    {
        Release(); _hasSession = true; StartPanel.Visibility = Visibility.Collapsed;
        TitleText.Text = clip.Label;
        using var openJob = Job("Opening…");
        double dur = await Media.GetPictureSecondsAsync(clip.Path) ?? 0;   // the picture's length, which the clip and all its sound items share
        if (dur <= 0) { StatusText.Text = "Couldn't read this clip's length"; return; }
        TimelineView.SourceLengths[clip.Path] = dur;
        if (File.Exists(ClipNames.StemsPath(clip.Path))) TimelineView.SourceLengths[ClipNames.StemsPath(clip.Path)] = dur;   // the sound file is as long as the clip: remembered with the edit so trims stay inside it

        var tracks = new List<(TrackKind, string)> { (TrackKind.Video, "Overlay"), (TrackKind.Video, "Video") };
        string stems = ClipNames.StemsPath(clip.Path);
        List<StemTrack> names = File.Exists(stems) ? await Media.ReadStemTracksAsync(stems) : new();
        if (names.Count > 0) tracks.AddRange(names.Select(n => (TrackKind.Audio, n.Name)));
        else tracks.Add((TrackKind.Audio, "Sound"));
        var p = Project.Empty(tracks.ToArray());

        var link = Guid.NewGuid();
        p = p.Add(1, new TimelineItem(Guid.NewGuid(), ItemKind.Video, clip.Path, 0, dur, 0, new ItemProps(), link, clip.Label))!;
        if (names.Count > 0)
            for (int i = 0; i < names.Count; i++)
                p = p.Add(2 + i, new TimelineItem(Guid.NewGuid(), ItemKind.Audio, stems, 0, dur, 0, new ItemProps(), link, $"{clip.Label} - {names[i].Name}", i))!;
        else
            p = p.Add(2, new TimelineItem(Guid.NewGuid(), ItemKind.Audio, clip.Path, 0, dur, 0, new ItemProps(), link, $"{clip.Label} - Sound"))!;

        _h = new EditHistory(p);
        _aspectSet = false; ShowAspect(); FillMedia();
        _mixer = new TimelineMixer(); _ = _mixer.PrepareAsync();
        _t = 0; _selected = null; Tl.Selected = null;
        Tl.Project = p; Tl.Playhead = 0;
        AfterEdit();
        Tl.ZoomToFit(p.Duration);
        Sync(true);
        Focus();
        int open = ++_openId;
        _ = BeginProjectAsync(clip);
        _ = PrepareSoundAsync(clip.Path, names.Count > 0 ? stems : null, Math.Max(1, names.Count), open);
        _ = PrepareSmoothCopyAsync(clip.Path, open);
        _ = MakeThumbsAsync(clip.Path, open);
    }

    /// <summary>Pictures along a video item, made once per source (quick: only keyframes are decoded).</summary>
    private async Task MakeThumbsAsync(string path, int open)
    {
        if (TimelineView.Thumbs.ContainsKey(path)) return;
        using var job = Job("Making pictures for the timeline…");
        var made = await Media.MakeThumbsAsync(path);
        if (made is null) return;
        if (open != _openId && open != 0) { try { Directory.Delete(made.Value.Dir, true); } catch { } return; }
        _thumbDirs.Add(made.Value.Dir);
        TimelineView.Thumbs[path] = new TimelineView.ThumbSet { Dir = made.Value.Dir, Times = made.Value.Times };
        Tl.InvalidateVisual();
    }

    /// <summary>Turns the clip's sound tracks into files the mixer can read. Until they are ready the picture plays without them.</summary>
    private async Task PrepareSoundAsync(string clip, string? stems, int count, int open)
    {
        StatusText.Text = "Preparing the sound…";
        using var job = Job("Preparing the sound…");
        double offset = stems is not null && File.Exists(clip) ? await Media.StemsOffsetAsync(clip, stems) : 0;
        var files = await Media.DecodeTracksAsync(clip, stems, count, offset);
        if (open != _openId) { if (files is not null) foreach (var f in files) Media.TryDeleteFile(f); return; }
        if (files is null)
        {
            string what = Path.GetFileName(stems ?? clip);
            StatusText.Text = $"The sound of {what} could not be read" + (Path.GetExtension(what).ToLowerInvariant() is ".ogg" or ".wav" or ".mp3" or ".flac" ? $" (this version of Buffered's video tools can't open {Path.GetExtension(what)} files yet)" : "");
            return;
        }
        for (int i = 0; i < files.Count; i++) { _pcmFiles.Add(files[i]); _mixer.AddSource($"{stems ?? clip}#{i}", files[i]); _ = DrawWaveAsync($"{stems ?? clip}#{i}", files[i]); }
        StatusText.Text = Hint;
        PushLanes();
        if (_playing) _mixer.Play(_t);
    }

    /// <summary>A long clip seeks slowly as the recorder made it; the smooth copy (made once and kept) does not. Used as soon as it exists.</summary>
    private async Task PrepareSmoothCopyAsync(string clip, int open)
    {
        if (ScrubCache.Existing(clip) is not null) { ForceReload(clip); return; }
        using var job = Job("Making a smooth copy for scrubbing…");
        string? made = await ScrubCache.EnsureAsync(clip);
        if (made is not null && open == _openId) ForceReload(clip);
    }

    private void ForceReload(string clip) { if (_src == clip && !_playing) { _src = null; Sync(true); } }

    /// <summary>Reads a decoded sound file once and keeps how loud it is every hundredth of a second, for drawing on the items.</summary>
    private async Task DrawWaveAsync(string key, string pcm)
    {
        using var job = Job("Drawing the sound waves…");
        var wave = await Task.Run(() =>
        {
            try
            {
                using var fs = new FileStream(pcm, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
                int binFrames = (int)(TimelineMixer.Rate * TimelineView.WaveBinSeconds);
                var bins = new float[fs.Length / 4 / binFrames + 1];
                var buf = new byte[binFrames * 4];
                for (int b = 0; b < bins.Length; b++)
                {
                    int got = 0; while (got < buf.Length) { int n = fs.Read(buf, got, buf.Length - got); if (n <= 0) break; got += n; }
                    if (got == 0) break;
                    int peak = 0;
                    for (int i = 0; i + 1 < got; i += 2) { int v = Math.Abs((int)BitConverter.ToInt16(buf, i)); if (v > peak) peak = v; }
                    bins[b] = peak / 32768f;
                }
                return bins;
            }
            catch (IOException) { return null; }
        });
        if (wave is null) return;
        TimelineView.Waveforms[key] = wave;
        Tl.InvalidateVisual();
    }

    private void PushLanes() => PushLanesOf(_h.Current);

    private void PushLanesOf(Project proj)
    {
        var lanes = proj.Tracks.Where(t => t.IsHeardIn(proj))
            .SelectMany(t => t.Items).Where(i => i.Kind == ItemKind.Audio)
            .Select(i => new TimelineMixer.Lane($"{i.Source}#{i.Stream}", i.Start, i.SourceIn, i.Length, i.Props.Speed, (float)i.Props.Volume, i.Fades.In, i.Fades.Out, i.Props.HasKeys(KeyProp.Volume) ? i.Props.FramesOf(KeyProp.Volume).ToArray() : null, i.Props)).ToArray();
        _mixer.SetLanes(lanes);
    }

    public void Release()
    {
        _timer.Stop(); _playing = false; _videoPlaying = false; _clock.Reset();
        try { Video.Stop(); Video.Close(); Video2.Stop(); Video2.Close(); } catch (InvalidOperationException) { }
        _src = null; _src2 = null; _v2Playing = false; _waiting = false; _seekHold = false; CancelScrub(); _openId++; _savedProject = null; _hasSession = false;
        _mixer.Dispose();
        foreach (var f in _pcmFiles) Media.TryDeleteFile(f);
        _pcmFiles.Clear();
        TimelineView.Thumbs.Clear();
        Overlay.Children.Clear(); _layer.Clear(); _pictures.Clear(); _scaleHandle = null;
        foreach (var d in _thumbDirs) { try { Directory.Delete(d, true); } catch (IOException) { } }
        _thumbDirs.Clear();
    }

    // ---- editing

    private void AfterEdit()
    {
        var p = _h.Current;
        Tl.Project = p;
        Tl.SetSelection(Tl.Selection.Where(i => p.Find(i) is not null).ToList());
        _selected = Tl.Selected;
        UndoButton.IsEnabled = _h.CanUndo; RedoButton.IsEnabled = _h.CanRedo;
        UnlinkButton.IsEnabled = _selected is { } id && p.Find(id)?.LinkId is not null;
        LinkButton.IsEnabled = CanLink(p, Tl.Selection.ToList());
        _t = Math.Min(_t, p.Duration);
        PushLanes();
        ShowProps(); ShowClock(); UpdateScroll();
        Sync(true);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) { _h.Undo(); AfterEdit(); }
    private void Redo_Click(object sender, RoutedEventArgs e) { _h.Redo(); AfterEdit(); }

    private void Razor_Click(object sender, RoutedEventArgs e) { Tl.Razor = RazorButton.IsChecked == true; Focus(); }

    private void Split_Click(object sender, RoutedEventArgs e) => SplitAtPlayhead();

    private void SplitAtPlayhead()
    {
        var p = _h.Current;
        var targets = Tl.Selection.Where(id => p.Find(id) is { } i && _t > i.Start && _t < i.End).ToList();
        if (Tl.Selection.Count == 0) { StatusText.Text = "Select what to cut first (the razor cuts whatever you click)"; return; }
        if (targets.Count == 0) { StatusText.Text = "Move the playhead over a selected item first"; return; }
        p = p.SplitMany(targets, _t);
        _h.Apply(p);
        AfterEdit();
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected(false);

    private void DeleteSelected(bool ripple)
    {
        if (Tl.Selection.Count == 0) { StatusText.Text = "Click an item to select it first"; return; }
        ripple ^= RippleToggle.IsChecked == true;   // with Magnetic on, Delete closes the gap and Shift+Delete leaves it
        _h.Apply(Magnetic(_h.Current.DeleteMany(Tl.Selection.ToList(), ripple)));
        Tl.Selected = null; _selected = null;
        AfterEdit();
    }

    /// <summary>Two or more items that are not already all in the same group.</summary>
    private static bool CanLink(Project p, IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count < 2) return false;
        var links = ids.Select(i => p.Find(i)?.LinkId).ToList();
        return !(links[0] is not null && links.All(l => l == links[0]));
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        var chosen = Tl.Selection.ToList();
        if (!CanLink(_h.Current, chosen)) { StatusText.Text = "Select two or more items (Ctrl+click or drag a box around them) to link them"; return; }
        _h.Apply(_h.Current.Link(chosen)); AfterEdit();
        StatusText.Text = $"Linked {chosen.Count} items: they now move, trim and cut together";
    }

    private void Unlink_Click(object sender, RoutedEventArgs e)
    {
        var p = _h.Current;
        foreach (var id in Tl.Selection) p = p.Unlink(id);
        _h.Apply(p); AfterEdit();
        StatusText.Text = "Unlinked: they can now be moved, cut and deleted separately";
    }

    /// <summary>The menu of an item on the timeline (right click): link and unlink, delete.</summary>
    private void ShowItemMenu()
    {
        var p = _h.Current;
        var chosen = Tl.Selection.ToList();
        bool anyLinked = chosen.Any(i => p.Find(i)?.LinkId is not null);
        bool canLink = CanLink(p, chosen);
        var menu = new ContextMenu();
        void Add(string text, Action act, bool enabled = true) { var m = new MenuItem { Header = text, IsEnabled = enabled }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        Add("Unlink: separate the picture and its sound", () => Unlink_Click(this, new RoutedEventArgs()), anyLinked);
        Add("Link the selected items together (Ctrl+L)", () => Link_Click(this, new RoutedEventArgs()), canLink);
        var video = chosen.Count == 1 && p.Find(chosen[0]) is { Kind: ItemKind.Video } v && _t >= v.Start && _t < v.End ? v : null;
        Add("Freeze frame: hold this picture for 2 seconds", () => _ = FreezeFrameAsync(video!), video is not null);
        menu.Items.Add(new Separator());
        Add("Delete", () => DeleteSelected(false));
        menu.IsOpen = true;
    }

    /// <summary>Takes the picture the playhead is on in a video and lays it over the timeline as a still for 2 seconds, the same size and place as the video.</summary>
    private async Task FreezeFrameAsync(TimelineItem v)
    {
        double at = _t;
        using var job = Job("Freezing the frame…");
        string? jpg = await Media.FreezeFrameAsync(v.Source, v.SourceIn + v.Props.SourceAt(at - v.Start));
        if (jpg is null) { StatusText.Text = "Couldn't take that picture from the video"; return; }
        var props = new ItemProps(Scale: v.Props.Scale * 2.5, PosX: v.Props.PosX, PosY: v.Props.PosY, Rotation: v.Props.Rotation);   // a picture at scale 1 covers 40% of the width, so 2.5 times that fills the frame
        var item = new TimelineItem(Guid.NewGuid(), ItemKind.Image, jpg, 0, 2, at, props, null, "Freeze frame");
        _h.Apply(PlaceOrCreate(_h.Current, TrackKind.Video, item, true, "Overlay"));
        AfterEdit();
    }

    /// <summary>The time of the cut a transition would go on: where the selected item meets another, or failing that the cut nearest the playhead.</summary>
    private double? CutTime()
    {
        var p = _h.Current;
        if (_selected is { } id && p.Find(id) is { } it)
        {
            foreach (var other in p.Items.Where(o => o.Id != id))
            {
                if (Math.Abs(other.End - it.Start) < 0.03) return it.Start;
                if (Math.Abs(other.Start - it.End) < 0.03) return it.End;
            }
            return it.Start;
        }
        var edges = p.Items.SelectMany(i => new[] { i.Start, i.End }).Where(t => t > 0.001).OrderBy(t => Math.Abs(t - _t)).ToList();
        return edges.Count > 0 && Math.Abs(edges[0] - _t) < 1 ? edges[0] : null;
    }

    private void Transition_Click(object sender, RoutedEventArgs e)
    {
        double at = CutTime() ?? _t;
        var menu = new ContextMenu { PlacementTarget = TransitionButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Add(string text, double seconds) { var m = new MenuItem { Header = text }; m.Click += (_, _) => { _h.Apply(_h.Current.TransitionAt(at, seconds)); AfterEdit(); }; menu.Items.Add(m); }
        void Dissolve(string text, double seconds)
        {
            var m = new MenuItem { Header = text };
            m.Click += (_, _) =>
            {
                var (next, changed) = _h.Current.CrossDissolveAt(at, seconds);
                if (changed == 0) { StatusText.Text = "No extra footage before this cut to dissolve with (a clip that was cut from a longer one has it), or nothing meets here"; return; }
                _h.Apply(next); AfterEdit();
            };
            menu.Items.Add(m);
        }
        foreach (var preset in TransitionPresets)
        {
            var m = new MenuItem { Header = $"{preset.Name} ({preset.Seconds:0.#} s)" };
            var chosen = preset; m.Click += (_, _) => AddTransition(chosen);
            menu.Items.Add(m);
        }
        menu.Items.Add(new Separator());
        Dissolve("Cross-dissolve (moves the next clip earlier), quick (0.5 s)", 0.5);
        Dissolve("Cross-dissolve (moves the next clip earlier), smooth (1 s)", 1.0);
        menu.Items.Add(new Separator());
        Add("Remove the fades at this cut", 0);
        menu.IsOpen = true;
    }

    /// <summary>The "add a lane" choices, for the Add lane button and for a right click on the lane names.</summary>
    private void AddLaneItems(ItemsControl menu)
    {
        void Add(string header, TrackKind kind, string name)
        {
            var m = new MenuItem { Header = header };
            m.Click += (_, _) => { var p = _h.Current; _h.Apply(p.AddTrack(kind, $"{name} {p.Tracks.Count(t => t.Kind == kind) + 1}")); AfterEdit(); };
            menu.Items.Add(m);
        }
        Add("Add a picture lane (above the others)", TrackKind.Video, "Video");
        Add("Add a text lane", TrackKind.Text, "Text");
        Add("Add an effect lane (transitions, shake)", TrackKind.Effect, "Effects");
        Add("Add a sound lane", TrackKind.Audio, "Sound");
    }

    private void AddLane_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        AddLaneItems(menu);
        menu.PlacementTarget = (UIElement)sender; menu.IsOpen = true;
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Tl.ZoomToFit(_h.Current.Duration);

    // ---- zoom and scroll

    private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_uiBusy) return;
        Tl.PixelsPerSecond = 2 * Math.Pow(300, ZoomSlider.Value);
    }

    /// <summary>The timeline is as tall as its lanes need (and no more than about 45% of the window), so the picture gets the rest.</summary>
    private void SizeTimeline()
    {
        // a steady share of the window, whatever the lanes are doing: more or taller lanes scroll (Shift + wheel) instead of pushing the picture around
        TimelineCard.Height = Math.Clamp(ActualHeight * 0.36, 262, 440);
    }

    private void UpdateScroll()
    {
        SizeTimeline();
        _uiBusy = true;
        try
        {
            ZoomSlider.Value = Math.Clamp(Math.Log(Tl.PixelsPerSecond / 2) / Math.Log(300), 0, 1);
            double span = Math.Max(_h.Current.Duration + 5, Tl.VisibleSeconds);
            HScroll.Margin = new Thickness(Tl.HeaderPixels, 0, 0, 0);
            HScroll.Minimum = 0; HScroll.Maximum = Math.Max(0, span - Tl.VisibleSeconds);
            HScroll.ViewportSize = Tl.VisibleSeconds; HScroll.LargeChange = Tl.VisibleSeconds * 0.8; HScroll.SmallChange = Tl.VisibleSeconds * 0.1;
            HScroll.Value = Math.Min(Tl.ScrollTime, HScroll.Maximum);
        }
        finally { _uiBusy = false; }
    }

    private void HScroll_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiBusy) Tl.ScrollTime = HScroll.Value;
    }

}
