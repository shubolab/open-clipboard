using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

internal static partial class PasteNow
{
    internal sealed class Incoming
    {
        public Entry[] Entries { get; internal set; } = [];
        public ClipGroup[] Groups { get; internal set; } = [];
        public int Repeated { get; internal set; }
        public int Skipped { get; internal set; }
        internal int PrivateSkipped { get; set; }
        internal int Unsupported => Skipped - PrivateSkipped;
        internal string EmptyMessage => PrivateSkipped == 0 ? Words.NothingToImport :
            Words.NothingToImport + "\n" + string.Format(Words.MarkedClips, PrivateSkipped);
        public int TextFallbacks { get; internal set; }
        public int SkippedGroups { get; internal set; }
        internal int LocalViews { get; set; }
        public int Exclusions { get; internal set; }
        internal Exclusion[] PortableRules { get; set; } = [];
        internal bool HasLibrary => Entries.Length != 0 || Groups.Any(g => !g.SystemGroup);
    }

    private sealed class Members(Collection collection)
    {
        public readonly string Key = collection.name == Pins ? "Pinned" : "pn-" + Hash(collection.name);
        private readonly List<(long Id, long Order, DateTime Date)> entries = [];

        public void Add(Clip clip, long? order) => entries.Add((clip.Id, order ?? 0, clip.CopiedUtc));
        public ClipGroup Group()
        {
            var order = collection.sortType == 1 ? entries.OrderBy(e => e.Order).ThenByDescending(e => e.Date)
                .Select(e => e.Id).Distinct().ToArray() : [];
            return new ClipGroup(Key == "Pinned" ? "置顶" : Label(collection.name, 40), key: Key, order: order);
        }
    }

    internal static Incoming Read(Stream file, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!file.CanSeek || file.Length > MaxBytes) throw new InvalidDataException(Words.MaxPortable);
        if (file.Length < 2) throw Bad();
        try
        {
            using var source = new BinaryReader(file, Encoding.UTF8, true);
            byte[] bytes = source.ReadBytes((int)file.Length);
            if (bytes.Length != file.Length) throw Bad();
            var data = Decode(bytes, token);
            if (data.items.Length > MaxItems || data.applications.Length > MaxItems || data.lists.Length > MaxLists)
                throw new InvalidDataException(Words.MaxImport);
            token.ThrowIfCancellationRequested();
            return Collect(data, token);
        }
        catch (Exception error) when (error is SerializationException or XmlException or ArgumentException or
            FormatException or OverflowException or InvalidCastException)
        {
            throw Bad();
        }
    }

    private static Incoming Collect(Document data, CancellationToken token)
    {
        var result = new Incoming
        {
            Exclusions = data.InvalidRules + data.excludeRules.Length + (data.contentExcludeRules?.Length ?? 0),
            PortableRules = ReadRules(data, token)
        };
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var app in data.applications)
        {
            if (app == null || app.name == null || app.bundleID == null || app.bundleID.Length > 1024) throw Bad();
            if (!names.ContainsKey(app.bundleID)) names.Add(app.bundleID, Label(app.name, 256));
        }
        var groups = new Dictionary<string, Members>(StringComparer.Ordinal);
        var ordered = new List<Func<ClipGroup>>();
        var filterNames = new HashSet<string>();
        foreach (var list in data.lists)
        {
            if (list == null || list.name == null || list.name.Length > 1024) throw Bad();
            if (list.listType == 1)
            {
                var filter = ReadFilter(list, names);
                if (filter != null && filterNames.Add(list.name)) ordered.Add(() => filter);
                else result.SkippedGroups++;
                continue;
            }
            if (list.listType != 0 || Label(list.name, 40).Length == 0 || groups.ContainsKey(list.name))
            {
                result.SkippedGroups++;
                continue;
            }
            var members = new Members(list);
            groups.Add(list.name, members);
            ordered.Add(members.Group);
        }

        var budget = new ImageBudget();
        long images = 0, text = 0, thumbnails = 0;
        var records = new Dictionary<string, Entry>(StringComparer.Ordinal);
        for (int index = 0; index < data.items.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var input = data.items[index];
            if (input == null || input.appBundleID?.Length > 1024 || input.listName?.Length > 1024) throw Bad();
            DateTime date = Date(input.timestamp);
            string source = input.appBundleID is string bundle && names.TryGetValue(bundle, out var name) && name != ""
                ? name : Label(input.appBundleID, 256);
            var formats = Representations(input);
            if (PrivacyMarkers.BlocksImport(input.baseUniformType) || PrivacyMarkers.BlocksImport(input.secondaryUniformType) ||
                formats.Keys.Any(PrivacyMarkers.BlocksImport))
            {
                result.Skipped++;
                result.PrivateSkipped++;
                continue;
            }
            var entry = ConvertFormats(formats, input.baseUniformType, input.text, source.Length == 0 ? "PasteNow" : source,
                budget, token, out bool fallback);
            if (entry == null) { result.Skipped++; continue; }
            var fields = PasteNowFields.Import(entry.Item, input.baseUniformType, input.secondaryUniformType, input.text);
            var clip = entry.Item.With(portable: fields);
            if (records.TryGetValue(clip.Digest, out var previous))
            {
                result.Repeated++;
                if (date > previous.Item.CopiedUtc)
                {
                    int difference = clip.HistoryBytes - previous.Item.HistoryBytes;
                    if (clip.Binary) images += difference;
                    else text += difference;
                }
            }
            else
            {
                if (fallback) result.TextFallbacks++;
                if (clip.Binary) images += clip.HistoryBytes;
                else text += clip.HistoryBytes;
                thumbnails += clip.Thumbnail?.Length ?? 0;
            }
            if (text > History.TextBudget || images > History.ImageBudget || thumbnails > 96L * 1024 * 1024)
                throw new InvalidDataException(Words.MigrationCapacity);
            var old = previous?.Item;
            string title = old != null && old.Title != "" ? old.Title : Label(input.title, 120);
            Members? members = null;
            if (input.listName != null) groups.TryGetValue(input.listName, out members);
            bool pinned = old?.Pinned == true || members?.Key == "Pinned";
            var keys = old?.Groups ?? [HoldingKey];
            if (members != null && members.Key != "Pinned" && !keys.Contains(members.Key)) keys = [.. keys, members.Key];
            // Swift emits a second item for each extra membership. A single
            // visible copy makes the merged entry visible in All.
            bool hidden = input.removedFromAll == true && old?.Hidden != false;
            bool newer = old == null || old.CopiedUtc < date;
            clip = (newer ? clip : old!).With(old?.Id ?? data.items.Length - index,
                newer ? date : old!.CopiedUtc, pinned, false, title, keys, hidden);
            members?.Add(clip, input.sortOrder);
            records[clip.Digest] = new Entry(clip, entry.Attachment);
        }
        result.Entries = records.Values.ToArray();
        var definitions = ordered.Select(make => make()).ToList();
        if (result.Entries.Length > 0) definitions.Insert(0, new ClipGroup("从 PasteNow 导入的条目", key: HoldingKey));
        result.Groups = definitions.ToArray();
        if (!result.HasLibrary && result.Exclusions == 0)
            throw new InvalidDataException(result.EmptyMessage);
        token.ThrowIfCancellationRequested();
        return result;
    }
}
