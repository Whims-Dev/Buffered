using System.Globalization;
using System.Text;

namespace Buffered.UI;

/// <summary>How the finished video should be made.</summary>
public sealed record ExportOptions(int Width, int Height, int Fps, int Cq, int Crf, bool Gpu, bool Normalize = false);

/// <summary>
/// Turns an edit into one ffmpeg command: every picture item is scaled, faded and laid over a black picture at its time, every sound item is delayed to its time, given its volume
/// and fades, and all of them are mixed. Text and pictures that are drawn by the editor are passed in as ready-made images (so the export looks the same as the preview).
/// Nothing here runs ffmpeg or touches the screen, so it can be tested on its own.
/// </summary>
public static class ExportGraph
{
    /// <summary>How far a shake moves the picture (a share of the frame) and how much it zooms in to hide the edges, at full strength. The editor's preview uses the same numbers.</summary>
    public const double ShakeSideShare = 0.02, ShakeZoomShare = 0.05;

    /// <summary>How bright the blurred background behind a picture is kept (1 = as bright as the picture), so the picture stands out. The preview uses the same number.</summary>
    public const double BackdropShade = 0.6;

    /// <summary>The filters this command needs; an ffmpeg without them cannot make the export.</summary>
    public static readonly string[] RequiredFilters =
    {
        "color", "overlay", "fade", "colorchannelmixer", "setpts", "fps", "scale", "pad", "format", "atempo", "volume", "afade", "adelay", "amix", "alimiter", "aformat", "aresample", "apad", "tpad", "trim",
    };

    /// <summary>Shorts, Reels and TikTok take tall videos; Shorts and Reels go up to 3 minutes (a longer upload is not shown as a Short).</summary>
    public const double ShortLimit = 180;

    /// <summary>What the length of a video means for Shorts, Reels and TikTok.</summary>
    public static string LengthNote(double seconds)
    {
        string len = $"{(int)(seconds / 60)}:{(int)(seconds % 60):00}";
        if (seconds > ShortLimit) return $"It is {len} long: over 3 minutes, so YouTube shows it as a normal video instead of a Short, and Reels stop at 3 minutes. Trim it, or post it as a normal video.";
        if (seconds > 60) return $"It is {len} long. Shorts and Reels take up to 3 minutes, but most Shorts are under a minute.";
        return $"It is {len} long: fine for Shorts, TikTok and Reels.";
    }

    public sealed record Plan(List<string> InputArgs, string FilterGraph, bool HasAudio, double Duration);

