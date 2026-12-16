using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenClipboard.Core;

// Keep IDs for the reversible hides. Replacing these entries with old snapshots
// on undo would discard title or membership edits made during the grace period.
internal sealed class Removal(long[] ids, Entry[] deleted, long[] hidden)
{
    public long[] Ids { get; } = ids;
    public Entry[] Deleted { get; } = deleted;
    public long[] Hidden { get; } = hidden;
}

internal sealed partial class History
{
    public void Reveal(long[] ids)
    {
        Resolve(ids);
        Change(list => ChangeVisibility(list, ids, false));
    }

    private int ChangeVisibility(List<Clip> list, IEnumerable<long> ids, bool hidden)
    {
        var selected = new HashSet<long>(ids);
        if (selected.Count == 0) return 0;
        int count = 0;
        for (int index = 0; index < list.Count; index++)
        {
            var item = list[index];
            if (item.Hidden == hidden || !selected.Contains(item.Id)) continue;
            WriteAnnotation(list[index] = item.With(hidden: hidden));
            count++;
        }
        return count;
    }

    private static bool Expired(Clip clip, DateTime cutoff) =>
        !clip.Pinned && !clip.Hidden && clip.CopiedUtc < cutoff;

    private void ClearBefore(List<Clip> list, DateTime cutoff)
    {
        if (cutoff == DateTime.MinValue) return;
        ChangeVisibility(list, list.Where(c => Expired(c, cutoff) && c.Groups.Length > 0).Select(c => c.Id), true);
        list.RemoveAll(c =>
        {
            if (!Expired(c, cutoff)) return false;
            DeleteRow(c.Id);
            return true;
        });
    }

    public bool Prune(DateTime utcNow)
    {
        var cutoff = Settings.Cutoff(utcNow);
        if (cutoff == DateTime.MinValue || !items.Any(c => Expired(c, cutoff))) return false;
        Change(list => ClearBefore(list, cutoff));
        return true;
    }
}
