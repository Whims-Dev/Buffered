using System.Collections.Immutable;

namespace Buffered.UI;

/// <summary>
/// Transitions between two clips, the way other editors do them. A transition is an effect item that sits on a cut (where one clip ends and the next one
/// starts on the same lane). The edit itself is never changed: for the preview and the export the edit is "rendered" into one where the two clips overlap for
/// the length of the transition, the outgoing clip running on past the cut and the incoming one starting before it, with the incoming clip animated over the
/// outgoing one (fading, pushing, sliding or zooming in).
///
/// Handles: the incoming clip starts early using footage from before its in-point when the clip has some (a clip cut from a longer one does); where it has none,
/// the transition simply starts at the cut. The outgoing clip runs on using footage after its out-point, and where the file has none its last picture is held,
/// as Premiere does when there is not enough media.
/// </summary>
public static class Transitions
{
    public const string Dip = "dip", Dissolve = "dissolve", Push = "push", Slide = "slide", Zoom = "zoom";
    public static readonly (string Id, string Name)[] Styles =
    {
        (Dissolve, "Cross dissolve"), (Dip, "Dip to colour"), (Push, "Push"), (Slide, "Slide"), (Zoom, "Zoom"),
    };
    public const string Left = "left", Right = "right", Up = "up", Down = "down";
    public static readonly (string Id, string Name)[] Directions =
    {
        (Left, "From the right, moving left"), (Right, "From the left, moving right"), (Up, "From below, moving up"), (Down, "From above, moving down"),
    };

    /// <summary>The style of a transition item (edits saved before styles existed are dips).</summary>
    public static string StyleOf(ItemProps p) => string.IsNullOrEmpty(p.Style) ? Dip : p.Style;

    /// <summary>True for a transition that blends two clips (anything but a dip, which is a sheet of colour drawn over the picture).</summary>
    public static bool Blends(TimelineItem fx) => fx.Kind == ItemKind.Effect && Effects.IsTransition(fx.Props.Effect) && StyleOf(fx.Props) != Dip;

    /// <summary>The cut a transition item belongs to: the two clips that meet inside it on one picture lane (the one nearest its middle), or null.</summary>
    public static (int Lane, TimelineItem Out, TimelineItem In)? CutFor(Project p, TimelineItem fx)
    {
        (int, TimelineItem, TimelineItem)? best = null; double bestDist = double.MaxValue, mid = fx.Start + fx.Length / 2;
        for (int l = 0; l < p.Tracks.Count; l++)
        {
            var tr = p.Tracks[l];
            if (tr.Kind != TrackKind.Video || tr.Hidden) continue;
            var items = tr.Items.Where(i => i.Kind == ItemKind.Video).OrderBy(i => i.Start).ToList();
            for (int k = 0; k + 1 < items.Count; k++)
            {
                var a = items[k]; var b = items[k + 1];
                if (Math.Abs(a.End - b.Start) > 0.03) continue;
                double c = b.Start;
                if (c < fx.Start - 0.03 || c > fx.End + 0.03) continue;
                double dist = Math.Abs(c - mid);
                if (dist < bestDist) { bestDist = dist; best = (l, a, b); }
            }
        }
        return best;
    }

    /// <summary>The edit as it is played and exported: every blending transition turned into two overlapping, animated clips. The edit itself is not changed.</summary>
    public static Project Rendered(this Project p)
    {
        // text animations become keyframes (see TextAnimations.cs)
        if (p.Items.Any(i => i.Kind == ItemKind.Text && (i.Props.AnimIn is not null || i.Props.AnimOut is not null)))
            p = p with { Tracks = p.Tracks.Select(t => t.Kind == TrackKind.Text || t.Items.Any(i => i.Kind == ItemKind.Text) ? t with { Items = t.Items.Select(TextAnimations.Bake).ToImmutableList() } : t).ToImmutableList() };
        var list = p.Tracks.Where(t => t.Kind == TrackKind.Effect && !t.Hidden).SelectMany(t => t.Items).Where(Blends).OrderBy(i => i.Start).ToList();
        foreach (var fx in list) p = Apply(p, fx);
        return p;
    }