    /// <param name="pcmFor">The decoded sound file (raw 48 kHz stereo 16-bit) for a sound item, or null if it is not available.</param>
    /// <param name="layerFor">The ready-made full-size picture (PNG) of a text item.</param>
    /// <param name="sequenceFor">For a moving picture (a GIF) drawn out as numbered pictures by the editor: the pattern of their files (such as "dir\\%05d.png"), one for each frame of the export; null for a still.</param>
    public static Plan Build(Project p, ExportOptions o, Func<TimelineItem, string?> pcmFor, Func<TimelineItem, string?> layerFor, Func<TimelineItem, string?>? sequenceFor = null)
    {
        double total = Math.Max(0.1, p.Duration);
        var inputs = new List<string> { "-f", "lavfi", "-i", $"color=c=black:s={o.Width}x{o.Height}:r={o.Fps}:d={N(total)}" };
        int index = 1;                                   // input 0 is the black picture
        var graph = new StringBuilder();
        string last = "0:v";
        int layer = 0;

        // lanes at the top of the list are drawn last (on top)
        foreach (var track in p.Tracks.Reverse().Where(t => t.Kind != TrackKind.Audio && !t.Hidden))
            foreach (var it in track.Items.Where(i => i.Kind != ItemKind.Effect).OrderBy(i => i.Start))
            {
                double len = it.Length;
                string tag = $"v{layer++}";
                string fades = Fades(it, len);
                bool fadingOpacity = it.Props.HasKeys(KeyProp.Opacity);
                bool turned = it.Props.HasKeys(KeyProp.Rotation) || Math.Abs(it.Props.Rotation) > 0.01;
                bool alpha = fades.Length > 0 || fadingOpacity || it.Props.Opacity < 0.999 || turned;
                string post = fades.Length > 0 ? "," + fades : "";
                if (fadingOpacity) post += OpacityCommands(it, o.Fps, tag);                                           // animated opacity: commands change the filter as the frames go by
                else if (it.Props.Opacity < 0.999) post += $",colorchannelmixer=aa={N(it.Props.Opacity)}";
                string x = PositionExpr(it, KeyProp.PosX, o.Width) + CropShift(it.Props, "x"), y = PositionExpr(it, KeyProp.PosY, o.Height) + CropShift(it.Props, "y");   // where the middle of the picture goes (the keyframe times are on the timeline)

                if (it.Kind == ItemKind.Video)
                {
                    inputs.AddRange(new[] { "-ss", N(it.SourceIn), "-t", N(it.SourceOut - it.SourceIn), "-i", it.Source });
                    // the picture of a file is often a little shorter than its sound: its last picture is held until the item ends (and no longer), so the end is never black
                    graph.Append($"[{index}:v]setpts=(PTS-STARTPTS)/{N(it.Props.Speed)},fps={o.Fps},tpad=stop_mode=clone:stop_duration={N(len)},trim=duration={N(len)},setpts=PTS-STARTPTS");
                    if (it.Props.Backdrop)
                    {
                        // a blurred, darkened copy that covers the whole frame goes down first, under the picture. The blur is made by shrinking the picture to a
                        // few dozen pixels and enlarging it again smoothly (Buffered's video tools have no blur filter, and this is also much quicker for a big blur).
                        string bfade = fades.Length > 0 ? ",format=yuva420p," + fades : "";
                        graph.Append($",split[m{tag}][k{tag}];");
                        graph.Append($"[k{tag}]scale={o.Width}:{o.Height}:force_original_aspect_ratio=increase,crop={o.Width}:{o.Height}").Append(BlurBySize(o.Width, o.Height));
                        graph.Append($",colorchannelmixer=rr={N(BackdropShade)}:gg={N(BackdropShade)}:bb={N(BackdropShade)}{bfade},setpts=PTS+{N(it.Start)}/TB[kb{tag}];");
                        graph.Append($"[{last}][kb{tag}]overlay=0:0:eof_action=pass:format=auto[k{layer}];");
                        last = $"k{layer}";
                        graph.Append($"[m{tag}]scale={o.Width}:{o.Height}:force_original_aspect_ratio=decrease");
                    }
                    else graph.Append($",scale={o.Width}:{o.Height}:force_original_aspect_ratio=decrease");
                    graph.Append(CropBy(it.Props));
                    graph.Append(ScaleBy(it, "iw", "ih", 1));                                                           // zoomed in or out; what goes past the frame is cut off by the overlay
                    graph.Append(alpha ? ",format=yuva420p" : "").Append(RotateBy(it)).Append(post).Append($",setpts=PTS+{N(it.Start)}/TB[{tag}];");
                    graph.Append($"[{last}][{tag}]overlay=x={x}-overlay_w/2:y={y}-overlay_h/2:eof_action=pass:format=auto[o{layer}];");
                }
                else if (it.Kind == ItemKind.Image)
                {
                    if (sequenceFor?.Invoke(it) is { } sequence) inputs.AddRange(new[] { "-framerate", o.Fps.ToString(CultureInfo.InvariantCulture), "-t", N(len), "-i", sequence });
                    else inputs.AddRange(new[] { "-loop", "1", "-framerate", o.Fps.ToString(CultureInfo.InvariantCulture), "-t", N(len), "-i", it.Source });
                    // a picture is 40% of the frame's width at scale 1
                    graph.Append($"[{index}:v]").Append(ScaleBy(it, N(o.Width * 0.4), "-2", 0, firstInChain: true)).Append(",format=rgba").Append(CropBy(it.Props)).Append(RotateBy(it)).Append(post).Append($",setpts=PTS-STARTPTS+{N(it.Start)}/TB[{tag}];");
                    graph.Append($"[{last}][{tag}]overlay=x={x}-overlay_w/2:y={y}-overlay_h/2:eof_action=pass:format=auto[o{layer}];");
                }
                else   // text: a tight picture of the words, drawn by the editor at its biggest size and scaled down to what each moment needs
                {
                    string? png = layerFor(it);
                    if (png is null) { layer--; continue; }
                    if (sequenceFor?.Invoke(it) is { } words) inputs.AddRange(new[] { "-framerate", o.Fps.ToString(CultureInfo.InvariantCulture), "-t", N(len), "-i", words });   // a typewriter: a picture for every frame
                    else inputs.AddRange(new[] { "-loop", "1", "-framerate", o.Fps.ToString(CultureInfo.InvariantCulture), "-t", N(len), "-i", png });
                    graph.Append($"[{index}:v]format=rgba").Append(TextScaleBy(it)).Append(RotateBy(it)).Append(post).Append($",setpts=PTS-STARTPTS+{N(it.Start)}/TB[{tag}];");
                    graph.Append($"[{last}][{tag}]overlay=x={x}-overlay_w/2:y={y}-overlay_h/2:eof_action=pass:format=auto[o{layer}];");
                }
                last = $"o{layer}";
                index++;
            }
        // effects act on everything drawn so far, one after another in the order they start
        foreach (var fx in p.Tracks.Where(t => t.Kind == TrackKind.Effect && !t.Hidden).SelectMany(t => t.Items).Where(i => !Transitions.Blends(i)).OrderBy(i => i.Start))
        {
            double s0 = fx.Start, d = Math.Max(0.05, fx.Length);
            string tag = $"fx{layer++}";
            if (Effects.IsTransition(fx.Props.Effect))
            {
                // a sheet of colour that fades in, holds and fades out again over the picture; the effect's properties say which colour and how it is shaped
                var (attack, hold, release) = Effects.Shape(fx.Props);
                string hex = Effects.ColorOf(fx.Props).TrimStart('#');
                string c = hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "0x" + hex : "black";
                graph.Append($"color=c={c}:s={o.Width}x{o.Height}:r={o.Fps}:d={N(d)},format=rgba");
                if (attack * d > 0.001) graph.Append($",fade=t=in:st=0:d={N(attack * d)}:alpha=1");
                if (release * d > 0.001) graph.Append($",fade=t=out:st={N((attack + hold) * d)}:d={N(release * d)}:alpha=1");
                graph.Append($",setpts=PTS+{N(s0)}/TB[{tag}];");
                graph.Append($"[{last}][{tag}]overlay=eof_action=pass:format=auto[o{layer}];");
            }
            else
            {
                // a shake: a copy of the picture, zoomed in a little and moved about, shown over the picture while the effect lasts. Both die away as it goes on.
                string env = $"max(0,1-(t-{N(s0)})/{N(d)})";
                double amt = Math.Max(0.1, fx.Props.Amount);
                graph.Append($"[{last}]split[s{tag}][b{tag}];");
                graph.Append($"[b{tag}]scale=w='trunc(iw*(1+{N(ShakeZoomShare * amt)}*{env})/2)*2':h='trunc(ih*(1+{N(ShakeZoomShare * amt)}*{env})/2)*2':eval=frame,");
                graph.Append($"crop=w={o.Width}:h={o.Height}:x='(iw-ow)/2+{N(ShakeSideShare * o.Width * amt)}*sin(2*PI*17*(t-{N(s0)}))*{env}':y='(ih-oh)/2+{N(ShakeSideShare * o.Height * amt)}*cos(2*PI*23*(t-{N(s0)}))*{env}'[h{tag}];");
                graph.Append($"[s{tag}][h{tag}]overlay=enable='between(t,{N(s0)},{N(s0 + d)})':eof_action=pass:format=auto[o{layer}];");
            }
            last = $"o{layer}";
        }
        graph.Append($"[{last}]format=yuv420p[vout]");

        // sound
        var sounds = new List<string>();
        int a = 0;
        foreach (var track in p.Tracks.Where(t => t.IsHeardIn(p)))
            foreach (var it in track.Items.OrderBy(i => i.Start))
            {
                string? pcm = pcmFor(it);
                if (pcm is null) continue;
                double len = it.Length;
                inputs.AddRange(new[] { "-f", "s16le", "-ar", "48000", "-ac", "2", "-ss", N(it.SourceIn), "-t", N(it.SourceOut - it.SourceIn), "-i", pcm });
                string tag = $"a{a++}";
                var chain = new StringBuilder($"[{index}:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo");
                foreach (var t in TempoSteps(it.Props.Speed)) chain.Append($",atempo={N(t)}");
                if (it.Props.HasKeys(KeyProp.Volume)) chain.Append($",volume=volume='{Curve(it.Props.FramesOf(KeyProp.Volume), 0)}':eval=frame");   // animated volume: a line between the keyframes, worked out as the sound goes by
                else if (Math.Abs(it.Props.Volume - 1) > 0.001) chain.Append($",volume={N(it.Props.Volume)}");
                var (soundIn, soundOut) = it.Fades;
                if (soundIn > 0.001) chain.Append($",afade=t=in:st=0:d={N(soundIn)}");
                if (soundOut > 0.001) chain.Append($",afade=t=out:st={N(Math.Max(0, len - soundOut))}:d={N(soundOut)}");
                long ms = (long)Math.Round(it.Start * 1000);
                if (ms > 0) chain.Append($",adelay={ms}|{ms}");
                chain.Append($"[{tag}]");
                graph.Append(';').Append(chain);
                sounds.Add($"[{tag}]");
                index++;
            }
        if (sounds.Count == 1) graph.Append($";{sounds[0]}alimiter=limit=0.95{Loud(o)},apad=whole_dur={N(total)}[aout]");
        else if (sounds.Count > 1) graph.Append($";{string.Concat(sounds)}amix=inputs={sounds.Count}:normalize=0:duration=longest,alimiter=limit=0.95{Loud(o)},apad=whole_dur={N(total)}[aout]");

        return new Plan(inputs, graph.ToString(), sounds.Count > 0, total);
    }

