using System.Collections.Immutable;

namespace Buffered.UI;

/// <summary>
/// How text comes in and goes out, as in other editors (CapCut's "In" and "Out" animations): a preset and a length for each. They are played by turning them
/// into keyframes on the text (fading, sliding, popping or zooming) when the edit is played or exported, so the text's own settings are never changed.
/// The typewriter is the exception: it shows the words one letter at a time, which the preview and the export draw themselves.
/// </summary>
public static class TextAnimations
{
    public const string Fade = "fade", SlideUp = "slide-up", SlideDown = "slide-down", SlideLeft = "slide-left", SlideRight = "slide-right", Pop = "pop", Zoom = "zoom", Typewriter = "typewriter";
    public static readonly (string? Id, string Name)[] InChoices =
    {
        (null, "None"), (Fade, "Fade in"), (SlideUp, "Slide up"), (SlideDown, "Slide down"), (SlideLeft, "Slide in from the right"), (SlideRight, "Slide in from the left"),
        (Pop, "Pop"), (Zoom, "Zoom in"), (Typewriter, "Typewriter"),
    };
    public static readonly (string? Id, string Name)[] OutChoices =
    {
        (null, "None"), (Fade, "Fade out"), (SlideUp, "Slide up"), (SlideDown, "Slide down"), (SlideLeft, "Slide out to the left"), (SlideRight, "Slide out to the right"),
        (Pop, "Pop"), (Zoom, "Zoom out"),
    };

    private const double SlideBy = 0.08;   // how far a slide travels, as a share of the frame

    /// <summary>The text with its animations turned into keyframes (the In at the start, the Out at the end, each never longer than half the item).</summary>
    public static TimelineItem Bake(TimelineItem it)
    {
        if (it.Kind != ItemKind.Text || (it.Props.AnimIn is null && it.Props.AnimOut is null)) return it;
        var p = it.Props; double len = it.Length;
        double din = it.Props.AnimIn is null || it.Props.AnimIn == Typewriter ? 0 : Math.Clamp(p.AnimInDur, 0.05, len / 2);
        double dout = it.Props.AnimOut is null ? 0 : Math.Clamp(p.AnimOutDur, 0.05, len / 2);
        if (din > 0) p = Animate(p, it.Props.AnimIn!, 0, din, true);
        if (dout > 0) p = Animate(p, it.Props.AnimOut!, len - dout, len, false);
        return it with { Props = p };
    }

    private static ItemProps Animate(ItemProps p, string anim, double t0, double t1, bool comingIn)
    {
        double at = comingIn ? t1 : t0;   // the moment the text is in its own place
        double op = p.ValueAt(KeyProp.Opacity, at), x = p.ValueAt(KeyProp.PosX, at), y = p.ValueAt(KeyProp.PosY, at), s = p.ValueAt(KeyProp.Scale, at);
        // a value going from "away" to "in place" (coming in) or the other way (going out), eased so it settles softly
        ItemProps Go(ItemProps o, KeyProp prop, double away, double place)
        {
            var (from, to) = comingIn ? (away, place) : (place, away);
            return o.WithKeyBurst(prop, t0, t1, new[] { (t0, from), (t1, to) }).SetEaseAt(prop, t0, comingIn ? Ease.EaseOut : Ease.EaseIn);
        }
        switch (anim)
        {
            case Fade: return Go(p, KeyProp.Opacity, 0, op);
            case SlideUp: return Go(Go(p, KeyProp.Opacity, 0, op), KeyProp.PosY, comingIn ? y + SlideBy : y - SlideBy, y);
            case SlideDown: return Go(Go(p, KeyProp.Opacity, 0, op), KeyProp.PosY, comingIn ? y - SlideBy : y + SlideBy, y);
            case SlideLeft: return Go(Go(p, KeyProp.Opacity, 0, op), KeyProp.PosX, comingIn ? x + SlideBy : x - SlideBy, x);
            case SlideRight: return Go(Go(p, KeyProp.Opacity, 0, op), KeyProp.PosX, comingIn ? x - SlideBy : x + SlideBy, x);
            case Zoom: return Go(Go(p, KeyProp.Opacity, 0, op), KeyProp.Scale, comingIn ? s * 0.4 : s * 1.6, s);
            case Pop:
            {
                // grows a little past its size and settles back (coming in), or swells and vanishes (going out)
                var o = Go(p, KeyProp.Opacity, 0, op);
                double mid = t0 + (t1 - t0) * 0.65;
                var frames = comingIn ? new[] { (t0, s * 0.3), (mid, s * 1.12), (t1, s) } : new[] { (t0, s), (t0 + (t1 - t0) * 0.35, s * 1.12), (t1, s * 0.3) };
                o = o.WithKeyBurst(KeyProp.Scale, t0, t1, frames).SetEaseAt(KeyProp.Scale, frames[0].Item1, Ease.EaseOut).SetEaseAt(KeyProp.Scale, frames[1].Item1, Ease.EaseInOut);
                return o;
            }
            default: return p;
        }
    }

    /// <summary>How many letters a typewriter has shown at <paramref name="t"/> seconds into the item (all of them for any other text).</summary>
    public static int Revealed(ItemProps p, double t, int letters)
    {
        if (p.AnimIn != Typewriter || letters <= 0) return letters;
        double d = Math.Max(0.05, p.AnimInDur);
        return Math.Clamp((int)Math.Floor(letters * Math.Clamp(t / d, 0, 1)), 0, letters);
    }
}
