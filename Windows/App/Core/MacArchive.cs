using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenClipboard.Core;

// Unencrypted SQLite backups written by ClipboardCore.HistoryStore. Keep
// staging, confirmation and the encrypted Windows merge separate.
internal static partial class MacArchive
{
    internal const string HoldingKey = "Mac.Imported";
    private static InvalidDataException Bad() => new(Words.BadMacArchive);
    private static InvalidDataException TooMany() => new(Words.MacImportLimit);
    private static readonly DateTime Unix = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    internal static PasteNow.Incoming Read(string path, CancellationToken token = default, Clip[]? local = null)
    {
        try
        {
            using var db = Database.OpenMac(path, token);
            var tables = new HashSet<string>(StringComparer.Ordinal);
            using (var schema = db.Prepare("SELECT name,rootpage FROM sqlite_master WHERE type IN ('table','view') LIMIT 129"))
            {
                while (schema.Read())
                {
                    if (schema.Integer(1) <= 0 || !tables.Add(schema.String(0, 256)) || tables.Count > 128) throw Bad();
                }
            }
            if (!tables.IsSupersetOf(["clips", "clip_payloads", "lists", "memberships"]) ||
                tables.Contains("pinned_collection_state") != tables.Contains("pinned_order")) throw Bad();
            using var version = db.Prepare("PRAGMA user_version");
            if (!version.Read()) throw Bad();
            return new Reader(db, tables, token).Collect(version.Integer(0), local);
        }
        catch (Exception error) when (error is DatabaseFailure or ArgumentException or FormatException or OverflowException)
        {
            token.ThrowIfCancellationRequested();
            throw Bad();
        }
    }

    private sealed class Reader(Database db, HashSet<string> tables, CancellationToken token)
    {
        private readonly PasteNow.Incoming result = new();
        private readonly Dictionary<string, string> names = new(StringComparer.Ordinal);
        private readonly Dictionary<long, long> ids = [];
        private readonly Dictionary<string, Entry> records = [];
        private readonly Dictionary<long, List<string>> links = [];
        private readonly HashSet<long> pinned = [];
        private readonly List<ClipGroup> groups = [];
        private readonly HashSet<string> keys = [];

        public PasteNow.Incoming Collect(long version, Clip[]? local)
        {
            ReadClips(local);
            if (records.Count > 0) groups.Add(new ClipGroup("从 Mac 导入的条目", key: HoldingKey));
            ReadPins();
            ReadLists(version);
            result.Entries = records.Values.Select(entry =>
            {
                var clip = entry.Item;
                return links.TryGetValue(clip.Id, out var extra)
                    ? new Entry(clip.With(groups: [HoldingKey, .. extra.Distinct()]), entry.Attachment) : entry;
            }).ToArray();
            result.Groups = groups.ToArray();
            token.ThrowIfCancellationRequested();
            if (!result.HasLibrary) throw new InvalidDataException(result.EmptyMessage);
            return result;
        }

