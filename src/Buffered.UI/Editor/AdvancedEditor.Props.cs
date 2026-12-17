using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Buffered.UI;

/// <summary>The properties panel: showing the selected item's values and applying what is changed.</summary>
public partial class AdvancedEditor
{
    // ---- properties of the selected item

    private void ShowProps()
    {
        var it = _selected is { } id ? _h.Current.Find(id) : null;
        UnlinkButton.IsEnabled = it?.LinkId is not null;
        LinkButton.IsEnabled = CanLink(_h.Current, Tl.Selection.ToList());
        if (it is null) { PropsTitle.Text = "Nothing selected"; PropsHint.Visibility = Visibility.Visible; PropsBody.Visibility = Visibility.Collapsed; return; }
        PropsTitle.Text = it.Kind == ItemKind.Effect ? Effects.NameOf(it.Props.Effect) : it.Kind == ItemKind.Text ? "Text" : it.Label ?? Path.GetFileNameWithoutExtension(it.Source);
        PropsHint.Visibility = Visibility.Collapsed; PropsBody.Visibility = Visibility.Visible;
        bool effect = it.Kind == ItemKind.Effect;
        Vis(effect, EffectPanel);
        Vis(!effect, FadeInRow, FadeInSlider, FadeOutRow, FadeOutSlider);
        bool picture = it.Kind is ItemKind.Video or ItemKind.Image or ItemKind.Text, overlay = it.Kind is ItemKind.Text or ItemKind.Image, timed = it.Kind is ItemKind.Video or ItemKind.Audio;
        Vis(picture, OpacityRow, OpacitySlider);
        Vis(it.Kind == ItemKind.Audio, VolumeRow, VolumeSlider, SoundTools);
        bool gif = it.Kind == ItemKind.Image && GifAnimation.IsGif(it.Source);
        Vis(timed || gif, SpeedRow, SpeedSlider);
        Vis(timed, RampButton);
        Vis(it.Kind == ItemKind.Text, WordsPanel);
        Vis(overlay || it.Kind == ItemKind.Video, PlacePanel);
        Vis(it.Kind is ItemKind.Video or ItemKind.Image, CropPanel);
        Vis(it.Kind == ItemKind.Video, FitRow);
        Vis(it.Kind is ItemKind.Video or ItemKind.Image, LayoutLabel, LayoutRow);
        _uiBusy = true;
        try
        {
            double maxFade = Math.Max(0.1, Math.Min(10, it.Length));
            FadeInSlider.Maximum = FadeOutSlider.Maximum = maxFade;
            double at = _t - it.Start;
            if (effect) ShowEffectProps(it);
            if (it.Kind == ItemKind.Text) ShowTextAnimProps(it);
            OpacitySlider.Value = it.Props.ValueAt(KeyProp.Opacity, at) * 100;
            VolumeSlider.Value = it.Props.ValueAt(KeyProp.Volume, at) * 100;
            FadeInSlider.Value = it.Fades.In; FadeOutSlider.Value = it.Fades.Out;
            SpeedSlider.Value = Math.Log2(Math.Clamp(gif ? it.Props.GifSpeed : it.Props.Speed, Effects.MinSpeed, Effects.MaxSpeed));
            SizeSlider.Value = it.Props.ValueAt(KeyProp.TextSize, at) * 100; ScaleSlider.Value = it.Props.ValueAt(KeyProp.Scale, at) * 100;
            PosXSlider.Value = it.Props.ValueAt(KeyProp.PosX, at) * 100; PosYSlider.Value = it.Props.ValueAt(KeyProp.PosY, at) * 100;
            RotateSlider.Value = it.Props.ValueAt(KeyProp.Rotation, at);
            CropLSlider.Value = it.Props.CropL * 100; CropTSlider.Value = it.Props.CropT * 100; CropRSlider.Value = it.Props.CropR * 100; CropBSlider.Value = it.Props.CropB * 100;
            UpdateKeyButtons(it, at);
            FontBox.SelectedItem = it.Props.Font; BoldBtn.IsChecked = it.Props.Bold; ItalicBtn.IsChecked = it.Props.Italic;
            OutlineSlider.Value = it.Props.Outline * 100;
            ShadowSlider.Value = it.Props.Shadow * 100;
            Vis(it.Props.Words is not null, HighlightPanel);
            BackdropCheck.IsChecked = it.Props.Backdrop;
            if (WordsBox.Text != (it.Props.Text ?? "") && !WordsBox.IsKeyboardFocusWithin) WordsBox.Text = it.Props.Text ?? "";
            ShowPropValues();
        }
        finally { _uiBusy = false; }
    }

    /// <summary>The speed the slider is at (it is spaced by powers of two, with a little stickiness at normal speed).</summary>
    private static double SpeedFromSlider(double v)
    {
        double s = Math.Pow(2, v);
        return Math.Abs(s - 1) < 0.04 ? 1 : Math.Round(Math.Clamp(s, Effects.MinSpeed, Effects.MaxSpeed), 2);
    }

