using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Buffered.UI;

/// <summary>
/// Effect lanes: items that do not hold footage but act on the whole picture beneath them for a stretch of time (a transition over a cut, a shake).
/// This is the editor's side: adding them, their properties, and showing them on the preview. The export side is in <see cref="ExportGraph"/>.
/// </summary>
public partial class AdvancedEditor
{
    private const double ShakeSide = ExportGraph.ShakeSideShare, ShakeZoom = ExportGraph.ShakeZoomShare;

    private void InitEffects()
    {
        foreach (var (_, name) in Effects.All) EffectBox.Items.Add(name);
        foreach (var (_, name) in Transitions.Styles) StyleBox.Items.Add(name);
        foreach (var (_, name) in Transitions.Directions) DirectionBox.Items.Add(name);
        foreach (var (_, name) in TextAnimations.InChoices) AnimInBox.Items.Add(name);
        foreach (var (_, name) in TextAnimations.OutChoices) AnimOutBox.Items.Add(name);
        foreach (var hex in new[] { "#000000", "#FFFFFF", "#FF3B3B", "#FFD84D", "#4D9DFF", "#6BCB77", "#C77DFF" })
        {
            var sw = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand, Tag = hex,
                                  Background = (Brush)new BrushConverter().ConvertFromString(hex)!, BorderBrush = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)), BorderThickness = new Thickness(1) };
            sw.MouseLeftButtonDown += (_, _) => ApplyToSelection(o => o with { Color = hex, Effect = Effects.Canon(o.Effect) }, "transition colour");
            EffectSwatches.Children.Add(sw);
        }
    }

    /// <summary>Ready-made transitions: each is just a set of values for the same properties. The first is the default, a cross dissolve, as in other editors.</summary>
    private static readonly (string Name, string Style, string? Direction, string Colour, double Peak, double Hold, double Seconds)[] TransitionPresets =
    {
        ("Cross dissolve", Transitions.Dissolve, null, "#000000", 0.5, 0, 1.0),
        ("Push", Transitions.Push, Transitions.Left, "#000000", 0.5, 0, 0.5),
        ("Slide in", Transitions.Slide, Transitions.Left, "#000000", 0.5, 0, 0.5),
        ("Zoom in", Transitions.Zoom, null, "#000000", 0.5, 0, 0.5),
        ("Dip to black", Transitions.Dip, null, "#000000", 0.5, 0, 1.0),
        ("Dip to white", Transitions.Dip, null, "#FFFFFF", 0.5, 0, 1.0),
        ("White flash", Transitions.Dip, null, "#FFFFFF", 0.15, 0, 0.4),
        ("Blackout (holds in the dark)", Transitions.Dip, null, "#000000", 0.5, 0.4, 2.0),
    };

    /// <summary>Puts an effect on an effect lane (the first with room, or a new one) and selects it.</summary>
    private void AddEffectItem(string type, double start, double length, ItemProps? props = null)
    {
        start = Math.Max(0, start);
        var item = new TimelineItem(Guid.NewGuid(), ItemKind.Effect, "", 0, length, start, props ?? new ItemProps(Effect: type), null, Effects.NameOf(type));
        _h.Apply(PlaceOrCreate(_h.Current, TrackKind.Effect, item, true, "Effects"));
        AfterEdit();
        Tl.SetSelection(new[] { item.Id }); _selected = item.Id; ShowProps(); RenderOverlay();
        StatusText.Text = Effects.IsTransition(type) ? "Transition added over the cut: drag it or pull its edges to move it or change its length; its properties are on the right" : "Shake added at the playhead: drag it or pull its edges to move it or change its length";
    }

    /// <summary>A transition centred on a cut (the selected one, or the nearest to the playhead, or the playhead itself).</summary>
    private void AddTransition((string Name, string Style, string? Direction, string Colour, double Peak, double Hold, double Seconds) preset)
    {
        double at = CutTime() ?? _t;
        AddEffectItem(Effects.Transition, Math.Max(0, at - preset.Seconds / 2), preset.Seconds,
            new ItemProps(Effect: Effects.Transition, Color: preset.Colour, Peak: preset.Peak, Hold: preset.Hold, Style: preset.Style, Direction: preset.Direction));
    }

    private void TransitionStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiBusy || StyleBox.SelectedIndex < 0) return;
        string style = Transitions.Styles[StyleBox.SelectedIndex].Id;
        ApplyToSelection(o => o with { Style = style, Effect = Effects.Canon(o.Effect), Direction = o.Direction ?? Transitions.Left }, "transition style");
        ShowProps();
    }

    private void TransitionDirection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiBusy || DirectionBox.SelectedIndex < 0) return;
        string dir = Transitions.Directions[DirectionBox.SelectedIndex].Id;
        ApplyToSelection(o => o with { Direction = dir }, "transition direction");
    }

    /// <summary>Puts the selected transition centred on its cut, starting at it, or ending at it (as the alignment choices of other editors).</summary>
    private void TransitionAlign_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string how } || _selected is not { } id || _h.Current.Find(id) is not { Kind: ItemKind.Effect } fx) return;
        var p = _h.Current;
        double? cut = Transitions.CutFor(p, fx)?.In.Start ?? CutTime();
        if (cut is not { } c) { StatusText.Text = "There is no cut under this transition: drag it onto the place where two clips meet"; return; }
        double start = how switch { "start" => c, "end" => c - fx.Length, _ => c - fx.Length / 2 };
        int lane = p.Tracks.FindIndex(t => t.Items.Any(i => i.Id == id));
        var next = p.Move(id, lane, Math.Max(0, start));
        if (ReferenceEquals(next, p)) { StatusText.Text = "Something else on the effect lane is in the way"; return; }
        _h.Apply(next); AfterEdit();
    }

    private void EffectAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string type }) return;
        if (Effects.IsTransition(type)) AddTransition(TransitionPresets[0]); else AddEffectItem(type, _t, 0.5);   // a cross dissolve by default, as in other editors
    }

    private void EffectType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiBusy || EffectBox.SelectedIndex < 0) return;
        string type = Effects.All[EffectBox.SelectedIndex].Id;
        ApplyToSelection(o => o with { Effect = type }, "effect");
        ShowProps();
    }

    private void EffectAmount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EffectAmountValue is null) return;
        EffectAmountValue.Text = $"{EffectAmountSlider.Value:0}%";
        if (_uiBusy) return;
        ApplyToSelection(o => o with { Amount = EffectAmountSlider.Value / 100 }, "effect strength");
    }

    private void EffectShape_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PeakValue is null || HoldValue is null || PeakSlider is null || HoldSlider is null) return;
        PeakValue.Text = $"{PeakSlider.Value:0}% in"; HoldValue.Text = $"{HoldSlider.Value:0}%";
        if (_uiBusy) return;
        ApplyToSelection(o => o with { Peak = PeakSlider.Value / 100, Hold = HoldSlider.Value / 100, Effect = Effects.Canon(o.Effect) }, "transition shape");
    }

    /// <summary>Fills in the effect part of the properties panel.</summary>
    private void ShowEffectProps(TimelineItem it)
    {
        EffectBox.SelectedIndex = Array.FindIndex(Effects.All, e => e.Id == Effects.Canon(it.Props.Effect));
        bool transition = Effects.IsTransition(it.Props.Effect);
        Vis(transition, TransitionProps);
        string style = Transitions.StyleOf(it.Props);
        StyleBox.SelectedIndex = Array.FindIndex(Transitions.Styles, s => s.Id == style);
        DirectionBox.SelectedIndex = Math.Max(0, Array.FindIndex(Transitions.Directions, d => d.Id == (it.Props.Direction ?? Transitions.Left)));
        Vis(style is Transitions.Push or Transitions.Slide, DirectionRow);
        Vis(style == Transitions.Dip, DipProps);
        Vis(!transition, EffectAmountRow, EffectAmountSlider);
        EffectAmountSlider.Value = it.Props.Amount * 100;
        EffectAmountValue.Text = $"{EffectAmountSlider.Value:0}%";
        PeakSlider.Value = it.Props.Peak * 100; HoldSlider.Value = it.Props.Hold * 100;
        PeakValue.Text = $"{PeakSlider.Value:0}% in"; HoldValue.Text = $"{HoldSlider.Value:0}%";
    }

    // ---- text animations (In and Out, each a preset and a length)

    private void TextAnim_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiBusy) return;
        string? animIn = AnimInBox.SelectedIndex >= 0 ? TextAnimations.InChoices[AnimInBox.SelectedIndex].Id : null;
        string? animOut = AnimOutBox.SelectedIndex >= 0 ? TextAnimations.OutChoices[AnimOutBox.SelectedIndex].Id : null;
        ApplyToSelection(o => sender == AnimInBox ? o with { AnimIn = animIn } : o with { AnimOut = animOut }, "text animation");
        ShowProps();
    }

    private void TextAnimLength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AnimInValue is null || AnimOutValue is null || AnimInSlider is null || AnimOutSlider is null) return;   // still being built (a slider sets itself to its minimum then)
        AnimInValue.Text = $"{AnimInSlider.Value:0.0} s"; AnimOutValue.Text = $"{AnimOutSlider.Value:0.0} s";
        if (_uiBusy) return;
        ApplyToSelection(o => sender == AnimInSlider ? o with { AnimInDur = AnimInSlider.Value } : o with { AnimOutDur = AnimOutSlider.Value }, "animation length");
    }

    private void ShowTextAnimProps(TimelineItem it)
    {
        AnimInBox.SelectedIndex = Math.Max(0, Array.FindIndex(TextAnimations.InChoices, c => c.Id == it.Props.AnimIn));
        AnimOutBox.SelectedIndex = Math.Max(0, Array.FindIndex(TextAnimations.OutChoices, c => c.Id == it.Props.AnimOut));
        AnimInSlider.Value = it.Props.AnimInDur; AnimOutSlider.Value = it.Props.AnimOutDur;
        AnimInValue.Text = $"{AnimInSlider.Value:0.0} s"; AnimOutValue.Text = $"{AnimOutSlider.Value:0.0} s";
        Vis(it.Props.AnimIn is not null, AnimInRow, AnimInSlider);
        Vis(it.Props.AnimOut is not null, AnimOutRow, AnimOutSlider);
    }

    // ---- on the preview

    /// <summary>Shows the effects that are on at time <paramref name="t"/>: a dip is a black or white sheet over the picture, a shake moves and zooms the whole picture.</summary>
    private string _coverColour = "";
    private bool _effectsShown;   // the preview currently has an effect on it (so it must be cleared once they are gone)

    private void ApplyEffects(Project p, double t)
    {
        // most edits have no effects: nothing to work out (this runs for every picture while playing)
        if (!_effectsShown && !p.Tracks.Any(tr => tr.Kind == TrackKind.Effect && tr.Items.Any(i => !Transitions.Blends(i)))) return;
        double cover = 0; string coverColour = "#000000";
        double dx = 0, dy = 0, zoom = 1;
        foreach (var fx in p.Tracks.Where(tr => tr.Kind == TrackKind.Effect && !tr.Hidden).SelectMany(tr => tr.Items))
        {
            if (t < fx.Start || t >= fx.End) continue;
            double into = t - fx.Start, s = Effects.Strength(fx.Props, into, fx.Length);
            if (Transitions.Blends(fx)) continue;   // a dissolve, push, slide or zoom is played by the two clips themselves (see Transitions.cs)
            if (Effects.IsTransition(fx.Props.Effect)) { if (s > cover) { cover = s; coverColour = Effects.ColorOf(fx.Props); } }
            else
            {
                double a = fx.Props.Amount;
                dx -= Stage.ActualWidth * ShakeSide * a * s * Math.Sin(2 * Math.PI * 17 * into);
                dy -= Stage.ActualHeight * ShakeSide * a * s * Math.Cos(2 * Math.PI * 23 * into);
                zoom += ShakeZoom * a * s;
            }
        }
        if (cover > 0 && coverColour != _coverColour) { _coverColour = coverColour; try { EffectCover.Fill = (Brush)new BrushConverter().ConvertFromString(coverColour)!; } catch (FormatException) { EffectCover.Fill = Brushes.Black; } }
        EffectCover.Opacity = Math.Clamp(cover, 0, 1);
        _effectsShown = cover > 0 || dx != 0 || dy != 0 || zoom != 1;
        if (dx == 0 && dy == 0 && zoom == 1) StageContent.RenderTransform = Transform.Identity;
        else StageContent.RenderTransform = new TransformGroup { Children = { new ScaleTransform(zoom, zoom), new TranslateTransform(dx, dy) } };
    }
}