        private void ReadClips(Clip[]? local)
        {
            var budget = new PasteNow.ImageBudget();
            var legacy = (local ?? []).Where(c => c.HasFormatting &&
                (c.Text.Contains("[图片 ") || c.Text.Contains("[Image "))).ToLookup(c => c.Text, c => c.Digest, StringComparer.Ordinal);
            long images = 0, text = 0, previews = 0;
            bool hidden = tables.Contains("hidden_from_history");
            bool types = tables.Contains("clip_pastenow_types");
            bool fields = tables.Contains("clip_pastenow_fields");
            // Only fixed SQL fragments are used. No archive value is a query
            // or an identifier. Stream one payload at a time without a sort.
            using var row = db.Prepare($"""
                SELECT c.id,c.kind,c.title,c.source_app,c.source_bundle,c.created_at,c.pinned,c.custom_title,
                    {(hidden ? "h.clip_id IS NOT NULL" : "0")},
                    {(types ? "t.primary_type,t.secondary_type" : "NULL,NULL")},
                    {(fields ? "f.body_mode,CASE f.body_mode WHEN 1 THEN c.excerpt WHEN 3 THEN f.body END" : "NULL,NULL")},
                    CASE WHEN length(p.data) BETWEEN 1 AND {PropertyList.ArchiveLimit} THEN p.data END
                FROM clips c NOT INDEXED LEFT JOIN clip_payloads p ON p.clip_id=c.id
                {(hidden ? "LEFT JOIN hidden_from_history h ON h.clip_id=c.id" : "")}
                {(types ? "LEFT JOIN clip_pastenow_types t ON t.clip_id=c.id" : "")}
                {(fields ? "LEFT JOIN clip_pastenow_fields f ON f.clip_id=c.id AND f.imported=1" : "")}
                LIMIT {PasteNow.MaxItems + 1}
                """);
            while (row.Read())
            {
                token.ThrowIfCancellationRequested();
                if (ids.Count == PasteNow.MaxItems) throw TooMany();
                long id = row.Integer(0);
                if (id <= 0 || ids.ContainsKey(id)) throw Bad();
                ids.Add(id, 0);
                string kind = row.String(1, 64);
                string title = PasteNow.Label(row.String(2, 16384), 120);
                string source = PasteNow.Label(row.String(3, 4096, true), 256);
                string bundle = row.String(4, 4096, true);
                if (source.Length == 0) source = PasteNow.Label(bundle, 256);
                if (source.Length == 0) source = "Mac";
                var copied = Unix.AddTicks(checked((long)Math.Round(row.Real(5) * TimeSpan.TicksPerSecond)));
                bool pin = row.Flag(6), custom = row.Flag(7), invisible = row.Flag(8);
                if (pin) pinned.Add(id);
                Entry? entry;
                bool fallback = false;
                try
                {
                    // Check the type index and all objects before converting any part.
                    bool blocked = PrivacyMarkers.BlocksImport(row.String(9, 512, true)) ||
                        PrivacyMarkers.BlocksImport(row.String(10, 512, true));
                    var objects = blocked || row.Missing(13) ? null :
                        PropertyList.ClipboardItems(row.Blob(13, PropertyList.ArchiveLimit), token);
                    if (blocked || objects != null && objects.Any(item => item.Keys.Any(PrivacyMarkers.BlocksImport)))
                    {
                        result.Skipped++;
                        result.PrivateSkipped++;
                        continue;
                    }
                    entry = objects == null ? null : ConvertPayload(objects, kind, source, budget, token, legacy, out fallback);
                    if (entry == null) { result.Skipped++; continue; }
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException or FormatException)
                {
                    result.Skipped++;
                    continue;
                }
                if (bundle != "") names[bundle] = source;
                var item = entry.Item.With(portable: MatchFields(row, entry.Item, kind));
                if (!custom && item.Editable && !fallback && (item.Text.StartsWith(title, StringComparison.Ordinal) ||
                    item.Bookmarks.Any(b => b.Title == title))) title = "";
                records.TryGetValue(item.Digest, out var previous);
                var old = previous?.Item;
                if (old != null)
                {
                    result.Repeated++;
                    if (old.Title != "" && (!custom || old.CopiedUtc > copied)) title = old.Title;
                    if (old.CopiedUtc > copied)
                    {
                        entry = previous!;
                        item = old;
                        copied = old.CopiedUtc;
                    }
                    pin |= old.Pinned;
                    invisible &= old.Hidden;
                }
                else if (fallback) result.TextFallbacks++;
                int change = item.HistoryBytes - (old?.HistoryBytes ?? 0);
                if (item.Binary) images += change;
                else text += change;
                previews += (item.Thumbnail?.Length ?? 0) - (old?.Thumbnail?.Length ?? 0);
                if (text > History.TextBudget || images > History.ImageBudget || previews > 96L * 1024 * 1024)
                    throw new InvalidDataException(Words.MigrationCapacity);
                ids[id] = old?.Id ?? id;
                var clip = item.With(ids[id], copied, pin, false, title, [HoldingKey], invisible);
                records[clip.Digest] = new Entry(clip, entry.Attachment);
            }
        }

        private void ReadPins()
        {
            if (!tables.Contains("pinned_collection_state")) return;
            using var state = db.Prepare("SELECT id,sort_mode FROM pinned_collection_state");
            if (!state.Read()) return;
            if (state.Integer(0) != 1) throw Bad();
            bool manual = state.Flag(1);
            if (state.Read()) throw Bad();
            if (!manual) return;
            using var row = db.Prepare("SELECT clip_id,position FROM pinned_order NOT INDEXED");
            var order = new Dictionary<long,long>();
            while (row.Read())
            {
                token.ThrowIfCancellationRequested();
                long id = row.Integer(0);
                if (!pinned.Contains(id) || order.ContainsKey(id)) throw Bad();
                order.Add(id, row.Integer(1));
            }
            var dates = records.Values.ToDictionary(entry => entry.Item.Id, entry => entry.Item.CopiedUtc);
            var members = pinned.Where(id => ids[id] > 0).OrderByDescending(order.ContainsKey)
                .ThenByDescending(id => order.TryGetValue(id, out long rank) ? rank : 0)
                .ThenByDescending(id => dates[ids[id]]).ThenByDescending(id => id)
                .Select(id => ids[id]).Distinct().ToArray();
            if (members.Length != 0) groups.Add(new ClipGroup("置顶", key: "Pinned", order: members));
        }