    /// <summary>How big (scale times text size, as a share of the frame's height) a text item's picture is drawn: the biggest it ever gets, so it is only ever made smaller (which stays sharp).</summary>
    public static double TextRenderSize(ItemProps p) =>
        Math.Max(p.Scale, p.HasKeys(KeyProp.Scale) ? p.FramesOf(KeyProp.Scale).Max(f => f.Value) : 0) * Math.Max(p.TextSize, p.HasKeys(KeyProp.TextSize) ? p.FramesOf(KeyProp.TextSize).Max(f => f.Value) : 0);

    /// <summary>The filter that shrinks a text item's picture to the size it has at each moment (its scale times its text size, either of which may be animated).</summary>
    private static string TextScaleBy(TimelineItem it)
    {
        var p = it.Props;
        double biggest = TextRenderSize(p);
        if (!p.HasKeys(KeyProp.Scale) && !p.HasKeys(KeyProp.TextSize))
        {
            double s = p.Scale * p.TextSize / biggest;
            return Math.Abs(s - 1) < 0.001 ? "" : $",scale=trunc(iw*{N(s)}/2)*2:trunc(ih*{N(s)}/2)*2";
        }
        string sc = p.HasKeys(KeyProp.Scale) ? Curve(p.FramesOf(KeyProp.Scale), 0) : N(p.Scale);
        string sz = p.HasKeys(KeyProp.TextSize) ? Curve(p.FramesOf(KeyProp.TextSize), 0) : N(p.TextSize);
        string expr = $"({sc})*({sz})/{N(biggest)}";
        return $",scale=w='trunc(iw*({expr})/2)*2':h='trunc(ih*({expr})/2)*2':eval=frame";
    }

