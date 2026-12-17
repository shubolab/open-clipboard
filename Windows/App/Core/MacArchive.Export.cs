using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OpenClipboard.Platform;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    internal sealed class ExportPlan
    {
        private readonly Clip[] items;
        private readonly ClipGroup? pins;
        private readonly List<(ClipGroup Group, byte[]? Rule)> definitions = [];
        internal int Count => items.Length;
        internal int Groups => definitions.Count;
        internal int Skipped { get; }
        internal int LocalViews { get; }
        internal int Hidden { get; }
        internal int Files { get; }
        internal int MatchTexts { get; }
        internal int ImageSets { get; }
        internal string? GroupName { get; }

        internal ExportPlan(ClipGroup[] groups, Clip[] clips, ClipGroup? selected = null, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (selected != null && (!selected.CanAdd || !groups.Contains(selected)))
                throw new InvalidOperationException(Words.ChooseGroup);
            GroupName = selected?.Label;
            items = selected == null ? clips.ToArray() : clips.Where(c => selected.Matches(c, DateTime.Today)).ToArray();
            if (items.Length == 0) throw new InvalidOperationException(Words.EmptyExport);
            if (items.Length > PasteNow.MaxItems) throw TooMany();
            Hidden = items.Count(c => c.Hidden);
            Files = items.Count(c => c.Kind == Kind.Files || c.Portable?.Primary == "public.file-url");
            MatchTexts = items.Count(c => c.Portable?.Alternate is { Length: > 0 });
            ImageSets = items.Count(c => c.IsImageGroup);
            if (selected == null || selected.Key == "Pinned") pins = groups.SingleOrDefault(g => g.Key == "Pinned");
            var sources = new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string source in items.Select(c => c.Source).Where(s => s.Length > 0).Distinct())
            {
                var (zh, en) = SmartRule.SourceNames(source);
                foreach (string alias in new[] { source, source + ".exe", zh, en }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!sources.TryGetValue(alias, out var names)) sources.Add(alias, names = []);
                    names.Add(source);
                }
            }
            var defaults = ClipGroup.Defaults().ToDictionary(g => g.Key);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                if (group.SystemGroup || selected != null && group != selected ||
                    selected == null && group.Key == HoldingKey) continue;
                // Mac installs its own localized smart views. Its importer
                // compares both name and rule, so copying these would leave
                // duplicate tabs or revive a view the user chose to remove.
                if (group.Smart && defaults.TryGetValue(group.Key, out var original) && group.SameDefinition(original))
                {
                    LocalViews++;
                    continue;
                }
                var rule = group.Smart ? EncodeRule(group, sources) : null;
                if (group.Smart && rule == null) { Skipped++; continue; }
                if (definitions.Count == PasteNow.MaxLists) throw TooMany();
                definitions.Add((group, rule));
            }
            if ((selected == null ? items.Sum(c => (long)c.Groups.Length) : items.Length) > 100000) throw TooMany();
        }

        internal void Save(string destination, bool replace, Func<Clip,Entry> load, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!destination.EndsWith(".ocarchive", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Words.MacExtension);
            void CheckDestination()
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(destination + "-wal") || File.Exists(destination + "-shm") || File.Exists(destination + "-journal"))
                    throw new InvalidDataException(Words.MacInUse);
            }
            CheckDestination();
            Exports.WriteDatabase(destination, replace, path =>
            {
                using var db = new Database(path);
                CreateSchema(db);
                db.Transaction(() =>
                {
                    foreach (var clip in items)
                    {
                        token.ThrowIfCancellationRequested();
                        WriteClip(db, clip, load, token);
                    }
                    if (pins != null) Positions(db, pins, items, null, token);
                    int order = 0;
                    foreach (var (group, rule) in definitions)
                    {
                        token.ThrowIfCancellationRequested();
                        ++order;
                        db.Execute("INSERT INTO lists VALUES (?,?,?,?,?)", order, group.Name, rule!, order,
                            group.Regular && group.Order.Length > 0 ? 1 : 0);
                        if (group.Regular) Positions(db, group, items, order, token);
                    }
                    token.ThrowIfCancellationRequested();
                });
                using var size = db.Prepare("SELECT page_count*page_size FROM pragma_page_count,pragma_page_size");
                if (!size.Read() || size.Integer(0) > 512L * 1024 * 1024) throw new InvalidDataException(Words.MacArchiveLimit);
            }, CheckDestination);
        }
    }

    private static void WriteClip(Database db, Clip clip, Func<Clip,Entry> load, CancellationToken token)
    {
        string kind = clip.ArchiveKind switch
        {
            Kind.Image => "image", Kind.Pdf => "other", Kind.Link => "link",
            Kind.Color => "color", _ => clip.HasFormatting ? "richText" : "text"
        };
        (string Type, byte[] Data)[][] payload;
        if (clip.IsImageGroup)
        {
            var group = load(clip);
            if (group.Item.Digest != clip.Digest) throw new InvalidOperationException(Words.ChangedPortable);
            payload = new (string,byte[])[clip.ImageCount][];
            for (int i = 0; i < payload.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                payload[i] = [("public.png", group.PictureBytes(i))];
            }
        }
        else payload = [PasteNow.RepresentBytes(clip, load, out _)];
        var bytes = PropertyList.EncodeClipboard(payload, token);
        var (excerpt, search) = SearchFields(db, clip.Id, clip.Binary ? "" : clip.Text, token);
        string title = clip.Title;
        if (title.Length == 0 && clip.Bookmarks.Length == 1)
            title = PasteNow.Label(clip.Bookmarks[0].Title, 120);
        if (title.Length == 0)
        {
            int line = excerpt.IndexOfAny(['\r','\n']);
            title = PasteNow.Label(line > 0 ? excerpt.Substring(0, line) : excerpt, 120);
            if (title == "") title = clip.KindName;
        }
        db.Execute("INSERT INTO clips VALUES (?,?,?,?,?,?,?,?,?,?,?)", clip.Id, kind, title,
            clip.Binary ? null! : excerpt, search, "", clip.Source, PasteNow.Bundle(clip.Source),
            (clip.CopiedUtc - Unix).TotalSeconds, clip.Pinned ? 1 : 0, clip.Title.Length > 0 ? 1 : 0);
        db.Execute("INSERT INTO clip_payloads VALUES (?,?)", clip.Id, bytes);
        if (clip.Hidden) db.Execute("INSERT INTO hidden_from_history VALUES (?)", clip.Id);
        var (primary, secondary) = PasteNowFields.Types(clip);
        // Keep matching metadata independent of payload order (e.g. HTML
        // before a named URL). File snapshots are excluded from a transfer.
        if (clip.Kind == Kind.Files && secondary == "public.image") secondary = null;
        db.Execute("INSERT INTO clip_pastenow_types VALUES (?,?,?,1,1)", clip.Id, primary, secondary!);
        if (clip.Portable is { } fields)
        {
            string? body = PasteNowFields.Body(clip);
            // Swift recovers long plain text from the payload. Avoid storing
            // another complete copy of a multi-megabyte clip.
            if (!fields.UseText || !clip.LongText)
                db.Execute("INSERT INTO clip_pastenow_fields VALUES (?,?,?,?,1)", clip.Id,
                    body == null ? 0 : body == excerpt && !clip.Binary ? 1 : 3,
                    fields.Primary == "public.file-url" ? 1 : 0, body != null && (body != excerpt || clip.Binary) ? body : null!);
        }
    }
}
