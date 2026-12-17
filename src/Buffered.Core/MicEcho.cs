using System.Numerics;

namespace Buffered;

/// <summary>
/// Takes a copy of the user's own voice out of the Game sound when a clip is saved.
///
/// In VR (Steam Link) the Game track can hold the user's voice word for word, as well as the Mic track: the voice is heard twice, and turning the Mic
/// down in the editor does not take it away. The copy is exact, but how far it is from the Mic moves during a clip (measured on one clip: 34 ms before
/// the Mic at one moment, 105 ms after it two minutes later), so it is found piece by piece: in overlapping 3-second pieces, each piece's own delay
/// (earlier or later, up to half a second) and loudness are found by lining the two tracks up, and where the copy is clearly there, the Mic, moved and
/// scaled to match, is subtracted. The pieces overlap and fade into each other, so there are no clicks where one ends. Where there is no copy
/// (or the user is quiet), nothing is changed; a clip without the copy is left exactly as it was.
/// </summary>
public static class MicEcho
{
    public const int Rate = 48000;
    private const int Step = 6;                    // the search works at 8 kHz (averages of 6 samples), then is refined at 48 kHz
    private const int Piece = Rate * 3;            // pieces of 3 s, each starting 1.5 s after the last
    private const int Hop = Piece / 2;
    /// <summary>
    /// How a search is done: how far the copy may be from the reference (ms, either way), how closely a piece of Game must follow it, how much quieter
    /// Game must get where the reference sounds, the quietest level counted as sound (16-bit amplitude), and how much sound a piece needs (20 ms bits).
    /// </summary>
    private sealed record Limits(int MaxLagMs, double MinMatch, double MinReducedDb, double MinLevel, int MinBits);

    // a guessed copy of the Mic: it may be up to half a second off either way, and only clear speech is trusted
    private static readonly Limits ForMic = new(500, 0.6, 6, 2000, 10);
    // the exact sound SteamVR played (the reference IS what leaked in): only a small timing difference, and quiet speech counts too
    private static readonly Limits ForExact = new(150, 0.0, 1, 60, 3);

    public sealed record Result(bool Removed, int Pieces, int Cleaned, double Match, double LagMs, double GainDb, double ReducedDb);

    /// <summary>One piece's finding: where it starts, how far the copy is from the Mic (in samples, negative = earlier), and the scale for each Game channel.</summary>
    private sealed record Found(int Start, int Lag, double[] Gains, double Match, double Before, double After);

    /// <summary>
    /// Looks for the Mic (16-bit, <paramref name="micChannels"/>) inside Game (16-bit, <paramref name="gameChannels"/>), both raw 48 kHz files that start
    /// at the same moment, and removes it from the Game file in place where it is clearly there.
    /// </summary>
    public static Result Clean(string gamePath, int gameChannels, string micPath, int micChannels) => Clean(gamePath, gameChannels, micPath, micChannels, ForMic);

    /// <summary>
    /// Takes out of Game (16-bit, 48 kHz) exactly the sound in <paramref name="leakPath"/>: what another program (SteamVR playing the headset mic)
    /// played, recorded on its own at the same time. Only the small timing difference between the two recordings is searched for.
    /// </summary>
    public static Result RemoveExact(string gamePath, int gameChannels, string leakPath, int leakChannels) => Clean(gamePath, gameChannels, leakPath, leakChannels, ForExact);

    private static Result Clean(string gamePath, int gameChannels, string micPath, int micChannels, Limits lim)
    {
        var mic = Mono(File.ReadAllBytes(micPath), micChannels);
        var gameBytes = File.ReadAllBytes(gamePath);
        var game = Channels(gameBytes, gameChannels);
        var (result, found) = Analyse(game, mic, lim);
        if (!result.Removed) return result;

        // overlap-add: each cleaned piece takes away its scaled, moved Mic under a rising-and-falling window; two overlapping windows add up to 1.
        // A piece next to one that was not cleaned keeps a little of the voice (only half its window was taken away), so a second look takes what is left.
        for (int pass = 0; pass < 2 && found.Count > 0; pass++)
        {
            foreach (var f in found)
                for (int c = 0; c < game.Length; c++)
                {
                    var ch = game[c]; double g = f.Gains[c];
                    for (int i = 0; i < Piece; i++)
                    {
                        int t = f.Start + i, src = t - f.Lag;
                        if (t >= ch.Length) break;
                        if (t < 0) continue;
                        if (src < 0 || src >= mic.Length) continue;
                        ch[t] -= (float)(Window(i) * g * mic[src]);
                    }
                }
            if (pass == 0) found = Analyse(game, mic, lim).Found;
        }
        var output = new byte[gameBytes.Length];
        int frames = game[0].Length;
        for (int t = 0; t < frames; t++)
            for (int c = 0; c < gameChannels; c++)
            {
                short v = (short)Math.Clamp(Math.Round(game[c][t]), short.MinValue, short.MaxValue);
                int o = (t * gameChannels + c) * 2;
                output[o] = (byte)v; output[o + 1] = (byte)(v >> 8);
            }
        File.WriteAllBytes(gamePath, output);
        return result;
    }