        private Dictionary<long, string> ReadDefaultRoles()
        {
            var roles = new Dictionary<long, string>();
            if (!tables.Contains("default_smart_lists")) return roles;
            using var row = db.Prepare("SELECT list_id,role FROM default_smart_lists NOT INDEXED LIMIT 513");
            int count = 0;
            while (row.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > PasteNow.MaxLists) throw TooMany();
                if (row.Missing(0)) continue; // A default deleted on the Mac.
                long id = row.Integer(0);
                if (id <= 0 || roles.ContainsKey(id)) throw Bad();
                roles.Add(id, row.String(1, 256));
            }
            return roles;
        }

        // Require the native role, an original localized title and the exact
        // rule. A renamed default or a user's same-named list stays portable.
        private static bool SharedView(string role, ClipGroup group)
        {
            if (group.Any || group.Rules.Length != 1) return false;
            var rule = group.Rules[0];
            return (role, group.Name, rule.Field, rule.Value) is
                ("today", "今天" or "Today", RuleField.PortableDate, "今天") or
                ("text", "文本" or "Text", RuleField.UniformType, "public.text") or
                ("image", "图像" or "Image", RuleField.UniformType, "public.image") or
                ("link", "链接" or "Links", RuleField.UniformType, "public.url");
        }

        private void ReadLists(long version)
        {
            var roles = ReadDefaultRoles();
            var definitions = new List<(long Id, ClipGroup? Group, bool Manual, long Position)>();
            var members = new Dictionary<long, List<(long Id, long Rank)>>();
            string sort = version >= 3 ? "sort_mode" : "rule IS NULL";
            using (var row = db.Prepare($"SELECT id,name,rule,{sort},position FROM lists NOT INDEXED"))
            {
                while (row.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (definitions.Count == PasteNow.MaxLists) throw TooMany();
                    long id = row.Integer(0);
                    if (id < 1 || members.ContainsKey(id)) throw Bad();
                    string name = row.String(1, 16384);
                    members.Add(id, []);
                    ClipGroup? group = null;
                    try
                    {
                        group = row.Missing(2) ?
                            new ClipGroup(PasteNow.Label(name, 40), key: "mac-" + PasteNow.Hash(name)) :
                            Filter(name, row.Blob(2, 65536), names);
                        group?.Validate();
                    }
                    catch (InvalidDataException) { group = null; }
                    if (group == null || !keys.Add(group.Key)) { result.SkippedGroups++; group = null; }
                    definitions.Add((id, group, row.Flag(3), row.Integer(4)));
                }
            }
            using (var row = db.Prepare("SELECT list_id,entry_id,position FROM memberships NOT INDEXED"))
            {
                int count = 0;
                while (row.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > 100000) throw TooMany();
                    if (!members.TryGetValue(row.Integer(0), out var list) ||
                        !ids.TryGetValue(row.Integer(1), out long id)) throw Bad();
                    if (id > 0) list.Add((id, row.Integer(2)));
                }
            }
            foreach (var def in definitions.OrderBy(d => d.Position).ThenBy(d => d.Id))
            {
                if (def.Group is not ClipGroup group) continue;
                if (group.Smart)
                {
                    if (roles.TryGetValue(def.Id, out string role) && SharedView(role, group)) result.LocalViews++;
                    else groups.Add(group);
                    continue;
                }
                var groupIds = members[def.Id].OrderByDescending(m => m.Rank).ThenByDescending(m => m.Id)
                    .Select(m => m.Id).Distinct().ToArray();
                foreach (long id in groupIds)
                {
                    if (!links.TryGetValue(id, out var list)) links.Add(id, list = []);
                    list.Add(group.Key);
                }
                groups.Add(new ClipGroup(group.Name, key: group.Key, order: def.Manual ? groupIds : []));
            }
        }
    }
}
