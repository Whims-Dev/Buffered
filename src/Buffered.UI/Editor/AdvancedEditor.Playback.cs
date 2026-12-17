using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Buffered.UI;

/// <summary>Playing: the clock, the playhead, and keeping the picture in step with it.</summary>
public partial class AdvancedEditor
{
    // ---- playback

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        var total = _h.Current.Duration;
        if (!_playing && _t >= total - 0.02) SetTime(0, true);
        _playing = !_playing;
        PlayButton.Content = _playing ? "Pause" : "Play";
        _baseT = _t; _clock.Restart(); _waiting = false; _seekHold = false; CancelScrub();
        if (_playing) { _timer.Start(); _mixer.Play(_t); }
        else { _timer.Stop(); _clock.Stop(); _mixer.Pause(); }
        Sync(false);
    }

    private void SetTime(double t, bool seek)
    {
        _t = Math.Clamp(t, 0, Math.Max(0, _h.Current.Duration));
        _baseT = _t; if (_playing) { _clock.Restart(); _mixer.Seek(_t); }
        Tl.Playhead = _t;
        ShowClock();
        Sync(seek);
    }

    private void Tick()
    {
        if (!_playing) return;
        if (_waiting)
        {
            // the picture is still getting there: the playhead and the sound stand still until it has, so nothing runs ahead of what is shown
            double vp = _top.Position.TotalSeconds;
            bool settled = !_opening && (!_seekHold || Stopwatch.GetElapsedTime(_waitSince).TotalMilliseconds > 180);   // a file being opened is not there yet (it reads 0 s), and a jump gets a moment to show its first picture
            if ((Math.Abs(vp - _waitFor) < 0.3 && settled) || Stopwatch.GetElapsedTime(_waitSince).TotalSeconds > 5) EndWait();
            else return;
        }
        _t = _mixer.IsPlaying && !_mixer.Failed ? _mixer.Position : _baseT + _clock.Elapsed.TotalSeconds;
        double total = _h.Current.Duration;
        if (_t >= total)
        {
            if (_loop && total > 0.1) { SetTime(0, true); Tl.ScrollTime = 0; return; }   // starts over and goes on playing
            _t = total; TogglePlay(); Tl.Playhead = _t; ShowClock(); return;
        }
        Tl.Playhead = _t;
        Tl.KeepVisible(_t);
        ShowClock();
        Sync(false);
    }

    private void ShowClock()
    {
        ClockTextUpdate();
        // an animated property moves as the playhead does: keep the sliders showing its value
        if (_selected is { } sid && _h.Current.Find(sid) is { Props.Keys: { Count: > 0 } } && (!_playing || Stopwatch.GetElapsedTime(_propsShownAt).TotalMilliseconds > 100))
        {
            _propsShownAt = Stopwatch.GetTimestamp();   // while playing, about ten times a second is plenty for the sliders
            ShowProps();
        }
    }

    private void ClockTextUpdate() => ClockText.Text = $"{Fmt(_t)} / {Fmt(_h.Current.Duration)}";
    private static string Fmt(double t) { int m = (int)(t / 60); return $"{m}:{t - m * 60:00.0}"; }

    /// <summary>Makes the picture match the playhead: finds the video item under it (the topmost track wins), loads its source, keeps it in step, and applies its opacity, fades and volume.</summary>
    // the edit as it is played: transitions turned into overlapping clips (worked out again only when the edit changes)
    private Project? _shownFrom, _shown;
    private Project Shown()
    {
        if (!ReferenceEquals(_shownFrom, _h.Current)) { _shownFrom = _h.Current; _shown = _h.Current.Rendered(); }
        return _shown!;
    }

    private void Sync(bool seek)
    {
        var p = Shown();
        double t = _t;
        RenderOverlay(p, t);
        if (_deferSync) return;   // the page has only just been shown: the picture waits until it has been laid out
        var showing = p.Tracks.Where(tr => tr.Kind == TrackKind.Video && !tr.Hidden).SelectMany(tr => tr.Items)
                       .Where(i => i.Kind == ItemKind.Video && t >= i.Start - 1e-9 && t < i.End).ToList();
        var active = showing.FirstOrDefault();                 // the topmost picture
        var under = showing.Skip(1).FirstOrDefault();          // and the one below it, when they overlap (a cross-dissolve, a see-through picture)
        AssignPlayers(active, under);                          // the players may swap jobs, so no file has to be opened now
        SyncUnder(under, t, seek, p);
        if (active is null)
        {
            if (_videoPlaying) { try { _top.Pause(); } catch (InvalidOperationException) { } _videoPlaying = false; }
            CancelScrub(); _top.Opacity = 0; EmptyText.Visibility = Visibility.Visible;
            UpdateBackdrop(null);
            return;
        }
        EmptyText.Visibility = Visibility.Collapsed;
        double expected = active.SourceIn + active.Props.SourceAt(t - active.Start);
        _lastExpected = expected;

        if (_src != active.Source)
        {
            CancelScrub();
            // while playing, the last picture stays up until the new file shows its picture (opening it leaves the player black, then at the file's start)
            if (_playing && TakePicture() is { } last) { _openCover = true; SeekCover.Source = last; SeekCover.Visibility = Visibility.Visible; }
            _opening = true;
            _src = active.Source; _pendingPos = expected; _videoPlaying = false;
            _top.Source = new Uri(ScrubCache.Existing(active.Source) ?? active.Source);
            try { _top.Pause(); } catch (InvalidOperationException) { }   // in manual mode the file is only opened once the player is told to do something   // the smooth copy when there is one: the same picture, quick to jump around in
            BeginWait(expected);
            _seekHold = _playing;   // and a moment more once it is there, for its first picture to be drawn
        }
        else
        {
            if (Math.Abs(active.Props.Speed - _lastSpeed) > 1e-6) { _top.SpeedRatio = active.Props.Speed; _lastSpeed = active.Props.Speed; }
            double drift = Math.Abs(_top.Position.TotalSeconds - expected);
            if (seek || (_playing && !_waiting && drift > 0.35))
            {
                // a jump while playing: the picture is paused first, so it keeps showing what it had and then goes straight to the new picture,
                // instead of playing through every picture on the way to it (which flashed old pictures and lagged)
                // (the same when scrubbing while paused: the picture used to be told to jump while it was still playing from the last jump, which showed black between jumps)
                if (seek && !_playing) ScrubTo(expected);   // a jump while paused: see AdvancedEditor.Scrub.cs
                else
                {
                    if (seek && _videoPlaying) { try { _top.Pause(); } catch (InvalidOperationException) { } _videoPlaying = false; _seekHold = _playing; }
                    try { _top.Position = TimeSpan.FromSeconds(expected); } catch (InvalidOperationException) { }
                    if (_playing) BeginWait(expected);
                }
            }
            if (_playing && !_videoPlaying && !_waiting) { _top.Play(); _videoPlaying = true; }
            else if (!_playing && _videoPlaying && !_frameTimer.IsEnabled && !_scrubBusy) { _top.Pause(); _videoPlaying = false; }
        }

        // fades: the item's own, then its volume. A picture whose sound lanes were all deleted is played silent.
        double into = t - active.Start, left = active.End - t, env = 1;
        var (fadeIn, fadeOut) = active.Fades;
        if (fadeIn > 0 && into < fadeIn) env = Math.Min(env, into / fadeIn);
        if (fadeOut > 0 && left < fadeOut) env = Math.Min(env, left / fadeOut);
        _top.Opacity = Math.Clamp(active.Props.ValueAt(KeyProp.Opacity, into) * env, 0, 1);
        _top.IsMuted = true;   // all sound comes from the sound items, through the mixer
        ApplyVideoTransform(_top, active);
        UpdateBackdrop(active);
    }

    private VisualBrush? _backdropBrush;

    /// <summary>The blurred background under a picture that has one: a blurred, darkened copy of the player, covering the whole frame (the export makes the same).</summary>
    private void UpdateBackdrop(TimelineItem? active)
    {
        if (active is null || !active.Props.Backdrop) { BackdropHost.Visibility = Visibility.Collapsed; return; }
        if (_backdropBrush is null) BackdropPicture.Fill = _backdropBrush = new VisualBrush(_top) { Stretch = Stretch.UniformToFill };
        if (BackdropPicture.Effect is not BlurEffect blur) BackdropPicture.Effect = blur = new BlurEffect { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        double radius = Math.Max(8, Stage.Width / 12);
        blur.Radius = radius;
        BackdropPicture.Margin = new Thickness(-radius);   // a blur fades out at its edges: make it bigger than the frame so the edges are cut off
        BackdropShade.Opacity = 1 - ExportGraph.BackdropShade;
        BackdropHost.Opacity = _top.Opacity;
        BackdropHost.Visibility = Visibility.Visible;
    }

    private void Backdrop_Click(object sender, RoutedEventArgs e) =>
        ApplyToSelection(o => o with { Backdrop = BackdropCheck.IsChecked == true }, "backdrop");

    /// <summary>
    /// Pressing on a video in the preview selects it and starts dragging it, so the part of a wide picture that shows in a tall frame can be chosen
    /// (with position keyframes on, each drag sets a keyframe at the playhead, so the frame can follow the action).
    /// </summary>
    private void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || _h.Current.Tracks.Count == 0) return;
        var m = e.GetPosition(Overlay);
        double W = Stage.Width, H = Stage.Height;
        TimelineItem? hit = null;
        foreach (var it in _h.Current.Tracks.Where(tr => tr.Kind == TrackKind.Video && !tr.Hidden && !tr.Locked).SelectMany(tr => tr.Items)
                     .Where(i => i.Kind == ItemKind.Video && _t >= i.Start - 1e-9 && _t < i.End))
        {
            // where the picture is: fitted in the frame at its own shape, then sized and moved (the topmost lane is listed first)
            double at = _t - it.Start;
            double va = it.Source == _src && _top.NaturalVideoWidth > 0 && _top.NaturalVideoHeight > 0 ? (double)_top.NaturalVideoWidth / _top.NaturalVideoHeight : 16.0 / 9;
            double pw = va > W / H ? W : H * va, ph = va > W / H ? W / va : H, s = it.Props.ValueAt(KeyProp.Scale, at);
            double cx = it.Props.ValueAt(KeyProp.PosX, at) * W, cy = it.Props.ValueAt(KeyProp.PosY, at) * H;
            if (Math.Abs(m.X - cx) <= pw * s / 2 && Math.Abs(m.Y - cy) <= ph * s / 2) { hit = it; break; }
        }
        if (hit is null) return;
        Tl.SetSelection(new[] { hit.Id }); _selected = hit.Id; ShowProps(); RenderOverlay();
        _layerId = hit.Id; _layerFrom = m; _layerStart = (hit.Props.ValueAt(KeyProp.PosX, _t - hit.Start), hit.Props.ValueAt(KeyProp.PosY, _t - hit.Start));
        Overlay.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>Puts the picture where the item's Scale and position say (zoomed in, moved, turned), clipped by its crop and the frame.</summary>
    private void ApplyVideoTransform(MediaElement player, TimelineItem active)
    {
        double at = _t - active.Start;
        double s = active.Props.ValueAt(KeyProp.Scale, at), px = active.Props.ValueAt(KeyProp.PosX, at), py = active.Props.ValueAt(KeyProp.PosY, at);
        player.RenderTransformOrigin = new Point(0.5, 0.5);
        if (active.Props.HasCrop && player.NaturalVideoWidth > 0 && player.NaturalVideoHeight > 0)
        {
            // the picture sits centred in the frame at its own shape; the part that is cut off is hidden
            double va = (double)player.NaturalVideoWidth / player.NaturalVideoHeight, sa = Stage.Width / Math.Max(1, Stage.Height);
            double pw = va > sa ? Stage.Width : Stage.Height * va, ph = va > sa ? Stage.Width / va : Stage.Height;
            // the crop is drawn in the player's own space. The player is only as big as its picture (a uniformly stretched video is centred in the frame,
            // not stretched over it), so the picture starts at its corner: offsetting by the frame's empty bands put a crop in a 9:16 frame wholly below
            // the picture, and the clip vanished. Should the player ever fill the frame, the bands are counted.
            double aw = player.ActualWidth > 1 ? player.ActualWidth : pw, ah = player.ActualHeight > 1 ? player.ActualHeight : ph;
            double px0 = Math.Max(0, (aw - pw) / 2), py0 = Math.Max(0, (ah - ph) / 2);
            var c = active.Props;
            player.Clip = new RectangleGeometry(new Rect(px0 + c.CropL * pw, py0 + c.CropT * ph, pw * (1 - c.CropL - c.CropR), ph * (1 - c.CropT - c.CropB)));
        }
        else player.Clip = null;
        double turn = active.Props.ValueAt(KeyProp.Rotation, at);
        player.RenderTransform = Math.Abs(s - 1) < 0.001 && Math.Abs(px - 0.5) < 0.001 && Math.Abs(py - 0.5) < 0.001 && Math.Abs(turn) < 0.01
            ? Transform.Identity
            : new TransformGroup { Children = { new ScaleTransform(s, s), new RotateTransform(turn), new TranslateTransform((px - 0.5) * Stage.Width, (py - 0.5) * Stage.Height) } };
    }

    private void FitVideo_Click(object sender, RoutedEventArgs e) => ApplyToSelection(o => o with { Scale = 1, PosX = 0.5, PosY = 0.5 }, "fit");

    /// <summary>A punch-in zoom on the selected item (or the picture under the playhead if nothing is selected), starting at the playhead.</summary>
    private void AddPunchIn()
    {
        var p = _h.Current;
        var it = _selected is { } sid ? p.Find(sid) : p.Items.FirstOrDefault(i => i.Kind == ItemKind.Video && _t >= i.Start && _t < i.End);
        if (it is null || it.Kind is ItemKind.Audio or ItemKind.Effect || _t < it.Start || _t >= it.End) { StatusText.Text = "Put the playhead on a video, picture or text first"; return; }
        _h.Apply(p.PunchIn(it.Id, _t));
        AfterEdit();
        StatusText.Text = "Punch-in added at the playhead (P)";
    }

    private static readonly (string Name, (double, double)[] Parts)[] Ramps =
    {
        ("Slow-mo: ease down, hold, ease back", new[] { (0.2, 0.6), (0.6, 0.25), (0.2, 0.6) }),
        ("Hero time: fast, deep slow-mo, fast", new[] { (0.3, 1.6), (0.5, 0.2), (0.5, 1.6) }),
        ("Bullet time: nearly frozen", new[] { (0.15, 0.5), (0.7, 0.1), (0.15, 0.5) }),
        ("Speed up: 3x for a moment", new[] { (1.5, 3.0) }),
        ("Slow-mo dip: 0.4x for a second", new[] { (0.4, 0.4) }),
    };

    private void Ramp_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } sid || _h.Current.Find(sid) is not { } it || it.Kind is not (ItemKind.Video or ItemKind.Audio) || _t <= it.Start || _t >= it.End)
        { StatusText.Text = "Select a video and put the playhead inside it first"; return; }
        var menu = new ContextMenu { PlacementTarget = RampButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, parts) in Ramps)
        {
            var m = new MenuItem { Header = name };
            m.Click += (_, _) =>
            {
                var next = _h.Current.SpeedRamp(sid, _t, parts);
                if (ReferenceEquals(next, _h.Current)) { StatusText.Text = "That spot is too close to the edge of the clip"; return; }
                _h.Apply(next); AfterEdit(); StatusText.Text = "Speed ramp added: " + name.Split(':')[0];
            };
            menu.Items.Add(m);
        }
        menu.IsOpen = true;
    }

    /// <summary>Puts a marker on each beat of the selected sound, so edits can be cut and snapped to the music.</summary>
    private void Beats_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } sid || _h.Current.Find(sid) is not { Kind: ItemKind.Audio } it) return;
        if (!TimelineView.Waveforms.TryGetValue($"{it.Source}#{it.Stream}", out var bins)) { StatusText.Text = "The sound is still being read, try again in a moment"; return; }
        var times = BeatFinder.Find(bins, TimelineView.WaveBinSeconds)
            .Where(b => b >= it.SourceIn && b < it.SourceOut).Select(b => it.Start + (b - it.SourceIn) / it.Props.Speed).ToList();
        if (times.Count == 0) { StatusText.Text = "No clear beats found in this sound"; return; }
        _h.Apply(_h.Current.AddMarkers(times)); AfterEdit();
        StatusText.Text = $"Marked {times.Count} beats. Items snap to the markers (M adds or removes one at the playhead)";
    }

    private void Punch_Click(object sender, RoutedEventArgs e) => AddPunchIn();
    private void Shake_Click(object sender, RoutedEventArgs e) => AddEffectItem(Effects.Shake, _t, 0.5);

    /// <summary>Makes the selected video or picture small and puts it in a corner (or the middle) of the frame, like a facecam.</summary>
    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string spot } || _selected is not { } sid || _h.Current.Find(sid) is not { } it) return;
        double scale = it.Kind == ItemKind.Video ? 0.32 : 0.5;
        double half = (it.Kind == ItemKind.Video ? scale : 0.4 * scale) / 2, gap = 0.02;
        double x = spot.EndsWith('L') ? half + gap : spot.EndsWith('R') ? 1 - half - gap : 0.5;
        double yHalf = it.Kind == ItemKind.Video ? half : half * _aspect;
        double y = spot.StartsWith('T') ? yHalf + gap : spot.StartsWith('B') ? 1 - yHalf - gap : 0.5;
        ApplyToSelection(o => o with { Scale = scale, PosX = x, PosY = y, Keys = o.Keys?.RemoveAll(k => k.Prop is KeyProp.Scale or KeyProp.PosX or KeyProp.PosY) }, "layout");
    }

    /// <summary>Zooms the selected video until it covers the whole frame.</summary>
    private void FillVideo_Click(object sender, RoutedEventArgs e)
    {
        double va = _top.NaturalVideoWidth > 0 && _top.NaturalVideoHeight > 0 ? (double)_top.NaturalVideoWidth / _top.NaturalVideoHeight : _aspect;
        double fill = Math.Max(_aspect / va, va / _aspect);
        ApplyToSelection(o => o with { Scale = fill, PosX = 0.5, PosY = 0.5 }, "fill");
    }

    /// <summary>While playing, holds the playhead and the sound until the picture has reached <paramref name="where"/> (it may take a moment in a long clip).</summary>
    private void BeginWait(double where)
    {
        if (!_playing) return;
        _waiting = true; _waitFor = where; _waitSince = Stopwatch.GetTimestamp();
        _mixer.Pause(); _clock.Stop();
        StatusText.Text = "Loading the picture…";
    }

    private void EndWait()
    {
        _waiting = false; _seekHold = false;
        if (_openCover) { _openCover = false; CancelScrub(); }   // the new file shows its picture now
        _baseT = _t; _clock.Restart(); _mixer.Play(_t);
        StatusText.Text = Hint;
    }

    private bool _opening;     // a new file is being opened in the main player
    private bool _openCover;   // the last picture is kept up over the player until then

    // both players use the same handlers: what to do depends on the job the player has now
    private void Video_Opened(object sender, RoutedEventArgs e) { if (ReferenceEquals(sender, _top)) TopOpened(); else LowOpened(); }
    private void Video_Failed(object sender, ExceptionRoutedEventArgs e) { if (ReferenceEquals(sender, _top)) TopFailed(e); else { _src2 = null; _v2Preloading = false; } }

    private void TopOpened()
    {
        _opening = false;
        if (_openCover && !_playing) { _openCover = false; CancelScrub(); }
        try
        {
            if (!_aspectSet && _top.NaturalVideoWidth > 0 && _top.NaturalVideoHeight > 0) { _aspect = (double)_top.NaturalVideoWidth / _top.NaturalVideoHeight; _aspectSet = true; FitStage(); ShowAspect(); }
            // Play first, then jump: a jump made before Play in this handler is ignored and the file plays from its start
            _top.Play(); _videoPlaying = true;
            _top.Position = TimeSpan.FromSeconds(_pendingPos);
            if (!_playing) { _frameTimer.Stop(); _frameTimer.Interval = TimeSpan.FromMilliseconds(500); _frameTimer.Start(); }   // a file just opened needs longer than a jump inside one before its first picture is shown
            Sync(false);
        }
        catch (InvalidOperationException) { }
    }

    private void TopFailed(ExceptionRoutedEventArgs e)
    {
        StatusText.Text = "This file could not be shown: " + e.ErrorException.Message;
        _src = null; _opening = false;
        if (_openCover) { _openCover = false; CancelScrub(); }
    }
}
