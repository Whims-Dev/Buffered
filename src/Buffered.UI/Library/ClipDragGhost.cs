using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Buffered.UI;

/// <summary>
/// A card that follows the mouse while clips are dragged out of the library (the system drag shows only a cursor, so it felt like grabbing nothing):
/// the clip's picture and name, a stack for several, and a line saying what letting go will do. It is a popup, so it shows over other apps too.
/// </summary>
internal sealed class ClipDragGhost
{
    public const string Anywhere = "Drop on a folder or an app";

    private readonly Popup _popup;
    private readonly TextBlock _hint;
    private readonly Visual _owner;

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    public ClipDragGhost(Visual owner, IReadOnlyList<ClipItem> clips)
    {
        _owner = owner;
        var gold = new SolidColorBrush(Color.FromRgb(0xE6, 0xD3, 0x70));
        var root = new Grid { Margin = new Thickness(0, 0, 12, 12) };   // room for the cards stacked behind and the shadow
        // the cards behind, for more than one clip
        for (int i = Math.Min(clips.Count, 3) - 1; i >= 1; i--)
            root.Children.Add(new Border
            {
                Width = 168, CornerRadius = new CornerRadius(7), Margin = new Thickness(5 * i, 5 * i, -5 * i, -5 * i),
                Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xE6, 0xD3, 0x70)), BorderThickness = new Thickness(1),
            });
        var first = clips[0];
        var pic = new Border { Height = 94, CornerRadius = new CornerRadius(5), Background = first.Tint, ClipToBounds = true };
        if (first.Thumb is { } thumb) pic.Child = new Border { CornerRadius = new CornerRadius(5), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } };
        var picture = new Grid();
        picture.Children.Add(pic);
        if (clips.Count > 1)
            picture.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Background = gold, Child = new TextBlock { Text = clips.Count.ToString(), FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Brushes.Black },
            });
        _hint = new TextBlock { Text = Anywhere, Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var card = new Border
        {
            Width = 168, Padding = new Thickness(6), CornerRadius = new CornerRadius(7), Opacity = 0.95,
            Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)), BorderBrush = gold, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.55 },
            Child = new StackPanel
            {
                Children =
                {
                    picture,
                    new TextBlock { Text = clips.Count == 1 ? first.Title : $"{clips.Count} clips", Margin = new Thickness(0, 5, 0, 0), Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    _hint,
                },
            },
        };
        root.Children.Add(card);
        _popup = new Popup { AllowsTransparency = true, Placement = PlacementMode.Absolute, IsHitTestVisible = false, StaysOpen = true, Child = root };
        Move();
        _popup.IsOpen = true;
    }

    /// <summary>What letting go here will do, shown on the card.</summary>
    public string Hint { set => _hint.Text = value; }

    /// <summary>Puts the card just below and right of the mouse (never under it, so it is never what the clips are dropped on).</summary>
    public void Move()
    {
        if (!GetCursorPos(out var px)) return;
        var dip = PresentationSource.FromVisual(_owner)?.CompositionTarget is { } ct ? ct.TransformFromDevice.Transform(new Point(px.X, px.Y)) : new Point(px.X, px.Y);
        _popup.HorizontalOffset = dip.X + 16; _popup.VerticalOffset = dip.Y + 16;
    }

    public void Close() => _popup.IsOpen = false;
}