    /// <summary>Decides where Game holds a copy of the Mic, and at what delay and loudness (changes nothing).</summary>
    public static Result Find(float[][] game, float[] mic) => Analyse(game, mic, ForMic).Result;

    /// <summary>Like <see cref="Find"/>, for an exact reference (see <see cref="RemoveExact"/>).</summary>
    public static Result FindExact(float[][] game, float[] leak) => Analyse(game, leak, ForExact).Result;

    // a window that rises and falls over a piece (a squared sine): with pieces starting half a piece apart, neighbouring windows add up to exactly 1
    private static double Window(int i) { double s = Math.Sin(Math.PI * (i + 0.5) / Piece); return s * s; }

    private static (Result Result, List<Found> Found) Analyse(float[][] game, float[] mic, Limits lim)
    {
        int n = Math.Min(game[0].Length, mic.Length);
        var found = new List<Found>();
        if (n < Rate) return (new Result(false, 0, 0, 0, 0, 0, 0), found);
        var gameMono = new float[n];
        for (int t = 0; t < n; t++) { float s = 0; foreach (var ch in game) s += ch[t]; gameMono[t] = s / game.Length; }

        // only pieces where the user speaks are looked at: the loudest 20 ms bits of the Mic, well above its quiet level
        var (speech, loudLevel) = SpeechMarks(mic, n, lim.MinLevel);
        int pieces = 0;
        int maxLag = lim.MaxLagMs * Rate / 1000;
        for (int start = -Hop; start < n; start += Hop)
        {
            int s0 = Math.Max(0, start), s1 = Math.Min(n, start + Piece);
            if (s1 - s0 < Rate / 2) continue;
            double talk = 0; for (int b = s0 / Bit; b < s1 / Bit && b < speech.Length; b++) if (speech[b]) talk++;
            if (talk < lim.MinBits) continue;   // too little sound in this piece
            pieces++;

            // 1. at 8 kHz, the delay (either way) at which this piece of Game follows the Mic best
            var (coarse, match) = BestLag(mic, gameMono, s0, s1, maxLag / Step);
            if (match < lim.MinMatch) continue;

            // 2. at 48 kHz, around it, on the bits where the user speaks
            int best = coarse * Step; double bestC = double.MinValue;
            for (int lag = coarse * Step - Step * 2; lag <= coarse * Step + Step * 2; lag++)
            {
                double c = Correlation(mic, gameMono, lag, s0, s1, speech);
                if (c > bestC) { bestC = c; best = lag; }
            }

            // 3. the scale for each channel, and how much quieter Game gets where the user speaks
            var gains = new double[game.Length];
            double before = 0, after = 0;
            for (int c = 0; c < game.Length; c++)
            {
                gains[c] = Gain(game[c], mic, best, s0, s1, speech);
                var (b0, a0) = Residual(game[c], mic, best, gains[c], s0, s1, speech);
                before += b0; after += a0;
            }
            double reduced = after <= 0 ? 99 : 10 * Math.Log10(before / after);
            if (reduced < lim.MinReducedDb || gains.Average() <= 0) continue;
            found.Add(new Found(start, best, gains, bestC, before, after));
        }
        if (found.Count == 0) return (new Result(false, pieces, 0, 0, 0, 0, 0), found);
        double totalBefore = found.Sum(f => f.Before), totalAfter = found.Sum(f => f.After);
        var lags = found.Select(f => f.Lag * 1000.0 / Rate).OrderBy(x => x).ToList();
        var gainsDb = found.Select(f => 20 * Math.Log10(Math.Max(1e-9, f.Gains.Average()))).OrderBy(x => x).ToList();
        var result = new Result(true, pieces, found.Count, found.Average(f => f.Match), lags[lags.Count / 2], gainsDb[gainsDb.Count / 2],
                                totalAfter <= 0 ? 99 : 10 * Math.Log10(totalBefore / totalAfter));
        return (result, found);
    }

    // ---- helpers

    private const int Bit = Rate / 50;   // 20 ms

    /// <summary>Which 20 ms bits of the Mic are speech: louder than 6 times (about 8 dB above) the Mic's usual level.</summary>
    private static (bool[] Marks, double Level) SpeechMarks(float[] mic, int n, double minLevel)
    {
        int count = n / Bit;
        var e = new double[count];
        for (int b = 0; b < count; b++) { double s = 0; for (int t = b * Bit; t < (b + 1) * Bit; t++) s += mic[t] * mic[t]; e[b] = s / Bit; }
        var sorted = e.OrderBy(x => x).ToArray();
        double floor = sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
        double level = Math.Max(floor * 6, minLevel * minLevel);   // and never quieter than the given level
        return (e.Select(x => x > level).ToArray(), level);
    }

    private static float[] Mono(byte[] pcm, int channels)
    {
        int frames = pcm.Length / (2 * channels);
        var x = new float[frames];
        for (int t = 0; t < frames; t++)
        {
            int s = 0;
            for (int c = 0; c < channels; c++) { int o = (t * channels + c) * 2; s += (short)(pcm[o] | pcm[o + 1] << 8); }
            x[t] = (float)s / channels;
        }
        return x;
    }