    /// <summary>
    /// A strong, smooth blur from resizing alone: the picture is shrunk to about a sixtieth of its width (averaging), then doubled in size step by step with smooth
    /// resizing until it is full size again. One big enlargement leaves a visible grid; small steps don't.
    /// </summary>
    public static string BlurBySize(int w, int h)
    {
        int sw = Math.Max(4, w / 60 / 2 * 2), sh = Math.Max(4, (int)Math.Round(sw * (double)h / w / 2) * 2);
        var s = new StringBuilder($",scale={sw}:{sh}:flags=area");
        while (sw * 2 < w) { sw *= 2; sh *= 2; s.Append($",scale={sw}:{sh}:flags=bilinear"); }
        return s.Append($",scale={w}:{h}:flags=bilinear").ToString();
    }

    /// <summary>Evens out the loudness to what video sites play at (-14 LUFS), so the clip is not much quieter or louder than others.</summary>
    private static string Loud(ExportOptions o) => o.Normalize ? ",loudnorm=I=-14:TP=-1.5:LRA=11,aresample=48000" : "";

    private static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Cuts the edges off a picture (each is a share of its width or height). Not for text.</summary>
    private static string CropBy(ItemProps p) => !p.HasCrop ? "" :
        $",crop=w='trunc(iw*{N(1 - p.CropL - p.CropR)}/2)*2':h='trunc(ih*{N(1 - p.CropT - p.CropB)}/2)*2':x='iw*{N(p.CropL)}':y='ih*{N(p.CropT)}'";

