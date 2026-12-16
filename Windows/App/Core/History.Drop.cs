using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenClipboard.Core;

// Save the intended neighbors rather than a numeric index. Rows might move,
// be deleted, or be duplicates in this very batch before the write runs.
internal sealed class DropPoint(string? group, long[]? rows = null, int index = 0)
{
    internal string? Group => group;
    internal bool AtRow => rows != null;

    internal long[] Arrange(ClipGroup target, List<Clip> all, long[] incoming)
    {
        var moving = new HashSet<long>(incoming);
        var ordered = target.Arrange(all.Where(c => !moving.Contains(c.Id) && target.Matches(c, DateTime.Now))
            .OrderByDescending(c => c.CopiedUtc).ThenByDescending(c => c.Id)).Select(c => c.Id).ToList();
        int insert = 0;
        if (rows != null)
        {
            var ranks = ordered.Select((id, rank) => (id, rank)).ToDictionary(p => p.id, p => p.rank);
            var next = rows.Skip(index).FirstOrDefault(ranks.ContainsKey);
            var previous = rows.Take(index).Reverse().FirstOrDefault(ranks.ContainsKey);
            if (next != 0) insert = ranks[next];
            else if (previous != 0) insert = ranks[previous] + 1;
        }
        ordered.InsertRange(insert, incoming);
        return ordered.ToArray();
    }
}

internal sealed partial class History
{
    internal (Clip[] Added, CaptureResult Report) AcceptDrop(CaptureInput input, DropPoint point)
    {
        // An explicit drag is a manual import even with monitoring paused.
        // Keep all content, source, size and type protections intact.
        var policy = Settings.Clone();
        policy.Paused = false;
        var checkedInput = input.Filter(policy);
        string? key = point.Group;
        if (key != null && !RequireGroup(key).CanAdd)
            throw new InvalidOperationException(Words.DropLocation);
        if (checkedInput.Entries.Length == 0 && checkedInput.Match == null) return ([], checkedInput);
        return (AddEntries(checkedInput.Entries, key, checkedInput.Match, point), checkedInput);
    }
}
