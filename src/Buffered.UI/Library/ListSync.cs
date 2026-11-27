using System.Collections.ObjectModel;

namespace Buffered.UI;

/// <summary>
/// Brings a shown list up to date by changing only what differs (moving, adding and removing items) instead of replacing it.
/// The screen then only builds cards for clips that are new and throws away cards only for clips that are gone, so saving or
/// deleting one clip does not rebuild every card in the library.
/// </summary>
public static class ListSync
{
    /// <summary>Makes <paramref name="target"/> hold exactly <paramref name="wanted"/>, in that order. Items are compared by reference.</summary>
    /// <returns>How many changes were made (0 when it already matched).</returns>
    public static int SyncTo<T>(ObservableCollection<T> target, IReadOnlyList<T> wanted) where T : class
    {
        int changes = 0;
        // what is gone goes first, so a deleted clip is one removal and not a shuffle of the others
        var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance as IEqualityComparer<T>);
        for (int i = target.Count - 1; i >= 0; i--) if (!keep.Contains(target[i])) { target.RemoveAt(i); changes++; }
        for (int i = 0; i < wanted.Count; i++)
        {
            var w = wanted[i];
            if (i < target.Count && ReferenceEquals(target[i], w)) continue;
            int j = -1;
            for (int k = i + 1; k < target.Count; k++) if (ReferenceEquals(target[k], w)) { j = k; break; }
            if (j >= 0) target.Move(j, i);
            else target.Insert(i, w);
            changes++;
        }
        while (target.Count > wanted.Count) { target.RemoveAt(target.Count - 1); changes++; }
        return changes;
    }
}