    /// <summary>
    /// What to add to a picture's overlay position so that what is left after cropping stays where it was on the frame: the middle of what is left is off the middle of the
    /// whole picture by half of the difference between the cut edges (the whole picture's size is worked out from the cropped size).
    /// </summary>
    private static string CropShift(ItemProps p, string axis)
    {
        if (!p.HasCrop) return "";
        return axis == "x" ? $"+({N((p.CropL - p.CropR) / 2)})*overlay_w/{N(1 - p.CropL - p.CropR)}" : $"+({N((p.CropT - p.CropB) / 2)})*overlay_h/{N(1 - p.CropT - p.CropB)}";
    }

    /// <summary>
    /// Turns a picture by the item's rotation (degrees, clockwise), leaving transparent corners. The picture is made big enough for the biggest turn it ever has, so its size stays the same
    /// as the angle changes (it is centred when it is laid over the frame, so it turns about its middle).
    /// </summary>
    private static string RotateBy(TimelineItem it)
    {
        const double rad = Math.PI / 180;
        var p = it.Props;
        if (p.HasKeys(KeyProp.Rotation))
        {
            double biggest = p.FramesOf(KeyProp.Rotation).Max(f => Math.Abs(f.Value)) * rad;
            return $",rotate=a='{Curve(p.FramesOf(KeyProp.Rotation), 0, rad)}':c=none:ow=rotw({N(Math.Max(0.01, biggest))}):oh=roth({N(Math.Max(0.01, biggest))})";
        }
        if (Math.Abs(p.Rotation) < 0.01) return "";
        return $",rotate=a={N(p.Rotation * rad)}:c=none:ow=rotw({N(p.Rotation * rad)}):oh=roth({N(p.Rotation * rad)})";
    }

    /// <summary>
    /// An expression in <c>t</c> (seconds) that follows a line between keyframes: the first value before the first keyframe, the last after the last. The keyframe times
    /// are counted from <paramref name="offset"/>, so use the item's start for a time on the timeline, or 0 for a time inside the item.
    /// </summary>
    public static string Curve(IReadOnlyList<Keyframe> frames, double offset, double scaleValues = 1)
    {
        string V(Keyframe k) => N(k.Value * scaleValues);
        string expr = V(frames[^1]);
        for (int i = frames.Count - 1; i >= 1; i--)
        {
            double t0 = offset + frames[i - 1].Time, t1 = offset + frames[i].Time;
            string u = $"(t-{N(t0)})/{N(t1 - t0)}";
            string seg = t1 - t0 <= 1e-6 ? V(frames[i]) : $"{V(frames[i - 1])}+({N(frames[i].Value * scaleValues - frames[i - 1].Value * scaleValues)})*{Keyframe.ShapeExpr(frames[i - 1].Ease, u)}";   // eased as the keyframe says
            expr = $"if(lt(t,{N(t1)}),{seg},{expr})";
        }
        return $"if(lt(t,{N(offset + frames[0].Time)}),{V(frames[0])},{expr})";
    }

    /// <summary>Where (in pixels) the middle of a picture is: a number, or an expression in the timeline time when the position is animated.</summary>
    private static string PositionExpr(TimelineItem it, KeyProp prop, int size) =>
        it.Props.HasKeys(prop) ? $"'{Curve(it.Props.FramesOf(prop), it.Start, size)}'" : N(it.Props.Base(prop) * size);

    /// <summary>
    /// The filter that sizes a picture by the item's Scale: nothing when the scale is 1, a fixed size when it is not animated, a size worked out for every frame when it is.
    /// <paramref name="baseW"/> and <paramref name="baseH"/> are the expressions for the unscaled size ("iw" and "ih" for a picture that is already the right size).
    /// </summary>
    private static string ScaleBy(TimelineItem it, string baseW, string baseH, double unitScale, bool firstInChain = false, double divideBy = 1)
    {
        string lead = firstInChain ? "" : ",";
        bool animated = it.Props.HasKeys(KeyProp.Scale);
        double s = it.Props.Scale / divideBy;
        if (!animated && Math.Abs(s - unitScale) < 0.001 && !firstInChain) return "";
        if (animated)
        {
            string expr = Curve(it.Props.FramesOf(KeyProp.Scale), 0, 1 / divideBy);
            string w = baseW == "-2" ? "-2" : $"'trunc(({baseW})*({expr})/2)*2'", h = baseH == "-2" ? "-2" : $"'trunc(({baseH})*({expr})/2)*2'";
            return $"{lead}scale=w={w}:h={h}:eval=frame";
        }
        string ws = baseW == "-2" ? "-2" : $"trunc(({baseW})*{N(s)}/2)*2", hs = baseH == "-2" ? "-2" : $"trunc(({baseH})*{N(s)}/2)*2";
        return $"{lead}scale={ws}:{hs}";
    }

