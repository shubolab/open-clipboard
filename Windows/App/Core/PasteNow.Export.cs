using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class PasteNow
{
    internal sealed class Outgoing(byte[] data, byte[]? withRules, int clips, int records, int groups, int skippedGroups,
        int paths, int hidden, int plainFallbacks, int alternateBodies, int imageGroups, int groupPictures)
    {
        public int Count { get; } = clips;
        public int Rows { get; } = records;
        public int Groups { get; } = groups;
        public int SkippedGroups { get; } = skippedGroups;
        public int Paths { get; } = paths;
        public int Hidden { get; } = hidden;
        public int PlainFallbacks { get; } = plainFallbacks;
        public int AlternateBodies { get; } = alternateBodies;
        public int ImageGroups { get; } = imageGroups;
        public int GroupPictures { get; } = groupPictures;
        public int Bytes => data.Length;
        internal int? BytesWithRules => withRules?.Length;

        // Write exactly the snapshot the user reviewed, never a later query.
        public void Write(Stream destination, CancellationToken token = default, bool includeRules = false)
        {
            byte[] payload = includeRules ? withRules ?? throw TooLarge() : data;
            if (payload.Length == 0) throw new InvalidOperationException(Words.IncludeRules);
            for (int i = 0; i < payload.Length; i += 65536)
            {
                token.ThrowIfCancellationRequested();
                destination.Write(payload, i, Math.Min(payload.Length - i, 65536));
            }
            token.ThrowIfCancellationRequested();
        }
    }

    private static InvalidDataException TooLarge() =>
        new(Words.PortableLimits);

    private sealed class Buffer(CancellationToken token) : MemoryStream
    {
        public override void Write(byte[] bytes, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (Position + count > MaxBytes) throw TooLarge();
            base.Write(bytes, offset, count);
        }

        public override void WriteByte(byte value)
        {
            if (Position >= MaxBytes) throw TooLarge();
            base.WriteByte(value);
        }
    }

    internal static string Bundle(string source) => "dev.openclipboard.windows." + Hash(source);

    private static Representation[] Represent(Clip clip, Func<Clip, Entry> load, out bool plainFallback) =>
        RepresentBytes(clip, load, out plainFallback).Select(item =>
            new Representation { type = item.Type, data = Convert.ToBase64String(item.Data) }).ToArray();

    internal static (string Type, byte[] Data)[] RepresentBytes(Clip clip, Func<Clip, Entry> load, out bool plainFallback)
    {
        plainFallback = false;
        var result = new List<(string Type, byte[] Data)>();
        void Add(string type, byte[] bytes) => result.Add((type, bytes));
        if (clip.Attached)
        {
            var entry = load(clip);
            if (entry.Item.Digest != clip.Digest || entry.Attachment == null)
                throw new InvalidOperationException(Words.ChangedPortable);
            if (clip.Kind == Kind.Pdf)
            {
                if (!clip.MatchesPdf(entry.Attachment)) throw PdfData.Invalid();
                Add(PdfData.Apple, entry.Attachment);
                return result.ToArray();
            }
            if (clip.Kind == Kind.Image)
            {
                if (clip.IsImageGroup) throw ImageGroup.Invalid();
                if (entry.Vector is { } vector) Add(SvgDocument.Apple, vector.Original);
                Add("public.png", entry.Image!);
                return result.ToArray();
            }
            var (html, rtf) = TextFormats.Unpack(entry.Attachment);
            if (TextFormats.Fragment(html) is byte[] fragment) Add("public.html", fragment);
            if (rtf != null) Add("public.rtf", rtf.TakeWhile(c => c != 0).ToArray());
            plainFallback = result.Count == 0;
        }
        if (clip.Kind == Kind.Link && clip.Bookmarks.Length == 1 && clip.Bookmarks[0].Title.Length > 0 &&
            Utf8.GetByteCount(clip.Bookmarks[0].Title) <= 8192)
        {
            Add("public.url", Utf8.GetBytes(clip.Bookmarks[0].Address));
            Add(BrowserLinks.Title, Utf8.GetBytes(clip.Bookmarks[0].Title));
        }
        else if (clip.Kind == Kind.Link && clip.Bookmarks.Length > 1 && BrowserLinks.Encode(clip.Bookmarks) is byte[] group)
            Add(PropertyList.Links, group);
        else if (clip.Kind == Kind.Link && TextOutput.Links(clip.Text).Length == 1 && clip.Text.Trim() == clip.Text)
            Add("public.url", Utf8.GetBytes(clip.Text));
        Add(PlainType, Utf8.GetBytes(clip.Text));
        return result.ToArray();
    }

    private sealed class Destination(Collection definition, Dictionary<long, long> order)
    {
        public string Name { get; } = definition.name;
        public long? Position(long id) => order.TryGetValue(id, out long rank) ? rank : null;
    }

    internal static Outgoing Export(ClipGroup[] groups, Clip[] items, string? scope, Func<Clip, Entry> load,
        CancellationToken token = default, RuleReview? rules = null)
    {
        token.ThrowIfCancellationRequested();
        var selected = scope == null ? null : groups.SingleOrDefault(g => g.Key == scope && g.CanAdd)
            ?? throw new InvalidOperationException(Words.ChooseGroup);
        var clips = selected == null ? items : items.Where(c => selected.Matches(c, DateTime.Today)).ToArray();
        if (scope != null) rules = null;
        if (clips.Length == 0 && rules is not { Included.Length: > 0 })
            throw new InvalidOperationException(Words.EmptyExport);
        if (clips.Length > MaxItems || clips.Sum(c => Math.Max(1, c.ImageCount)) > MaxItems) throw TooLarge();

        var apps = new Dictionary<string, Application>();
        var sources = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in clips.Select(c => c.Source).Where(s => s.Length > 0).Distinct())
        {
            var (zh, en) = SmartRule.SourceNames(source);
            foreach (var alias in new[] { source, source + ".exe", zh, en }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!sources.TryGetValue(alias, out var values)) sources.Add(alias, values = []);
                values.Add(source);
            }
        }
        var lists = new List<Collection>();
        var used = new HashSet<string>(StringComparer.Ordinal) { Pins };
        var targets = new Dictionary<string, Destination>();
        int skipped = 0;
        foreach (var group in clips.Length == 0 ? Array.Empty<ClipGroup>() : groups)
        {
            token.ThrowIfCancellationRequested();
            if (selected != null && group != selected || selected == null && group.Key == HoldingKey) continue;
            if (group.Key == "All" || group.Key == "Pinned" && !clips.Any(c => c.Pinned)) continue;
            if (lists.Count == MaxLists) throw TooLarge();
            string name = group.Key == "Pinned" ? Pins : group.Name;
            if (group.Key != "Pinned")
                for (int suffix = 2; !used.Add(name); suffix++) name = group.Name + " (" + suffix + ")";
            if (group.Smart)
            {
                var filter = WriteFilter(group, name, apps, sources);
                if (filter == null) { skipped++; continue; }
                lists.Add(new Collection { name = name, listType = 1, sortType = 0,
                    sortWeight = (short)lists.Count, filterRuleData = filter });
                continue;
            }
            bool manual = group.Order.Length > 0;
            var list = new Collection { name = name, sortType = (short)(manual ? 1 : 0), sortWeight = (short)lists.Count };
            lists.Add(list);
            var order = new Dictionary<long, long>();
            if (manual)
            {
                long next = 1;
                foreach (var item in group.Arrange(clips.Where(c => group.Matches(c, DateTime.Today))))
                {
                    order.Add(item.Id, next);
                    next += Math.Max(1, item.ImageCount);
                }
            }
            targets.Add(group.Key, new Destination(list, order));
        }

        var rows = new List<Item>();
        int fallbacks = 0;
        long minimum = 0;
        foreach (var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            var placements = new List<Destination?>();
            if (clip.Pinned && targets.TryGetValue("Pinned", out var pins)) placements.Add(pins);
            foreach (string key in clip.Groups)
                if (targets.TryGetValue(key, out var destination)) placements.Add(destination);
            if (placements.Count == 0) placements.Add(null);
            if (rows.Count + placements.Count * Math.Max(1, clip.ImageCount) > MaxItems) throw TooLarge();
            string? app = null;
            if (clip.Source.Length > 0)
            {
                app = Bundle(clip.Source);
                apps[app] = new Application { bundleID = app, name = clip.Source };
            }
            // PasteNow has one pasteboard item per record. Match the Mac
            // exporter, splitting a batch before projecting memberships.
            if (clip.IsImageGroup)
            {
                var entry = load(clip);
                if (entry.Item.Digest != clip.Digest) throw new InvalidOperationException(Words.ChangedPortable);
                for (int page = 0; page < clip.ImageCount; ++page)
                {
                    token.ThrowIfCancellationRequested();
                    Append([new Representation { type = "public.png", data = Convert.ToBase64String(entry.PictureBytes(page)) }],
                        "public.image", "public.png", null, page);
                }
            }
            else
            {
                var formats = Represent(clip, load, out bool fallback);
                if (fallback) fallbacks++;
                var (primary, secondary) = PasteNowFields.Types(clip);
                Append(formats, primary, secondary, PasteNowFields.Body(clip), 0);
            }

            void Append(Representation[] formats, string primary, string? secondary, string? text, int page)
            {
                string? url = formats.FirstOrDefault(f => f.type == "public.url")?.data;
                string? rtf = formats.FirstOrDefault(f => f.type == "public.rtf")?.data;
                minimum += ((long)formats.Sum(f => f.data.Length) + (text?.Length ?? 0) +
                    (url?.Length ?? 0) + (rtf?.Length ?? 0)) * placements.Count;
                if (minimum > MaxBytes) throw TooLarge();
                string checksum = "open-clipboard-win-" + Hash(clip.Digest) + (clip.IsImageGroup ? "-" + page : "");
                for (int i = 0; i < placements.Count; i++)
                {
                    var destination = placements[i];
                    rows.Add(new Item
                    {
                        checksum = checksum + "-" + i,
                        timestamp = (clip.CopiedUtc - Epoch).TotalSeconds, appBundleID = app,
                        title = clip.Title.Length == 0 ? null : clip.Title, text = text, baseUniformType = primary,
                        secondaryUniformType = secondary,
                        pasteItemDataStructArray = formats, urlData = url, rtfData = rtf,
                        listName = destination?.Name, sortOrder = destination?.Position(clip.Id) + page,
                        removedFromAll = clip.Hidden || i > 0,
                        colorHex = clip.MarkedColor ? ColorValue.FromText(clip.Text).PackedRgb : 0
                    });
                }
            }
        }
        if (apps.Count > MaxItems) throw TooLarge();
        byte[] Serialize(Document document)
        {
            using var output = new Buffer(token);
            var serializer = new DataContractJsonSerializer(typeof(Document),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 600000 });
            serializer.WriteObject(output, document);
            token.ThrowIfCancellationRequested();
            return output.ToArray();
        }
        var file = new Document
        {
            items = rows.ToArray(), lists = lists.ToArray(), applications = apps.Values.OrderBy(a => a.bundleID).ToArray(),
            excludeRules = [], contentExcludeRules = []
        };
        // Both choices refer to exactly the same rows and attachment bytes.
        // A rule set can exceed the remaining budget without preventing the
        // ordinary export. Never include it without a separate opt-in.
        byte[] history = clips.Length == 0 ? [] : Serialize(file);
        byte[]? alternative = null;
        if (rules is { Included.Length: > 0 })
        {
            IncludeRules(file, rules);
            try { alternative = Serialize(file); }
            catch (InvalidDataException) when (history.Length != 0) { }
        }
        return new Outgoing(history, alternative, clips.Length, rows.Count, lists.Count, skipped,
            clips.Count(c => c.Kind == Kind.Files), clips.Count(c => c.Hidden), fallbacks,
            clips.Count(c => !c.IsImageGroup && c.Portable?.Alternate is { Length: > 0 }),
            clips.Count(c => c.IsImageGroup), clips.Where(c => c.IsImageGroup).Sum(c => c.ImageCount));
    }
}
