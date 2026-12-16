using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    internal void WriteArchive(Stream target, CancellationToken token = default) =>
        ArchiveFile.Write(target, Groups, Items, LoadAttachment, token);

    private static bool DefaultPlan(ClipGroup[] groups)
    {
        var defaults = ClipGroup.Defaults();
        return groups.Length == defaults.Length && groups.Zip(defaults, (a, b) =>
            a.Key == b.Key && a.Name == b.Name && a.Order.Length == 0 && a.Any == b.Any &&
            a.Rules.Select(r => (r.Field, r.Value)).SequenceEqual(b.Rules.Select(r => (r.Field, r.Value)))).All(x => x);
    }

    private static ClipGroup[] MergeGroups(ClipGroup[] original, ClipGroup[] incoming,
        Dictionary<long, long> localIds, bool pristine)
    {
        var local = original.ToDictionary(g => g.Key);
        var next = pristine ? new List<ClipGroup>() : original.ToList();
        var reserved = new HashSet<string>(next.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var source in incoming)
        {
            var ranks = source.Order.Select(id => localIds[id]).ToArray();
            if (!pristine && local.TryGetValue(source.Key, out var existing))
            {
                if (existing.Regular != source.Regular)
                    throw new InvalidDataException("同一分组的类型存在冲突，已取消导入。");
                if (ranks.Length > 0 && existing.CanAdd)
                {
                    // Existing local positions win. Keep the relative order
                    // from the archive for any members without a position.
                    var order = existing.Order.Concat(ranks).Distinct().ToArray();
                    next[next.IndexOf(existing)] = new ClipGroup(existing.Name, key: existing.Key, order: order);
                }
                continue;
            }
            string name = source.Name;
            for (int suffix = 2; !reserved.Add(name); suffix++)
            {
                string tail = " (" + suffix + ")";
                int size = Math.Min(40 - tail.Length, source.Name.Length);
                if (size > 0 && char.IsHighSurrogate(source.Name[size - 1])) size--;
                name = source.Name.Substring(0, size) + tail;
            }
            next.Add(new ClipGroup(name, source.Rules, source.Any, source.Key, ranks));
        }
        var result = next.ToArray();
        ValidateGroups(result);
        return result;
    }

    internal ImportCounts ImportArchive(ArchiveFile archive, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        bool pristine = items.Count == 0 && DefaultPlan(Groups);
        var indices = items.Select((item, index) => (item.Digest, index)).ToDictionary(x => x.Digest, x => x.index);
        var localIds = new Dictionary<long, long>();
        int added = 0;
        var next = Groups;
        Change(list =>
        {
            // Insert in source ID order to preserve the chronological tie-break.
            foreach (var entry in archive.Entries.OrderBy(c => c.Item.Id))
            {
                token.ThrowIfCancellationRequested();
                var source = entry.Item;
                if (indices.TryGetValue(source.Digest, out int index))
                {
                    var destination = list[index];
                    var newest = source.CopiedUtc > destination.CopiedUtc ? source : destination;
                    var merged = newest.With(id: destination.Id,
                        pinned: source.Pinned || destination.Pinned, sample: source.Sample && destination.Sample,
                        title: destination.Title.Length == 0 ? source.Title : destination.Title,
                        groups: destination.Groups.Union(source.Groups).ToArray(), hidden: destination.Hidden && source.Hidden);
                    Replace(list, destination, merged, index);
                    localIds.Add(source.Id, destination.Id);
                }
                else
                {
                    var clip = Insert(list, source, entry.Attachment);
                    localIds.Add(source.Id, clip.Id);
                    added++;
                }
            }
            CheckImportCapacity(list);
            next = MergeGroups(Groups, archive.Groups, localIds, pristine);
            db.Execute("INSERT OR REPLACE INTO library (id, data) VALUES (1, ?)", Encode(next));
            token.ThrowIfCancellationRequested();
        });
        Groups = next;
        return new ImportCounts(added, archive.Entries.Length - added);
    }
}
