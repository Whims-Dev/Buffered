using System.Windows;
using System.Windows.Media;

namespace Buffered.UI;

/// <summary>
/// The fonts that come with Buffered (the heavy ones creators use for captions: Montserrat, Poppins, Anton, Bebas Neue, Bangers, Luckiest Guy, all free to share)
/// and the ready-made caption looks built from them.
/// </summary>
public static class TextStyles
{
    /// <summary>Where the bundled font files are: inside the app (they are part of it), or a folder when they are drawn outside the app (the tests).</summary>
    public static Uri FontRoot
    {
        // (touching PackUriHelper makes sure "pack:" addresses are known, which they are not until WPF has loaded its packaging)
        get => _fontRoot ??= new Uri(System.IO.Packaging.PackUriHelper.UriSchemePack + "://application:,,,/Fonts/");
        set => _fontRoot = value;
    }
    private static Uri? _fontRoot;

    // the name shown in the font list, the font's own family name, and a weight it is always drawn at (the "Black" versions)
    private static readonly (string Name, string Family, FontWeight? Weight)[] Bundled =
    {
        ("Montserrat", "Montserrat", FontWeights.ExtraBold), ("Montserrat Black", "Montserrat", FontWeights.Black),
        ("Poppins", "Poppins", FontWeights.ExtraBold), ("Poppins Black", "Poppins", FontWeights.Black),
        ("Anton", "Anton", null), ("Bebas Neue", "Bebas Neue", null), ("Bangers", "Bangers", null), ("Luckiest Guy", "Luckiest Guy", null),
    };

    /// <summary>The fonts offered in the font list: the bundled caption fonts first, then ones every Windows PC has.</summary>
    public static readonly string[] FontChoices = Bundled.Select(b => b.Name)
        .Concat(new[] { "Segoe UI", "Segoe UI Black", "Arial", "Arial Black", "Impact", "Bahnschrift", "Comic Sans MS", "Consolas", "Georgia", "Times New Roman", "Trebuchet MS", "Verdana" }).ToArray();

    private static readonly Dictionary<string, FontFamily> Loaded = new();

    /// <summary>The font to draw with for a font name, and the weight it must have (null: as Bold says).</summary>
    public static (FontFamily Family, FontWeight? Weight) FontOf(string? name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Segoe UI" : name;
        foreach (var b in Bundled)
            if (b.Name == name)
            {
                if (!Loaded.TryGetValue(b.Family, out var fam)) Loaded[b.Family] = fam = new FontFamily(FontRoot, "./#" + b.Family);
                return (fam, b.Weight);
            }
        if (!Loaded.TryGetValue(name, out var sys)) Loaded[name] = sys = new FontFamily(name);
        return (sys, null);
    }

    /// <summary>A caption look: everything about how the words are drawn, except their colour (which tells the voices apart) and their place.</summary>
    public sealed record Look(string Name, string Font, double Size, double Outline, string OutlineColor, double Shadow, string? Box, string? Highlight, bool Caps, string? AnimIn, double AnimInDur);

    public static readonly Look[] Looks =
    {
        new("Bold, yellow word", "Montserrat Black", 1.0, 0.12, "#000000", 1.2, null, "#FFD84D", true, TextAnimations.Pop, 0.15),
        new("Clean, green word", "Poppins Black", 1.0, 0.09, "#000000", 1.4, null, "#4DFF7A", false, TextAnimations.Pop, 0.15),
        new("Tall and loud", "Anton", 1.25, 0.10, "#000000", 1.2, null, "#FF4D4D", true, TextAnimations.Pop, 0.12),
        new("Comic", "Luckiest Guy", 1.0, 0.14, "#000000", 1.0, null, "#6FE3FF", true, TextAnimations.Pop, 0.15),
        new("Boxed", "Poppins", 0.9, 0, "#000000", 0, "#B4000000", "#FFD84D", false, TextAnimations.Fade, 0.1),
        new("Simple", "Segoe UI", 0.9, 0.06, "#000000", 1.0, null, null, false, null, 0.5),
    };

    /// <summary>Gives text a look. Its colour and place stay (and its size, unless a size for the look's font to scale from is given); the words are put in capitals if the look has them.</summary>
    public static ItemProps Apply(ItemProps p, Look look, double? baseSize = null)
    {
        string? text = look.Caps ? p.Text?.ToUpperInvariant() : p.Text;
        // the highlight must stand out from the words' own colour
        string? highlight = look.Highlight is not null && string.Equals(look.Highlight, p.Color, StringComparison.OrdinalIgnoreCase) ? "#FFFFFF" : look.Highlight;
        return p with
        {
            Text = text, Font = look.Font, Bold = true, Italic = false, TextSize = baseSize is { } b ? Math.Round(b * look.Size, 4) : p.TextSize, Outline = look.Outline, OutlineColor = look.OutlineColor,
            Shadow = look.Shadow, Box = look.Box, Highlight = highlight, AnimIn = look.AnimIn, AnimInDur = look.AnimInDur,
        };
    }
}
