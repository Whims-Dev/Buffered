namespace Buffered.UI;

/// <summary>
/// Ducking, as in other editors (Premiere's Auto Ducking): the music is turned down while other sound (game, voice) is loud, by writing volume keyframes on
/// the music clip. Sensitivity says how loud the other sound must be, the amount how far the music goes down, and the fades how quickly it goes down and back.
/// The keyframes are ordinary ones: they can be moved or changed by hand afterwards, and generating again replaces them.
/// </summary>
public static class Ducking
{
    /// <summary>Another sound on the timeline: where it is, and the loudness of its source (the loudest sample in each slice of <paramref name="BinSeconds"/>).</summary>
    public sealed record Other(double Start, double Length, double SourceIn, double Speed, float[] Bins, double BinSeconds, double Volume = 1);

    private const double Step = 0.05;   // how finely the other sound is looked at, in seconds

    /// <summary>The loudness threshold for a sensitivity from 1 (only loud sound ducks) to 10 (almost any sound ducks).</summary>
    public static double Threshold(double sensitivity) => 0.32 - (Math.Clamp(sensitivity, 1, 10) - 1) * 0.033;

    /// <summary>The stretches of the music item (in its own time) during which the other sound is loud enough, joined when the gap between them is short.</summary>
    public static List<(double From, double To)> LoudStretches(TimelineItem music, IReadOnlyList<Other> others, double sensitivity, double fade)
    {
        double thr = Threshold(sensitivity);
        var loud = new List<(double, double)>();
        double? from = null;
        int steps = (int)Math.Ceiling(music.Length / Step);
        for (int k = 0; k <= steps; k++)
        {
            double at = k * Step, t = music.Start + at;
            double level = 0;
            foreach (var o in others)
            {
                if (t < o.Start || t >= o.Start + o.Length) continue;
                double src = o.SourceIn + (t - o.Start) * o.Speed;
                int b0 = (int)(src / o.BinSeconds), b1 = (int)((src + Step * o.Speed) / o.BinSeconds);
                for (int b = Math.Max(0, b0); b <= b1 && b < o.Bins.Length; b++) level = Math.Max(level, o.Bins[b] * o.Volume);
            }
            bool on = level >= thr && k < steps;
            if (on && from is null) from = at;
            else if (!on && from is { } f) { loud.Add((f, at)); from = null; }
        }
        // short stretches are noise; gaps too short to come back up in are bridged, so the music does not pump
        var joined = new List<(double From, double To)>();
        foreach (var (a, b) in loud)
        {
            if (joined.Count > 0 && a - joined[^1].To < 2 * fade + 0.25) joined[^1] = (joined[^1].From, b);
            else joined.Add((a, b));
        }
        return joined.Where(s => s.To - s.From >= 0.15).ToList();
    }

    /// <summary>The volume keyframes (in the music item's own time) that duck it under the other sound by <paramref name="amountDb"/> (a negative number).</summary>
    public static List<Keyframe> Keys(TimelineItem music, IReadOnlyList<Other> others, double sensitivity, double amountDb, double fade)
    {
        double v = music.Props.Volume, low = v * Math.Pow(10, amountDb / 20);
        var keys = new List<Keyframe>();
        foreach (var (a, b) in LoudStretches(music, others, sensitivity, fade))
        {
            double down0 = Math.Max(0, a - fade), up1 = Math.Min(music.Length, b + fade);
            if (keys.Count == 0 || keys[^1].Time < down0 - 1e-6) keys.Add(new Keyframe(down0, v, Ease.EaseInOut));
            keys.Add(new Keyframe(Math.Max(down0, a), low));
            keys.Add(new Keyframe(Math.Min(up1, Math.Max(a, b)), low, Ease.EaseInOut));
            keys.Add(new Keyframe(up1, v));
        }
        // keyframes at the same moment would fight: keep the last
        return keys.GroupBy(k => Math.Round(k.Time, 3)).Select(g => g.Last()).OrderBy(k => k.Time).ToList();
    }
}