    private static Project Apply(Project p, TimelineItem fx)
    {
        if (CutFor(p, fx) is not var (lane, a, b)) return p;
        double c = b.Start;
        double pre = Math.Max(0, c - fx.Start), post = Math.Max(0, fx.End - c);
        double preUsed = Math.Min(pre, b.SourceIn / Math.Max(0.01, b.Props.Speed));   // the incoming clip only starts as early as its footage allows
        double w0 = c - preUsed, w1 = c + post, w = w1 - w0;
        if (w < 0.05) return p;
        string style = StyleOf(fx.Props), dir = fx.Props.Direction ?? Left;

        // the outgoing clip runs on past the cut (its last picture is held where the file has no more)
        var a2 = a with { SourceOut = a.SourceOut + post * a.Props.Speed };
        // the incoming clip starts before the cut (its animation moves with it)
        var b2 = b with { Start = w0, SourceIn = b.SourceIn - preUsed * b.Props.Speed, Props = b.Props.ShiftKeys(preUsed) };

        double aw0 = w0 - a.Start, aw1 = w1 - a.Start;   // the window in the outgoing clip's own time
        (double X, double Y) off = dir switch { Right => (-1, 0), Up => (0, 1), Down => (0, -1), _ => (1, 0) };   // where the incoming clip comes from
        ItemProps Burst(ItemProps o, KeyProp prop, double t0, double t1, double from, double to) =>
            o.WithKeyBurst(prop, t0, t1, new[] { (t0, from), (t1, to) }).SetEaseAt(prop, t0, Ease.EaseInOut);

        switch (style)
        {
            case Dissolve:
                b2 = b2 with { Props = Burst(b2.Props, KeyProp.Opacity, 0, w, 0, b.Props.ValueAt(KeyProp.Opacity, preUsed)) };
                break;
            case Zoom:
                b2 = b2 with { Props = Burst(Burst(b2.Props, KeyProp.Opacity, 0, w, 0, b.Props.ValueAt(KeyProp.Opacity, preUsed)), KeyProp.Scale, 0, w, b.Props.ValueAt(KeyProp.Scale, preUsed) * 1.6, b.Props.ValueAt(KeyProp.Scale, preUsed)) };
                break;
            case Slide:
            case Push:
                double bx = b.Props.ValueAt(KeyProp.PosX, preUsed), by = b.Props.ValueAt(KeyProp.PosY, preUsed);
                var bp = b2.Props;
                if (off.X != 0) bp = Burst(bp, KeyProp.PosX, 0, w, bx + off.X, bx);
                if (off.Y != 0) bp = Burst(bp, KeyProp.PosY, 0, w, by + off.Y, by);
                b2 = b2 with { Props = bp };
                if (style == Push)   // the outgoing clip is pushed out the other way
                {
                    double ax = a.Props.ValueAt(KeyProp.PosX, aw0), ay = a.Props.ValueAt(KeyProp.PosY, aw0);
                    var ap = a2.Props;
                    if (off.X != 0) ap = Burst(ap, KeyProp.PosX, aw0, aw1, ax, ax - off.X);
                    if (off.Y != 0) ap = Burst(ap, KeyProp.PosY, aw0, aw1, ay, ay - off.Y);
                    a2 = a2 with { Props = ap };
                }
                break;
        }

        // the incoming clip goes on a lane of its own just above, so the two can overlap
        var tracks = p.Tracks.ToBuilder();
        tracks[lane] = tracks[lane] with { Items = tracks[lane].Items.Remove(b).Remove(a).Add(a2) };
        tracks.Insert(lane, new Track(Guid.NewGuid(), TrackKind.Video, "transition", ImmutableList.Create(b2)));

        // their sound crossfades over the same window
        if (a.LinkId is { } la)
            for (int i = 0; i < tracks.Count; i++)
                if (tracks[i].Kind == TrackKind.Audio && tracks[i].Items.FirstOrDefault(x => x.LinkId == la && Math.Abs(x.End - c) < 0.03) is { } sa)
                    tracks[i] = tracks[i] with { Items = tracks[i].Items.Replace(sa, sa with { SourceOut = sa.SourceOut + post * sa.Props.Speed, Props = sa.Props with { FadeOut = Math.Max(sa.Props.FadeOut, w) } }) };
        if (b.LinkId is { } lb)
            for (int i = tracks.Count - 1; i >= 0; i--)
                if (tracks[i].Kind == TrackKind.Audio && tracks[i].Items.FirstOrDefault(x => x.LinkId == lb && Math.Abs(x.Start - c) < 0.03) is { } sb)
                {
                    var sb2 = sb with { Start = w0, SourceIn = sb.SourceIn - preUsed * sb.Props.Speed, Props = sb.Props.ShiftKeys(preUsed) with { FadeIn = Math.Max(sb.Props.FadeIn, w) } };
                    tracks[i] = tracks[i] with { Items = tracks[i].Items.Remove(sb) };
                    tracks.Add(new Track(Guid.NewGuid(), TrackKind.Audio, "transition", ImmutableList.Create(sb2), Muted: tracks[i].Muted, Solo: tracks[i].Solo));
                }
        return p with { Tracks = tracks.ToImmutable() };
    }
}
