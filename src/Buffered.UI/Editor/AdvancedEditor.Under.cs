using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Buffered.UI;

/// <summary>
/// The two picture players. The top one (<c>_top</c>) shows the topmost picture at the playhead; while two pictures overlap (a cross-dissolve, or a
/// see-through picture over another) the one underneath is shown by the other (<c>_low</c>), behind it, so the preview shows the same thing the export makes.
/// The players swap jobs when that saves opening a file: a picture keeps the player that already has its file (the clip under a see-through overlay goes
/// on playing in the same player, now underneath, and the overlay's file, opened early in the other one, becomes the top).
///
/// Opening a file takes a moment, and the player shows the file's first picture before it gets to the spot it was sent to; a player that was paused also
/// shows the file's first picture for about a tenth of a second when it is started again. So, while playing, the file of an overlap coming up in the
/// next few seconds is opened ahead of time and played early, hidden, in step with the playhead, so it simply arrives at the overlap's first picture;
/// and the player is only shown once it is at the right picture (until then the frame underneath is left empty, never a wrong picture).
/// </summary>
public partial class AdvancedEditor
{
    private const double LookAhead = 3;          // seconds ahead that a coming file is opened
    private MediaElement _top = null!, _low = null!;   // the XAML's Video and Video2, in whichever jobs they have now
    private string? _src2;
    private bool _v2Playing;
    private bool _v2Ready;                       // the player is at the right picture (it may be shown)
    private bool _v2Preloading;                  // the file was opened ahead of time: it plays early, hidden, until the overlap starts
    private double _v2PreloadWhen;              // when (on the timeline) that overlap starts; _pending2 is where in the file it starts
    private long _v2ReadySince;
    private double _pending2, _last2, _lastSpeed2 = 1;
    private readonly DispatcherTimer _frame2Timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _frame2Wired;

    private void WireUnder()
    {
        if (_frame2Wired) return;
        _frame2Wired = true;
        _frame2Timer.Tick += (_, _) =>
        {
            _frame2Timer.Stop();
            if (!_v2Playing) return;
            if (_playing) return;   // playing (an overlap, or early for one): it goes on
            // a picture for a spot while paused: hold it at its spot
            try { _low.Pause(); _low.Position = TimeSpan.FromSeconds(_last2); } catch (InvalidOperationException) { }
            _v2Playing = false;
        };
    }