    /// <summary>
    /// Animated opacity: a filter that is told a new opacity for every frame (or every few frames for a long item) by a list of commands, named so the commands find it.
    /// The commands are timed from the start of the item.
    /// </summary>
    private static string OpacityCommands(TimelineItem it, int fps, string tag)
    {
        double step = Math.Max(1.0 / fps, it.Length / 700);
        var cmds = new StringBuilder();
        for (double t = 0; t <= it.Length + 1e-6; t += step)
            cmds.Append($"{N(t)} colorchannelmixer@op{tag} aa {N(Math.Clamp(it.Props.ValueAt(KeyProp.Opacity, t), 0, 1))};");
        return $",sendcmd=c='{cmds}',colorchannelmixer@op{tag}=aa={N(it.Props.ValueAt(KeyProp.Opacity, 0))}";
    }

    /// <summary>Filters beyond the usual ones that this particular edit needs (the video tools must have them).</summary>
    public static IEnumerable<string> ExtraFiltersFor(Project p)
    {
        var picture = p.Items.Where(i => i.Kind != ItemKind.Audio).ToList();
        if (picture.Any(i => i.Props.HasKeys(KeyProp.Opacity))) yield return "sendcmd";
        if (picture.Any(i => i.Props.HasKeys(KeyProp.Rotation) || Math.Abs(i.Props.Rotation) > 0.01)) yield return "rotate";
        if (picture.Any(i => i.Kind is ItemKind.Video or ItemKind.Image && i.Props.HasCrop)) yield return "crop";
        if (p.Items.Any(i => i.Kind == ItemKind.Effect && i.Props.Effect == Effects.Shake)) { yield return "split"; yield return "crop"; }
        if (picture.Any(i => i.Kind == ItemKind.Video && i.Props.Backdrop)) { yield return "split"; yield return "crop"; }
    }

    /// <summary>The fade in and fade out of an item on its alpha channel (picture items).</summary>
    private static string Fades(TimelineItem it, double len)
    {
        var parts = new List<string>();
        var (fin, fout) = it.Fades;
        if (fin > 0.001) parts.Add($"fade=t=in:st=0:d={N(fin)}:alpha=1");
        if (fout > 0.001) parts.Add($"fade=t=out:st={N(Math.Max(0, len - fout))}:d={N(fout)}:alpha=1");
        return string.Join(",", parts);
    }

    /// <summary>atempo only accepts 0.5 to 2 at a time, so a bigger change is made in steps.</summary>
    public static IEnumerable<double> TempoSteps(double speed)
    {
        if (Math.Abs(speed - 1) < 0.001) yield break;
        while (speed > 2) { yield return 2; speed /= 2; }
        while (speed < 0.5) { yield return 0.5; speed /= 0.5; }
        yield return speed;
    }

    /// <summary>The ffmpeg arguments for the whole export.</summary>
    public static List<string> Arguments(Plan plan, ExportOptions o, string output, bool gpu)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-progress", "pipe:1", "-nostats" };
        a.AddRange(plan.InputArgs);
        a.AddRange(new[] { "-filter_complex", plan.FilterGraph, "-map", "[vout]" });
        if (plan.HasAudio) a.AddRange(new[] { "-map", "[aout]" });
        a.AddRange(gpu
            ? new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", o.Cq.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-g", (o.Fps * 2).ToString(CultureInfo.InvariantCulture) }
            : new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", o.Crf.ToString(CultureInfo.InvariantCulture), "-g", (o.Fps * 2).ToString(CultureInfo.InvariantCulture) });
        a.AddRange(new[] { "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-r", o.Fps.ToString(CultureInfo.InvariantCulture) });
        if (plan.HasAudio) a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-ac", "2" });
        a.AddRange(new[] { "-t", plan.Duration.ToString("0.###", CultureInfo.InvariantCulture), "-movflags", "+faststart", output });
        return a;
    }
}
