using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;

namespace Buffered.UI;

/// <summary>The Duck button of a sound item: asks for the settings and writes the volume keyframes (see <see cref="Ducking"/>).</summary>
public partial class AdvancedEditor
{
    private static double _duckSensitivity = 5, _duckAmount = -15, _duckFade = 0.6;   // remembered while the app is open, as other editors do

    private void Duck_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } sid || _h.Current.Find(sid) is not { Kind: ItemKind.Audio } music) return;
        var p = _h.Current;
        int musicLane = p.TrackOf(sid);
        // what it ducks under: every other sound that is heard, by default (as Premiere ducks music against dialogue and effects)
        var lanes = Enumerable.Range(0, p.Tracks.Count).Where(i => i != musicLane && p.Tracks[i].IsHeardIn(p) && p.Tracks[i].Items.Any(x => x.Kind == ItemKind.Audio)).ToList();
        if (lanes.Count == 0) { StatusText.Text = "There is no other sound to duck under"; return; }

        var win = new Window { Title = "Duck the music", Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock { Text = "Duck the music", FontSize = 18, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = "Turns this sound down while the lanes ticked below are loud, with volume keyframes you can still change. Generating again replaces them.", TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 10) });
        stack.Children.Add(new TextBlock { Text = "Duck under", Opacity = 0.75, Margin = new Thickness(0, 4, 0, 4) });
        var boxes = lanes.Select(i => new CheckBox { Content = p.Tracks[i].Name, IsChecked = true, Tag = i, Margin = new Thickness(0, 0, 0, 4) }).ToList();
        foreach (var b in boxes) stack.Children.Add(b);
        (Slider, TextBlock) Row(string label, double min, double max, double value, Func<double, string> show)
        {
            var val = new TextBlock { Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Right };
            var dock = new DockPanel { Margin = new Thickness(0, 12, 0, 2) }; DockPanel.SetDock(val, Dock.Right); dock.Children.Add(val); dock.Children.Add(new TextBlock { Text = label });
            var s = new Slider { Minimum = min, Maximum = max, Value = value };
            s.ValueChanged += (_, _) => val.Text = show(s.Value); val.Text = show(value);
            stack.Children.Add(dock); stack.Children.Add(s);
            return (s, val);
        }
        var (sens, _) = Row("Sensitivity (how loud the other sound must be)", 1, 10, _duckSensitivity, v => $"{v:0}");
        var (amount, _) = Row("Duck by", -30, -3, _duckAmount, v => $"{v:0} dB");
        var (fade, _) = Row("Fades", 0.1, 2, _duckFade, v => $"{v:0.0} s");

        var go = new Button { Content = "Generate keyframes", Height = 36, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.FindResource("PrimaryButton") };
        var cancel = new Button { Content = "Cancel", Height = 36, MinWidth = 84 };
        bool ok = false;
        go.Click += (_, _) => { ok = true; win.DialogResult = true; };
        cancel.Click += (_, _) => win.DialogResult = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(go); buttons.Children.Add(cancel); stack.Children.Add(buttons);
        win.Content = stack;
        win.ShowDialog();
        if (!ok) return;
        _duckSensitivity = sens.Value; _duckAmount = amount.Value; _duckFade = fade.Value;

        var under = boxes.Where(b => b.IsChecked == true).Select(b => (int)b.Tag).ToList();
        var others = new List<Ducking.Other>();
        int missing = 0;
        foreach (var i in under)
            foreach (var x in p.Tracks[i].Items.Where(x => x.Kind == ItemKind.Audio))
            {
                if (TimelineView.Waveforms.TryGetValue($"{x.Source}#{x.Stream}", out var bins))
                    others.Add(new Ducking.Other(x.Start, x.Length, x.SourceIn, x.Props.Speed, bins, TimelineView.WaveBinSeconds, x.Props.Volume));
                else missing++;
            }
        if (others.Count == 0) { StatusText.Text = "The other sound is still being read: try again in a moment"; return; }
        var keys = Ducking.Keys(music, others, _duckSensitivity, _duckAmount, _duckFade);
        _h.Apply(_h.Current.SetProps(sid, o => o.WithFrames(KeyProp.Volume, keys.ToImmutableList())));
        AfterEdit(); ShowProps();
        int dips = keys.Count(k => k.Value < music.Props.Volume - 1e-6) / 2;
        StatusText.Text = keys.Count == 0 ? "The other sound never gets loud enough to duck under (try a higher sensitivity)"
            : $"Ducked {dips} time{(dips == 1 ? "" : "s")} under the other sound{(missing > 0 ? $" ({missing} sound{(missing == 1 ? " was" : "s were")} still being read and left out)" : "")}";
    }
}
