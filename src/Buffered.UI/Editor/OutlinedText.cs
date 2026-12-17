using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Buffered.UI;

/// <summary>
/// Words drawn as a shape, so they can have an outline (WPF's own text has none). The editor's preview and the export both use this, so the words look the same in both.
/// A background box, if there is one, is drawn behind the words with a little room around them. The shadow is drawn here too, as soft layers of the words' shape,
/// and not with a graphics-card effect: those could come out as a black box over the words when the graphics card was busy with a game.
/// </summary>
public sealed class OutlinedText : FrameworkElement
{
    public string Text { get; set; } = "";
    public FontFamily Font { get; set; } = new("Segoe UI");
    /// <summary>A weight the font must have (the bundled "Black" fonts), whatever Bold says.</summary>
    public FontWeight? Weight { get; set; }
    public double Size { get; set; } = 24;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public Brush Fill { get; set; } = Brushes.White;
    public Brush? Stroke { get; set; }
    public double StrokeWidth { get; set; }
    public Brush? Box { get; set; }
    /// <summary>0 for no shadow, 1 for the usual soft one, up to 3 for a heavy one.</summary>
    public double Shadow { get; set; } = 1;
    /// <summary>The word (counted from 0) drawn in <see cref="HighlightFill"/>: the one being said in a caption.</summary>
    public int? HighlightWord { get; set; }
    public Brush? HighlightFill { get; set; }
    /// <summary>How many letters are shown (a typewriter); null for all of them. The words keep their place: the rest are only hidden.</summary>
    public int? Reveal { get; set; }

    private static Brush BrushOf(string? hex, Brush fallback)
    {
        try { return hex is null ? fallback : (Brush)new BrushConverter().ConvertFromString(hex)!; }
        catch (FormatException) { return fallback; }
    }

    /// <summary>Sets everything from an item's properties. <paramref name="size"/> is the size in pixels; the outline is a share of it.</summary>
    public void Apply(ItemProps p, double size)
    {
        Text = p.Text ?? ""; Size = Math.Max(4, size);
        (Font, Weight) = TextStyles.FontOf(p.Font);
        Bold = p.Bold; Italic = p.Italic;
        Fill = BrushOf(p.Color, Brushes.White);
        StrokeWidth = p.Outline * Size; Stroke = p.Outline > 0 ? BrushOf(p.OutlineColor, Brushes.Black) : null;
        Box = p.Box is null ? null : BrushOf(p.Box, Brushes.Black);
        Shadow = Math.Clamp(p.Shadow, 0, 3);
        HighlightFill = p.Highlight is null || p.Words is null ? null : BrushOf(p.Highlight, Brushes.Yellow);
        InvalidateMeasure(); InvalidateVisual();
    }

    private FormattedText Format()
    {
        var weight = Weight ?? (Bold ? FontWeights.Bold : FontWeights.Normal);
        var f = new FormattedText(string.IsNullOrEmpty(Text) ? " " : Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Font, Italic ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal), Math.Max(4, Size), Fill, 1.0)
        { TextAlignment = TextAlignment.Center };
        return f;
    }

    // the shadow: how far down and right it falls, how far it spreads, and how dark it is
    private double ShadowOffset => Size * 0.035 * Shadow;
    private double ShadowSpread => Size * (0.08 + 0.05 * Math.Min(Shadow, 2));
    private double ShadowDark => Math.Min(0.92, 0.75 * Shadow);

    private double Room
    {
        get
        {
            double r = Box is null ? StrokeWidth / 2 : Math.Max(StrokeWidth / 2, Size * 0.25);
            if (Shadow > 0.01 && Box is null) r = Math.Max(r, StrokeWidth + ShadowSpread + ShadowOffset);
            return r;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var f = Format();
        return new Size(f.WidthIncludingTrailingWhitespace + 2 * Room, f.Height + 2 * Room);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var f = Format();
        double room = Room;
        double w = f.WidthIncludingTrailingWhitespace + 2 * room, h = f.Height + 2 * room;
        if (Box is not null) dc.DrawRoundedRectangle(Box, null, new Rect(0, 0, w, h), Size * 0.18, Size * 0.18);
        f.MaxTextWidth = Math.Max(1, f.WidthIncludingTrailingWhitespace);
        var origin = new Point(room, room);
        var geometry = f.BuildGeometry(origin);
        geometry.Freeze();
        bool clipped = false;
        if (Reveal is { } shown && shown < (Text ?? "").Length)
        {
            var letters = shown <= 0 ? null : f.BuildHighlightGeometry(origin, 0, shown);
            // the letters' boxes, grown by the outline and shadow so they are not cut off
            dc.PushClip(letters is null ? Geometry.Empty : new CombinedGeometry(GeometryCombineMode.Union, letters, letters.GetWidenedPathGeometry(new Pen(Brushes.Black, (StrokeWidth + ShadowSpread + ShadowOffset) * 2 + 2))));
            clipped = true;
        }
        bool outlined = Stroke is not null && StrokeWidth > 0.01;
        if (Shadow > 0.01 && Box is null)
        {
            // soft layers, each a little wider and fainter, so the shadow fades out from the words' edge; together they are as dark as ShadowDark
            const int layers = 5;
            double each = 1 - Math.Pow(1 - ShadowDark, 1.0 / layers);
            var shade = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * each), 0, 0, 0)); shade.Freeze();
            dc.PushTransform(new TranslateTransform(ShadowOffset, ShadowOffset));
            for (int i = 0; i < layers; i++)
            {
                double width = (outlined ? StrokeWidth * 2 : 0) + ShadowSpread * 2 * (i + 1) / layers;
                dc.DrawGeometry(shade, new Pen(shade, width) { LineJoin = PenLineJoin.Round }, geometry);
            }
            dc.Pop();
        }
        if (outlined) dc.DrawGeometry(Fill, new Pen(Stroke, StrokeWidth * 2) { LineJoin = PenLineJoin.Round }, geometry);   // the outline is drawn under, twice as wide, so half of it shows outside the letters
        dc.DrawGeometry(Fill, null, geometry);
        if (HighlightFill is not null && HighlightWord is { } k && WordRange(Text, k) is { } r)
        {
            dc.PushClip(f.BuildHighlightGeometry(origin, r.Start, r.Length));
            dc.DrawGeometry(HighlightFill, null, geometry);
            dc.Pop();
        }
        if (clipped) dc.Pop();
    }

    /// <summary>Where the <paramref name="index"/>th word (counted from 0, words split by spaces) is in the text.</summary>
    public static (int Start, int Length)? WordRange(string? text, int index)
    {
        if (string.IsNullOrEmpty(text) || index < 0) return null;
        int n = -1, i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            if (++n == index) return (start, i - start);
        }
        return null;
    }
}