    private void LowOpened()
    {
        try
        {
            // Play first, then jump: a jump made before Play in this handler is ignored and the file plays from its start (seen: a clip under a
            // see-through overlay played from 0:00 instead of 4:02)
            _low.Play(); _v2Playing = true;
            _low.Position = TimeSpan.FromSeconds(_v2Preloading ? EarlyPos() : _pending2);   // opened early: where it should be by now, to arrive in step
            if (!_playing) { _frame2Timer.Stop(); _frame2Timer.Interval = TimeSpan.FromMilliseconds(500); _frame2Timer.Start(); }
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>Opens <paramref name="item"/>'s file in the player, hidden, aiming for <paramref name="at"/> seconds of the file.</summary>
    private void Open2(TimelineItem item, double at, bool preload)
    {
        _src2 = item.Source; _pending2 = at; _v2Playing = false; _v2Ready = false; _v2Preloading = preload;
        _low.Opacity = 0;
        _low.Source = new Uri(ScrubCache.Existing(item.Source) ?? item.Source);
        try { _low.Pause(); } catch (InvalidOperationException) { }   // in manual mode the file is only opened once the player is told to do something
    }

    /// <summary>Where in its file the early-playing player should be now, so that it reaches the coming picture just as it starts (below 0: not yet).</summary>
    private double EarlyRaw() => _pending2 - (_v2PreloadWhen - _t) * _low.SpeedRatio;
    private double EarlyPos() => Math.Max(0, EarlyRaw());

    /// <summary>
    /// While playing with the second player free: the soonest picture in the next few seconds whose file the top player does not have (it will need a
    /// player of its own), where in its file it starts, and when. Null if there is none.
    /// </summary>
    private (TimelineItem Item, double At, double When)? NextToOpen(Project p, double t)
    {
        var pictures = p.Tracks.Where(tr => tr.Kind == TrackKind.Video && !tr.Hidden).SelectMany(tr => tr.Items).Where(i => i.Kind == ItemKind.Video).ToList();
        foreach (double when in pictures.Select(i => i.Start).Where(s => s > t && s <= t + LookAhead).Distinct().OrderBy(s => s))
        {
            double at = when + 1e-6;
            var showing = pictures.Where(i => at >= i.Start - 1e-9 && at < i.End).Take(2);
            if (showing.FirstOrDefault(i => i.Source != _src) is { } u) return (u, u.SourceIn + u.Props.SourceAt(when - u.Start), when);
        }
        return null;
    }

    /// <summary>
    /// Gives the pictures at the playhead to the players so that as few files as possible have to be opened now: if the other player already has the
    /// top picture's file (opened early) or this one has the picture underneath, they swap jobs and places.
    /// </summary>
    private void AssignPlayers(TimelineItem? active, TimelineItem? under)
    {
        int keep = (active is not null && _src != active.Source ? 1 : 0) + (under is not null && _src2 != under.Source ? 1 : 0);
        int swap = (active is not null && _src2 != active.Source ? 1 : 0) + (under is not null && _src != under.Source ? 1 : 0);
        if (swap >= keep) return;
        (_top, _low) = (_low, _top);
        (_src, _src2) = (_src2, _src);
        (_videoPlaying, _v2Playing) = (_v2Playing, _videoPlaying);
        (_lastSpeed, _lastSpeed2) = (_lastSpeed2, _lastSpeed);
        Panel.SetZIndex(_top, -1); Panel.SetZIndex(_low, -2);
        _frameTimer.Stop(); _frame2Timer.Stop();
        _v2Preloading = false; _v2Ready = true; _v2ReadySince = 0;   // it was showing its picture as the top one
        _opening = false;
        CancelScrub();   // a cover or a jump in progress belonged to the other player
        if (_backdropBrush is not null) _backdropBrush.Visual = _top;
    }

    private void SyncUnder(TimelineItem? under, double t, bool seek, Project p)
    {
        WireUnder();
        if (under is null)
        {
            _low.Opacity = 0;
            // a picture from another file is coming up: get that file ready now in this free player, playing early in step, so it is already at the
            // right picture when it starts (and then takes whichever job it is needed for)
            if (_playing && NextToOpen(p, t) is { } next)
            {
                if (Math.Abs(next.Item.Props.Speed - _lastSpeed2) > 1e-6) { _low.SpeedRatio = next.Item.Props.Speed; _lastSpeed2 = next.Item.Props.Speed; }
                if (_src2 != next.Item.Source) { _v2PreloadWhen = next.When; Open2(next.Item, next.At, preload: true); return; }
                _v2Preloading = true; _pending2 = next.At; _v2PreloadWhen = next.When; _v2Ready = false;
                if (EarlyRaw() < -0.05)
                {
                    // it starts near the beginning of its file: it waits there, paused, until it is time to set off (the picture a paused player flashes
                    // when started again is its file's first one, which is close to right here)
                    if (_v2Playing) { try { _low.Pause(); _low.Position = TimeSpan.Zero; } catch (InvalidOperationException) { } _v2Playing = false; }
                    return;
                }
                double early = EarlyPos();
                if (!_v2Playing) { try { _low.Play(); } catch (InvalidOperationException) { } _v2Playing = true; _frame2Timer.Stop(); }
                if (Math.Abs(_low.Position.TotalSeconds - early) > 0.3) { try { _low.Position = TimeSpan.FromSeconds(early); } catch (InvalidOperationException) { } }
                return;
            }
            _v2Preloading = false;
            if (_v2Playing) { try { _low.Pause(); } catch (InvalidOperationException) { } _v2Playing = false; }
            return;
        }
        double expected = under.SourceIn + under.Props.SourceAt(t - under.Start);
        _last2 = expected;
        if (_src2 != under.Source) Open2(under, expected, preload: false);
        else
        {
            if (_v2Preloading) { _v2Preloading = false; _frame2Timer.Stop(); _v2Ready = true; _v2ReadySince = 0; }   // the overlap it was opened for has started: it already shows its first picture
            if (Math.Abs(under.Props.Speed - _lastSpeed2) > 1e-6) { _low.SpeedRatio = under.Props.Speed; _lastSpeed2 = under.Props.Speed; }
            double drift = Math.Abs(_low.Position.TotalSeconds - expected);
            if (seek || (_playing && drift > 0.5))
            {
                try { if (!_v2Playing) { _low.Play(); _v2Playing = true; } _low.Position = TimeSpan.FromSeconds(expected); } catch (InvalidOperationException) { }
                _v2Ready = false;
                if (!_playing) { _frame2Timer.Stop(); _frame2Timer.Interval = TimeSpan.FromMilliseconds(500); _frame2Timer.Start(); }
            }
            else if (_playing && !_v2Playing) { _low.Play(); _v2Playing = true; }
            else if (!_playing && _v2Playing && !_frame2Timer.IsEnabled) { _low.Pause(); _v2Playing = false; }
        }

        // shown only at the right picture: close to where it should be, and a moment after getting there, for that picture to be drawn
        bool near = Math.Abs(_low.Position.TotalSeconds - expected) < 0.3;
        if (!near) _v2Ready = false;
        else if (!_v2Ready) { _v2Ready = true; _v2ReadySince = System.Diagnostics.Stopwatch.GetTimestamp(); }
        bool show = !_playing || (_v2Ready && System.Diagnostics.Stopwatch.GetElapsedTime(_v2ReadySince).TotalMilliseconds > 60);   // while paused it is shown as before (the frame timer holds it at its spot)

        double into = t - under.Start, left = under.End - t, env = 1;
        var (fadeIn, fadeOut) = under.Fades;
        if (fadeIn > 0 && into < fadeIn) env = Math.Min(env, into / fadeIn);
        if (fadeOut > 0 && left < fadeOut) env = Math.Min(env, left / fadeOut);
        _low.Opacity = show ? Math.Clamp(under.Props.ValueAt(KeyProp.Opacity, into) * env, 0, 1) : 0;
        _low.IsMuted = true;
        ApplyVideoTransform(_low, under);
    }
}
