using System.IO;
using System.Text.Json;

namespace Buffered.UI;

/// <summary>
/// Auto captions, the parts that don't need the window: turning the editor's decoded sound into what the speech recogniser reads, reading the words and their times
/// back from it, and grouping the words into short captions. Kept apart so they can be tested on their own.
/// </summary>
public static class Captions
{
    public sealed record Word(double Start, double End, string Text);
    public sealed record Line(double Start, double End, string Text, IReadOnlyList<Word>? Words = null);

    /// <summary>
    /// Writes part of the editor's decoded sound (raw 48 kHz stereo 16-bit) as a 16 kHz mono WAV file, which is what whisper reads.
    /// Every three samples are averaged into one, which also keeps out most of the sound too high for 16 kHz.
    /// </summary>
    public static void WriteWav16k(string pcm48kStereo, double fromSeconds, double seconds, string wavPath)
    {
        const int inRate = 48000, outRate = 16000, frameBytes = 4;
        long first = (long)Math.Max(0, fromSeconds * inRate) * frameBytes;
        using var src = File.OpenRead(pcm48kStereo);
        long available = Math.Max(0, src.Length - first);
        long wantBytes = (long)Math.Max(0, seconds * inRate) * frameBytes;
        long bytes = Math.Min(available, wantBytes) / (frameBytes * 3) * (frameBytes * 3);
        int outSamples = (int)(bytes / (frameBytes * 3));

        using var dst = new BinaryWriter(File.Create(wavPath));
        dst.Write("RIFF"u8); dst.Write(36 + outSamples * 2); dst.Write("WAVE"u8);
        dst.Write("fmt "u8); dst.Write(16); dst.Write((short)1); dst.Write((short)1); dst.Write(outRate); dst.Write(outRate * 2); dst.Write((short)2); dst.Write((short)16);
        dst.Write("data"u8); dst.Write(outSamples * 2);

        src.Position = first;
        var buf = new byte[frameBytes * 3 * 4096];
        long left = bytes;
        while (left > 0)
        {
            int want = (int)Math.Min(buf.Length, left);
            int got = 0;
            while (got < want) { int n = src.Read(buf, got, want - got); if (n <= 0) break; got += n; }
            got -= got % (frameBytes * 3);
            if (got == 0) break;
            for (int i = 0; i < got; i += frameBytes * 3)
            {
                int sum = 0;
                for (int k = 0; k < 3; k++)
                {
                    int o = i + k * frameBytes;
                    sum += (short)(buf[o] | buf[o + 1] << 8) + (short)(buf[o + 2] | buf[o + 3] << 8);
                }
                dst.Write((short)Math.Clamp(sum / 6, short.MinValue, short.MaxValue));
            }
            left -= got;
        }
    }