    private static void Vis(bool on, params UIElement[] els) { foreach (var e in els) e.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    private void ShowPropValues()
    {
        OpacityValue.Text = $"{OpacitySlider.Value:0}%";
        VolumeValue.Text = $"{VolumeSlider.Value:0}%";
        FadeInValue.Text = $"{FadeInSlider.Value:0.0} s";
        FadeOutValue.Text = $"{FadeOutSlider.Value:0.0} s";
        SpeedValue.Text = $"{SpeedFromSlider(SpeedSlider.Value):0.##}x";
        SizeValue.Text = $"{SizeSlider.Value:0}%"; ScaleValue.Text = $"{ScaleSlider.Value:0}%";
        PosXValue.Text = $"{PosXSlider.Value:0}%"; PosYValue.Text = $"{PosYSlider.Value:0}%"; RotateValue.Text = $"{RotateSlider.Value:0}°";
        CropLValue.Text = $"{CropLSlider.Value:0}%"; CropTValue.Text = $"{CropTSlider.Value:0}%"; CropRValue.Text = $"{CropRSlider.Value:0}%"; CropBValue.Text = $"{CropBSlider.Value:0}%";
    }

    private void Prop_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_uiBusy || _selected is not { } primary) return;
        ShowPropValues();
        var next = _h.Current;
        var animated = KeyPropOf(sender);
        foreach (var id in Tl.Selection.DefaultIfEmpty(primary))   // only the slider that moved is applied, so items that differ in the others keep their own values
        {
            if (sender == ScaleSlider) { next = ScaleFromMiddle(next, id, ScaleSlider.Value / 100); continue; }   // from the middle of what is seen
            if (animated is { } kp && next.Find(id) is { } target && target.Props.HasKeys(kp))
            {
                next = next.SetKey(id, kp, _t, kp == KeyProp.Rotation ? ((Slider)sender).Value : ((Slider)sender).Value / 100);   // the property is animated: the slider sets a keyframe here instead
                continue;
            }
            next = next.SetProps(id, o =>
                sender == OpacitySlider ? o with { Opacity = OpacitySlider.Value / 100 } :
                sender == VolumeSlider ? o with { Volume = VolumeSlider.Value / 100 } :
                sender == FadeInSlider ? o with { FadeIn = FadeInSlider.Value, FadeOut = Math.Min(o.FadeOut, Math.Max(0, (next.Find(id)?.Length ?? 0) - FadeInSlider.Value)) } :
                sender == FadeOutSlider ? o with { FadeOut = FadeOutSlider.Value, FadeIn = Math.Min(o.FadeIn, Math.Max(0, (next.Find(id)?.Length ?? 0) - FadeOutSlider.Value)) } :
                sender == SizeSlider ? o with { TextSize = SizeSlider.Value / 100 } :
                sender == PosXSlider ? o with { PosX = PosXSlider.Value / 100 } :
                sender == PosYSlider ? o with { PosY = PosYSlider.Value / 100 } :
                sender == RotateSlider ? o with { Rotation = RotateSlider.Value } :
                sender == CropLSlider ? o with { CropL = Math.Min(CropLSlider.Value / 100, 0.95 - o.CropR) } :
                sender == CropRSlider ? o with { CropR = Math.Min(CropRSlider.Value / 100, 0.95 - o.CropL) } :
                sender == CropTSlider ? o with { CropT = Math.Min(CropTSlider.Value / 100, 0.95 - o.CropB) } :
                sender == CropBSlider ? o with { CropB = Math.Min(CropBSlider.Value / 100, 0.95 - o.CropT) } :
                next.Find(id) is { Kind: ItemKind.Image } ? o with { GifSpeed = SpeedFromSlider(SpeedSlider.Value) } : o with { Speed = SpeedFromSlider(SpeedSlider.Value) });
            // a slower item gets longer: refuse it if that would run into its neighbour
            var item = next.Find(id)!;
            int track = next.Tracks.FindIndex(t => t.Items.Any(i => i.Id == id));
            if (next.Tracks[track].Items.Any(o => o.Id != id && o.Start < item.End - 1e-9 && item.Start < o.End - 1e-9))
            {
                StatusText.Text = "That would run into the next item on its track";
                ShowProps();
                return;
            }
        }
        _h.Apply(next, "props:" + primary + ":" + ((FrameworkElement)sender).Name);
        Tl.Project = _h.Current; PushLanes();
        UndoButton.IsEnabled = _h.CanUndo; RedoButton.IsEnabled = _h.CanRedo;
        if (sender == ScaleSlider) ShowProps();   // a cropped picture is moved along
        RenderOverlay(); Sync(false);
    }
}