    public static float[][] Channels(byte[] pcm, int channels)
    {
        int frames = pcm.Length / (2 * channels);
        var x = new float[channels][];
        for (int c = 0; c < channels; c++) x[c] = new float[frames];
        for (int t = 0; t < frames; t++)
            for (int c = 0; c < channels; c++) { int o = (t * channels + c) * 2; x[c][t] = (short)(pcm[o] | pcm[o + 1] << 8); }
        return x;
    }

    /// <summary>
    /// For the piece <paramref name="s0"/>..<paramref name="s1"/> of the Mic: the delay, in 8 kHz samples from -<paramref name="maxLag"/> to +<paramref name="maxLag"/>,
    /// at which Game best follows it, and how closely (-1 to 1, against the part of Game it lines up with).
    /// </summary>
    private static (int Lag, double Match) BestLag(float[] mic, float[] game, int s0, int s1, int maxLag)
    {
        int len = (s1 - s0) / Step, span = len + 2 * maxLag;
        var a = new double[len]; var b = new double[span];
        for (int i = 0; i < len; i++) { double s = 0; for (int k = 0; k < Step; k++) s += mic[s0 + i * Step + k]; a[i] = s / Step; }
        for (int i = 0; i < span; i++)
        {
            int t = s0 + (i - maxLag) * Step; double s = 0;
            if (t >= 0 && t + Step <= game.Length) for (int k = 0; k < Step; k++) s += game[t + k];
            b[i] = s / Step;
        }
        double ma = a.Average(); for (int i = 0; i < len; i++) a[i] -= ma;
        double ea = a.Sum(x => x * x);
        if (ea <= 0) return (0, 0);
        int size = 1; while (size < len + span) size <<= 1;
        var fa = new Complex[size]; var fb = new Complex[size];
        for (int i = 0; i < len; i++) fa[i] = a[i];
        for (int i = 0; i < span; i++) fb[i] = b[i];
        Fft(fa, false); Fft(fb, false);
        for (int i = 0; i < size; i++) fb[i] *= Complex.Conjugate(fa[i]);
        Fft(fb, true);
        // running energy of the part of Game each delay lines up with
        var cum = new double[span + 1]; for (int i = 0; i < span; i++) cum[i + 1] = cum[i] + b[i] * b[i];
        int best = 0; double bestV = double.MinValue;
        for (int k = 0; k <= 2 * maxLag; k++)
        {
            double eb = cum[k + len] - cum[k];
            if (eb <= 0) continue;
            double v = fb[k].Real / Math.Sqrt(ea * eb);
            if (v > bestV) { bestV = v; best = k - maxLag; }
        }
        return (best, bestV);
    }

    private static void Fft(Complex[] x, bool inverse)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                Complex w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = x[i + k]; var v = x[i + k + len / 2] * w;
                    x[i + k] = u + v; x[i + k + len / 2] = u - v;
                    w *= wl;
                }
            }
        }
        if (inverse) for (int i = 0; i < n; i++) x[i] /= n;
    }

    // the speech bits of a piece, as sample ranges of the Mic
    private static IEnumerable<(int From, int To)> Talk(bool[] speech, int s0, int s1)
    {
        for (int b = s0 / Bit; b < speech.Length && (b + 1) * Bit <= s1; b++)
            if (speech[b] && b * Bit >= s0) yield return (b * Bit, (b + 1) * Bit);
    }

    private static double Correlation(float[] mic, float[] game, int lag, int s0, int s1, bool[] speech)
    {
        double ab = 0, aa = 0, bb = 0;
        foreach (var (from, to) in Talk(speech, s0, s1))
            for (int t = from; t < to; t++)
            {
                int u = t + lag; if (u < 0 || u >= game.Length) continue;
                ab += mic[t] * game[u]; aa += mic[t] * mic[t]; bb += game[u] * game[u];
            }
        return ab / Math.Sqrt(aa * bb + 1e-9);
    }

    // the scale that makes the moved Mic match Game best where the user speaks (least squares)
    private static double Gain(float[] game, float[] mic, int lag, int s0, int s1, bool[] speech)
    {
        double ab = 0, aa = 0;
        foreach (var (from, to) in Talk(speech, s0, s1))
            for (int t = from; t < to; t++)
            {
                int u = t + lag; if (u < 0 || u >= game.Length) continue;
                ab += mic[t] * (double)game[u]; aa += mic[t] * (double)mic[t];
            }
        return aa <= 0 ? 0 : ab / aa;
    }

    // Game's energy where the user speaks, before and after taking the moved, scaled Mic away
    private static (double Before, double After) Residual(float[] game, float[] mic, int lag, double g, int s0, int s1, bool[] speech)
    {
        double before = 0, after = 0;
        foreach (var (from, to) in Talk(speech, s0, s1))
            for (int t = from; t < to; t++)
            {
                int u = t + lag; if (u < 0 || u >= game.Length) continue;
                double y = game[u], r = y - g * mic[t];
                before += y * y; after += r * r;
            }
        return (before, after);
    }
}
