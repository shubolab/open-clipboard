using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    internal void WriteArchive(Stream target, CancellationToken token = default) =>
        ArchiveFile.Write(target, Groups, Items, FullEntry, token);

    private static bool DefaultPlan(ClipGroup[] groups)
    {
        var defaults = ClipGroup.Defaults();
        return groups.Length == defaults.Length && groups.Zip(defaults, (a, b) =>
            a.Key == b.Key && !a.Removed && a.Order.Length == 0 && a.SameDefinition(b)).All(x => x);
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
                    throw new InvalidDataException(Words.GroupTypeConflict);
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

    // Preview the same merge as ImportEntries without changing history.
    // Pinned on either device wins. A duplicate stays visible if it was
    // visible on either device. Its most recent date controls retention.
    internal static (int Merged, int WillHide, int WillRemove) EstimateImport(Clip[] local, Entry[] entries, DateTime cutoff)
    {
        var index = local.ToDictionary(c => c.Digest);
        int merged = 0, hide = 0, remove = 0;
        foreach (var entry in entries)
        {
            var clip = entry.Item;
            if (index.TryGetValue(clip.Digest, out var existing)) merged++;
            if (clip.Pinned || existing?.Pinned == true || clip.Hidden && existing?.Hidden != false ||
                clip.CopiedUtc >= cutoff || existing != null && existing.CopiedUtc >= cutoff) continue;
            if (clip.Groups.Length > 0 || existing?.Groups.Length > 0) hide++;
            else remove++;
        }
        return (merged, hide, remove);
    }

    internal ImportCounts ImportArchive(ArchiveFile archive, CancellationToken token = default) =>
        ImportEntries(archive.Groups, archive.Entries, items.Count == 0 && DefaultPlan(Groups), token);

    internal ImportCounts ImportPasteNow(PasteNow.Incoming incoming, CancellationToken token = default,
        PasteNow.RuleReview? rules = null)
    {
        token.ThrowIfCancellationRequested();
        Preferences? preferences = null;
        if (rules is { Included.Length: > 0 })
        {
            if (rules.Batch != incoming) throw new InvalidOperationException(Words.RuleFileChanged);
            rules.CheckCurrent(Settings);
            preferences = Settings.Clone();
            preferences.Rules = [.. preferences.Rules, .. rules.Included];
            Exclusion.CheckAll(preferences.Rules);
        }
        if (!incoming.HasLibrary)
        {
            if (preferences == null) throw new InvalidOperationException(Words.NoImports);
            db.Transaction(() =>
            {
                StorePreferences(preferences);
                token.ThrowIfCancellationRequested();
            });
            Settings = preferences;
            return new ImportCounts(0, 0);
        }
        // Prefer the stable migration key (survives renames). Only reuse an
        // existing local group when its name and role match unambiguously.
        var assigned = new HashSet<string>(incoming.Groups.Select(g => g.Key));
        var keys = new Dictionary<string, string>();
        // Reimporting a Windows export must keep an existing local calendar
        // filter, including its local interval boundaries and chosen name.
        static (RuleField, string) Signature(SmartRule rule) =>
            (rule.Field == RuleField.PortableDate ? RuleField.Date : rule.Field, rule.Value);
        foreach (var group in incoming.Groups.Where(g => !g.SystemGroup && g.Key is not (PasteNow.HoldingKey or MacArchive.HoldingKey)))
        {
            if (Groups.Any(g => g.Key == group.Key)) continue;
            var same = Groups.FirstOrDefault(g => !g.SystemGroup && g.Name == group.Name && !assigned.Contains(g.Key)
                && (g.Any == group.Any || g.Rules.Length <= 1)
                && g.Rules.Select(Signature).SequenceEqual(group.Rules.Select(Signature)));
            if (same != null && assigned.Add(same.Key)) keys.Add(group.Key, same.Key);
        }
        string Local(string key) => keys.TryGetValue(key, out string match) ? match : key;
        var definitions = incoming.Groups.Select(g => keys.ContainsKey(g.Key)
            ? new ClipGroup(g.Name, g.Rules, g.Any, Local(g.Key), g.Order) : g).ToArray();
        var entries = incoming.Entries.Select(e => keys.Count == 0 ? e :
            new Entry(e.Item.With(groups: e.Item.Groups.Select(Local).ToArray()), e.Attachment)).ToArray();
        return ImportEntries(definitions, entries, false, token, preferences);
    }

    private ImportCounts ImportEntries(ClipGroup[] definitions, Entry[] entries, bool pristine, CancellationToken token,
        Preferences? preferences = null)
    {
        token.ThrowIfCancellationRequested();
        var indices = items.Select((item, index) => (item.Digest, index)).ToDictionary(x => x.Digest, x => x.index);
        var localIds = new Dictionary<long, long>();
        int added = 0;
        var next = Groups;
        Change(list =>
        {
            // A failed merge must roll back the reviewed exclusions too. All
            // rule and group objects stay private until SQLite has committed.
            if (preferences != null) StorePreferences(preferences);
            // Insert in source ID order to preserve the chronological tie-break.
            foreach (var entry in entries.OrderBy(c => c.Item.Id))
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
                    if (entry.Snapshots.Length > 0 && (newest == source || destination.FileImages.Length == 0))
                    {
                        merged = merged.WithImages(source.FileImages);
                        ReplaceImages(merged, entry.Snapshots);
                    }
                    else merged = merged.WithImages(destination.FileImages);
                    Replace(list, destination, merged, index);
                    localIds.Add(source.Id, destination.Id);
                }
                else
                {
                    var clip = Insert(list, source, entry.Attachment, entry.Snapshots);
                    localIds.Add(source.Id, clip.Id);
                    added++;
                }
            }
            CheckImportCapacity(list);
            next = MergeGroups(Groups, definitions, localIds, pristine);
            token.ThrowIfCancellationRequested();
        }, () => next);
        if (preferences != null) Settings = preferences;
        return new ImportCounts(added, entries.Length - added);
    }
}
