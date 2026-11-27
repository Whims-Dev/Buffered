using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Buffered.UI;

/// <summary>The keyboard shortcuts of the editor.</summary>
public partial class AdvancedEditor
{
    // ---- keys

    private void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (e.OriginalSource is Slider && e.Key is Key.Left or Key.Right or Key.Up or Key.Down) return;
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.S when !ctrl: SplitAtPlayhead(); break;
            case Key.C when !ctrl: RazorButton.IsChecked = RazorButton.IsChecked != true; Razor_Click(sender, e); break;
            case Key.S when ctrl: SaveProject(shift); break;
            case Key.M when !ctrl: _h.Apply(_h.Current.ToggleMarker(_t)); AfterEdit(); break;
            case Key.L when ctrl: Link_Click(this, new RoutedEventArgs()); break;
            case Key.L when !ctrl: _loop = !_loop; StatusText.Text = _loop ? "Looping: playback starts over at the end (L turns it off)" : "Looping off"; break;
            case Key.C when ctrl: CopySelection(); break;
            case Key.X when ctrl: CutSelection(); break;
            case Key.V when ctrl: PasteAtPlayhead(); break;
            case Key.D when ctrl: Duplicate(); break;
            case Key.E when ctrl: _ = ExportAsync(); break;
            case Key.Delete: DeleteSelected(shift); break;
            case Key.P when !ctrl: AddPunchIn(); break;
            case Key.X when !ctrl: AddEffectItem(Effects.Shake, _t, 0.5); break;
            case Key.A when ctrl: Tl.SetSelection(_h.Current.Items.Select(i => i.Id)); _selected = Tl.Selected; ShowProps(); break;
            case Key.Z when ctrl: _h.Undo(); AfterEdit(); break;
            case Key.Y when ctrl: _h.Redo(); AfterEdit(); break;
            case Key.Z when ctrl && shift: _h.Redo(); AfterEdit(); break;
            case Key.Q: TrimToPlayhead(true); break;
            case Key.W: TrimToPlayhead(false); break;
            case Key.Up: JumpToCut(false); break;
            case Key.Down: JumpToCut(true); break;
            case Key.OemPlus or Key.Add: Tl.PixelsPerSecond *= 1.25; break;
            case Key.OemMinus or Key.Subtract: Tl.PixelsPerSecond /= 1.25; break;
            case Key.F: Tl.ZoomToFit(_h.Current.Duration); break;
            case Key.Home: SetTime(0, true); Tl.ScrollTime = 0; break;
            case Key.End: SetTime(_h.Current.Duration, true); break;
            case Key.Left: SetTime(_t - (shift ? 1 : 1 / 30.0), true); break;
            case Key.Right: SetTime(_t + (shift ? 1 : 1 / 30.0), true); break;
            case Key.Escape: Back_Click(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_leaving) return;
        _leaving = true;
        try
        {
            if (!await ConfirmLeaveAsync()) return;
            DeleteAutoSave();
            Release(); CloseRequested?.Invoke();
        }
        finally { _leaving = false; }
    }
}