    /// <summary>
    /// The words in whisper's JSON output, in seconds from the start of the sound it was given. Markers that aren't speech, such as [BLANK_AUDIO] or (laughs), are left out.
    /// With the full output (-ojf) and whisper's word alignment (-dtw), each word's start is the moment the alignment found for its first piece: much closer to when it
    /// is said than the segment times, which spread words evenly over a segment and can be seconds off around pauses. Without it, one word per segment (-ml 1) is read.
    /// </summary>
    public static List<Word> ParseWhisperJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("transcription", out var list)) return new List<Word>();
        var starts = new List<(double Start, string Text, double SegEnd)>();
        bool aligned = false;
        foreach (var seg in list.EnumerateArray())
        {
            string segText = seg.TryGetProperty("text", out var t) ? (t.GetString() ?? "").Trim() : "";
            if (segText.Length == 0 || IsMarker(segText)) continue;
            double segFrom = seg.GetProperty("offsets").GetProperty("from").GetDouble() / 1000, segTo = seg.GetProperty("offsets").GetProperty("to").GetDouble() / 1000;
            if (seg.TryGetProperty("tokens", out var tokens) && tokens.GetArrayLength() > 0)
            {
                foreach (var tok in tokens.EnumerateArray())
                {
                    string piece = tok.GetProperty("text").GetString() ?? "";
                    if (piece.StartsWith("[_") || piece.StartsWith("<|") || piece.Trim().Length == 0) continue;
                    double dtw = tok.TryGetProperty("t_dtw", out var d) ? d.GetDouble() : -1;
                    // the alignment lands a little after the word begins: start the caption that much sooner
                    double at = dtw >= 0 ? Math.Max(0, dtw / 100 - AlignLead) : tok.GetProperty("offsets").GetProperty("from").GetDouble() / 1000;
                    aligned |= dtw >= 0;
                    bool joins = !piece.StartsWith(' ') && starts.Count > 0 || piece.Trim().All(char.IsPunctuation) && starts.Count > 0;
                    if (joins) { var last = starts[^1]; starts[^1] = last with { Text = last.Text + piece.Trim(), SegEnd = segTo }; }
                    else starts.Add((at, piece.Trim(), segTo));
                }
            }
            else
            {
                if (segText.All(char.IsPunctuation) && starts.Count > 0) { var last = starts[^1]; starts[^1] = last with { Text = last.Text + segText, SegEnd = Math.Max(last.SegEnd, segTo) }; continue; }
                starts.Add((segFrom, segText, segTo));
            }
        }
        // a word lasts until the next begins, but no longer than such a word takes to say (so a pause after it shows as a pause)
        var words = new List<Word>(starts.Count);
        for (int i = 0; i < starts.Count; i++)
        {
            var (start, text, segEnd) = starts[i];
            double next = i + 1 < starts.Count ? starts[i + 1].Start : double.PositiveInfinity;
            double say = Math.Clamp(0.12 + 0.07 * text.Length, 0.25, 0.9);
            double end = aligned ? Math.Min(next, start + say) : Math.Min(next, Math.Max(segEnd, start + 0.05));
            words.Add(new Word(start, Math.Max(start + 0.05, end), text));
        }
        return words;
    }

    /// <summary>How much sooner than whisper's alignment a word is shown: measured on recorded voice, the alignment is about 0.08 s after the word starts.</summary>
    public const double AlignLead = 0.08;

    // [BLANK_AUDIO], [MUSIC], (laughs), *sighs*: not words
    private static bool IsMarker(string text) =>
        text.StartsWith('[') && text.EndsWith(']') || text.StartsWith('(') && text.EndsWith(')') || text.StartsWith('*') && text.EndsWith('*');

    /// <summary>The words' times as stored on a caption ("start end;…", seconds from the caption's start).</summary>
    public static string EncodeWords(IEnumerable<(double Start, double End)> words) =>
        string.Join(';', words.Select(w => FormattableString.Invariant($"{w.Start:0.###} {w.End:0.###}")));

    public static List<(double Start, double End)> DecodeWords(string? words)
    {
        var list = new List<(double, double)>();
        if (string.IsNullOrEmpty(words)) return list;
        foreach (var pair in words.Split(';'))
        {
            var parts = pair.Split(' ');
            if (parts.Length == 2 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a)
                && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b)) list.Add((a, b));
        }
        return list;
    }

    /// <summary>The word being said <paramref name="t"/> seconds into a caption: the last one that has started (it stays lit until the next starts); null before the first.</summary>
    public static int? WordAt(string? words, double t)
    {
        var list = DecodeWords(words);
        int? at = null;
        for (int i = 0; i < list.Count; i++) if (list[i].Start <= t + 1e-6) at = i;
        return at;
    }

    /// <summary>
    /// Groups words into short captions, as short-video captions usually are: at most <paramref name="maxWords"/> words and about <paramref name="maxChars"/> letters,
    /// a new caption after the end of a sentence or a pause. A caption stays up until the next one starts when the gap is small, so they don't flicker.
    /// </summary>
    public static List<Line> Group(IReadOnlyList<Word> words, int maxWords = 3, int maxChars = 16, double pause = 0.45)
    {
        var lines = new List<Line>();
        var cur = new List<Word>();
        void Flush() { if (cur.Count > 0) { lines.Add(new Line(cur[0].Start, cur[^1].End, string.Join(' ', cur.Select(w => w.Text)), cur.ToList())); cur.Clear(); } }
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            int chars = cur.Sum(c => c.Text.Length + 1) + w.Text.Length;
            if (cur.Count > 0 && (cur.Count >= maxWords || chars > maxChars || w.Start - cur[^1].End > pause)) Flush();
            cur.Add(w);
            if (".?!".Contains(w.Text[^1])) Flush();
        }
        Flush();

        // each caption is up long enough to read, and until the next one when they are close
        const double minShown = 0.4, bridge = 0.3, tail = 0.15;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            double next = i + 1 < lines.Count ? lines[i + 1].Start : double.PositiveInfinity;
            double end = next - l.End <= bridge ? next : l.End + tail;
            end = Math.Max(end, l.Start + minShown);
            if (end > next) end = Math.Max(l.Start + 0.05, next);
            lines[i] = l with { End = end };
        }
        return lines;
    }
}
