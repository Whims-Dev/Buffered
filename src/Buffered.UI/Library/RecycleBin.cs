using System.IO;

namespace Buffered.UI;

/// <summary>
/// Whether a deleted file can be got back. Only local fixed drives have a Recycle Bin: on a network drive (a mapped share like E:, or a
/// \\server path) or a USB stick, Windows deletes the file for good, without asking when told not to show dialogs.
/// </summary>
internal static class RecycleBin
{
    public static bool Covers(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\")) return false;
            return new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }
}
