using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;

namespace OpenClipboard.Core;

internal sealed partial class History : IDisposable
{
    internal const long TextBudget = 24 * 1024 * 1024;
    internal const long ImageBudget = 128 * 1024 * 1024;
    private readonly Database db;
    private List<Clip> items = [];
    public Preferences Settings { get; private set; } = new();
    public Clip[] Items => items.ToArray();
    public bool IsDemo { get; }

    // Payloads are encrypted. Plain columns are limited to structural
    // metadata (IDs, timestamps, pin flags, snapshot slots and lengths).
    private static byte[] Protect(byte[] bytes) =>
        ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(byte[] bytes) =>
        ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);

    public History(string folder) : this(HistoryLocation.Active(folder)) { }

    internal bool RecoveredDatabase { get; }
    internal bool CreatedReplacement { get; }

    public static History Demo(IEnumerable<Entry> examples)
    {
        var demo = new History(location: null);
        try
        {
            demo.Save(new Preferences { Paused = true, FloatInTaskbar = true, HideExtraGroups = true });
            demo.AddSamples(examples);
            return demo;
        }
        catch { demo.Dispose(); throw; }
    }

    internal History(HistoryLocation? location)
    {
        IsDemo = location == null;
        RecoveredDatabase = location?.Replacement == true;
        bool firstRun = location is { Existing: false };
        CreatedReplacement = firstRun && RecoveredDatabase;
        db = location?.Open() ?? new Database(":memory:");
        try
        {
            db.Execute("PRAGMA secure_delete=ON");
            // A replacement is published only after its privacy settings
            // have committed. A missing preference row is not a first run.
            if (!firstRun && RecoveredDatabase)
            {
                using var verify = db.Prepare("SELECT 1 FROM preferences WHERE id=1");
                if (!verify.Read()) throw new InvalidDataException(Words.HistoryPointerInvalid);
            }
            db.Execute("CREATE TABLE IF NOT EXISTS history (id INTEGER PRIMARY KEY AUTOINCREMENT, copied INTEGER NOT NULL," +
                " pinned INTEGER NOT NULL, info BLOB NOT NULL, image BLOB)");
            db.Execute("CREATE TABLE IF NOT EXISTS preferences (id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
            PrepareGroups();
            PrepareLayout();
            PrepareUsage(location?.FilePath);
            bool hasPreferences;
            using (var query = db.Prepare("SELECT data FROM preferences WHERE id=1"))
            {
                hasPreferences = query.Read();
                if (hasPreferences)
                {
                    using var stream = new MemoryStream(Unprotect(query.Bytes(0)));
                    Settings = (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(stream);
                    Settings.Validate();
                }
            }
            if (!firstRun && !hasPreferences && !IsDemo) PanelKeys.KeepLegacyGroupShortcut(Settings);
            ReadLibrary(hasPreferences);
            // An older client can create pins while the navigation tab is absent.
            if (Groups.Any(g => g.Removed) && items.Any(c => c.Pinned)) SaveGroups(Groups);
            // No silent time-based deletion on upgrades, including pre-settings builds.
            if (firstRun)
            {
                if (RecoveredDatabase)
                {
                    // Old links are numeric, including ones saved outside the
                    // app. Start a fresh, sparse range below the JSON safe limit.
                    long first = (0x100000000L + BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0)) << 19;
                    db.Execute("INSERT INTO sqlite_sequence(name,seq) VALUES ('history',?)", first);
                }
                Save(new Preferences
                {
                    Limit = 2000, Retention = 30, WelcomePending = !RecoveredDatabase, Paused = RecoveredDatabase,
                    Anchor = PanelAnchor.Taskbar, HideExtraGroups = true
                });
            }
            else if (!IsDemo) Prune(DateTime.UtcNow);
        }
        catch (DatabaseFailure error) when (error.Damage && location is { Existing: true })
        {
            db.Dispose();
            throw new DamagedHistory(location, error);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private void StorePreferences(Preferences settings) =>
        db.Execute("INSERT OR REPLACE INTO preferences (id, data) VALUES (1, ?)", Encode(settings));

    public void Save(Preferences settings, Clip[]? expected = null)
    {
        if (expected != null && !items.SequenceEqual(expected))
            throw new InvalidOperationException(Words.CleanupChanged);
        var next = settings.Clone();
        next.Validate();
        var usage = Usage.Retain(next.Rules);
        Change(list =>
        {
            StorePreferences(next);
            if (usage != Usage) SaveCounts(usage);
            if (next.Retention != Settings.Retention) ClearBefore(list, next.Cutoff(DateTime.UtcNow));
            if (next.Limit < Settings.Limit || next.HistoryBytes < Settings.HistoryBytes)
                Trim(list, next);
            if (next.HexMode != Settings.HexMode)
                for (int i = 0; i < list.Count; ++i) list[i] = list[i].WithColors(next.HexMode);
        });
        Settings = next;
        Usage = usage;
    }

    public Clip Add(Entry entry, string? groupKey = null) => AddEntries([entry], groupKey, null)[0];

    // One clipboard event is one transaction, including per-rule counters.
    // Rejected content has no attachment or payload to write to the database.
    public Clip[] Accept(CaptureResult input, string? groupKey = null, bool countHit = true)
    {
        if (Settings.Paused) return [];
        string? hit = countHit && input.Match != null && Settings.Rules.Any(r => r.Id == input.Match && r.Enabled)
            ? input.Match : null;
        if (input.Entries.Length == 0 && hit == null) return [];
        return AddEntries(input.Entries, groupKey, hit);
    }

    private Clip[] AddEntries(Entry[] entries, string? groupKey, string? hit, DropPoint? drop = null)
    {
        var group = groupKey == null ? null : RequireGroup(groupKey);
        var nextGroups = Groups;
        var accepted = new List<Clip>();
        var nextUsage = hit == null ? Usage : Usage.Hit(hit);
        if (entries.Length > 0)
        {
            if (entries.Length > Clip.MaxFiles) throw new InvalidDataException(Words.TooManyClips);
            if (entries.Length > 1 && entries.Any(e => e.Item.Kind != Kind.Files))
                throw new InvalidDataException(Words.UnsupportedBatch);
        }
        Change(list =>
        {
            var now = DateTime.UtcNow;
            long added = 0;
            // Capture already de-duplicates split paths. Resolve every prior
            // row before doing any DPAPI work and sort only at commit.
            Dictionary<string, int>? byDigest = null;
            if (entries.Length > 8)
            {
                byDigest = new Dictionary<string, int>(list.Count, StringComparer.Ordinal);
                for (int i = 0; i < list.Count; ++i) byDigest.Add(list[i].Digest, i);
                if (group?.CanAdd != true && entries.Count(e => !e.Item.Protected &&
                    (!byDigest.TryGetValue(e.Item.Digest, out int index) || !list[index].Protected)) > Settings.Limit)
                    throw new InvalidOperationException(Words.HistoryClipLimit);
            }
            long snapshotBytes = entries.Any(e => e.Snapshots.Length > 0) ? list.Sum(c => (long)c.SnapshotBytes) : 0;
            foreach (var entry in entries)
            {
                int previous = list.Count;
                int at = byDigest == null ? list.FindIndex(c => c.Digest == entry.Item.Digest) :
                    byDigest.TryGetValue(entry.Item.Digest, out int position) ? position : -1;
                int replaced = at < 0 ? 0 : list[at].SnapshotBytes;
                var item = Upsert(list, entries.Length == 1 ? entry :
                    new Entry(entry.Item.With(time: now.AddTicks(-accepted.Count)), entry.Attachment, entry.Snapshots),
                    at, snapshotBytes - replaced, group);
                snapshotBytes += item.SnapshotBytes - replaced;
                if (byDigest != null && at < 0) byDigest.Add(item.Digest, previous);
                if (list.Count > previous && !item.Sample) ++added;
                accepted.Add(item);
            }
            if (added != 0) nextUsage = nextUsage.With(added: added);
            if (nextUsage != Usage) SaveCounts(nextUsage);
            if (accepted.Count == 0) return;
            if (accepted.Count(c => !c.Protected) > Settings.Limit)
                throw new InvalidOperationException(Words.HistoryClipLimit);
            Trim(list, Settings, accepted[0].Id);
            if (accepted.Count > 8 ? !new HashSet<Clip>(list).IsSupersetOf(accepted) : accepted.Any(c => !list.Contains(c)))
                throw new InvalidOperationException(Words.BatchFull);
            if (drop != null && group?.CanAdd == true && (drop.AtRow || group.Order.Length > 0))
            {
                long[] order = drop.Arrange(group, list, accepted.Select(c => c.Id).ToArray());
                var ordered = new ClipGroup(group.Name, key: group.Key, order: order);
                nextGroups = Groups.Select(g => g == group ? ordered : g).ToArray();
            }
        }, () => nextGroups);
        Usage = nextUsage;
        return accepted.ToArray();
    }

    public int AddSamples(IEnumerable<Entry> examples) => InsertSamples(examples).Length;

    internal Clip[] InsertSamples(IEnumerable<Entry> examples)
    {
        var added = new List<Clip>();
        Change(list =>
        {
            foreach (var entry in examples)
            {
                if (list.Any(c => c.Digest == entry.Item.Digest)) continue;
                added.Add(Upsert(list, entry, -1, entry.Snapshots.Length == 0 ? 0 : list.Sum(c => (long)c.SnapshotBytes), null));
            }
            if (list.Count(c => !c.Protected) > Settings.Limit || OverBudget(list))
                throw new InvalidOperationException(Words.SamplesFull);
        });
        return added.ToArray();
    }

    internal int UndoSamples(Clip[] added)
    {
        // Editing, re-copying, pinning or grouping a sample turns it into
        // regular history. An older sample with the same content isn't ours.
        var batch = added.ToDictionary(c => c.Id);
        return RemoveWhere(c => c.Sample && batch.TryGetValue(c.Id, out var saved) &&
            saved.Digest == c.Digest && saved.CopiedUtc == c.CopiedUtc);
    }

    public void RemoveSamples() => RemoveWhere(c => c.Sample);
    public void Clear() => Change(list => ClearBefore(list, DateTime.MaxValue));

    private int RemoveWhere(Predicate<Clip> predicate)
    {
        int count = 0;
        Change(list =>
        {
            foreach (var clip in list.FindAll(predicate)) DeleteRow(clip.Id);
            count = list.RemoveAll(predicate);
        });
        return count;
    }

    public Entry Get(long id) => LoadAttachment(Find(items, id));

    // Run on the serial worker immediately before assembling any output.
    // Metadata such as pin, timestamp and group is allowed to change.
    internal void VerifySelection(Clip[] displayed, OutputFormat? style)
    {
        int[] current = Positions(displayed.Select(c => c.Id).ToArray());
        for (int i = 0; i < displayed.Length; ++i)
        {
            var item = items[current[i]];
            if (item.Digest != displayed[i].Digest ||
                style == OutputFormat.Markdown && item.Title != displayed[i].Title ||
                style == OutputFormat.SnapshotPictures && item.FileImages != displayed[i].FileImages)
                throw new InvalidOperationException(Words.ContentSelectionChanged);
        }
    }

    private Entry LoadAttachment(Clip clip)
    {
        // The v1 image column holds encrypted PNG, PDF or native text formats.
        if (!clip.Attached) return new Entry(clip);
        using var row = db.Prepare("SELECT image FROM history WHERE id=?", clip.Id);
        if (!row.Read()) throw new InvalidOperationException(Words.ClipRemoved);
        byte[] bytes = Unprotect(row.Bytes(0));
        if (clip.Kind == Kind.Pdf && !clip.MatchesPdf(bytes)) throw PdfData.Invalid();
        return new Entry(clip, bytes);
    }

    internal Clip PlainSource(Clip item)
    {
        if (!item.NeedsBookmarkIndex) return item;
        return item.IndexBookmarks(LoadAttachment(item).Attachment!);
    }

    // Callers supply display order, not click order. Prepare the entire batch
    // before opening the clipboard. No merged record is added to history.
    public Entry GetSelection(long[] ids, bool plain = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var (value, document) = MergeSelection(Resolve(ids), plain, token);
        if (document == null) return value!;
        if (document.Html.Length >= TextFormats.Limit) throw new InvalidDataException(Words.LargeRich);
        return Entry.FromText(document.Text, "Open Clipboard", document.Html, document.Rtf);
    }

    internal (Entry? Value, PictureDocument? Document) PrepareOutput(long[] ids, bool plain, bool editor, CancellationToken token,
        Func<Clip[], Dictionary<Clip, Entry[]>>? readPictures = null, bool richEditor = false)
    {
        token.ThrowIfCancellationRequested();
        var selected = Resolve(ids);
        if (readPictures != null || PictureDocument.Supports(selected))
        {
            if (editor && !richEditor) throw new InvalidOperationException(Words.NoEditorImages);
            Dictionary<Clip, Entry>? expanded = null;
            if (readPictures != null)
            {
                var files = readPictures(selected);
                var blocks = new List<Clip>();
                expanded = [];
                foreach (var item in selected)
                {
                    if (item.Kind != Kind.Files) { blocks.Add(item); continue; }
                    if (!files.TryGetValue(item, out var images) || images.Length != item.FileCount)
                        throw new InvalidDataException(Words.UnreadableImages);
                    foreach (var image in images)
                    {
                        blocks.Add(image.Item);
                        expanded.Add(image.Item, image);
                    }
                }
                // A single file should paste into image-only targets too.
                if (blocks.Count == 1) return Single(expanded[blocks[0]]);
                selected = blocks.ToArray();
            }
            Entry Load(Clip clip)
            {
                if (expanded != null && expanded.TryGetValue(clip, out var image)) return image;
                var entry = LoadAttachment(clip);
                if (plain && clip.NeedsBookmarkIndex && entry.Attachment is { } data)
                    return new Entry(clip.IndexBookmarks(data), data);
                return entry;
            }
            return Document(PictureDocument.Create(selected, Load, token, plain));
        }
        var (value, document) = MergeSelection(selected, plain, token);
        if (document != null) return Document(document);
        return Single(value!);

        (Entry?, PictureDocument?) Single(Entry item)
        {
            if (editor && item.Item.Editable && item.Item.Text.Length > Clip.MaxText)
                throw new InvalidOperationException(Words.EditorBatchLimit);
            if (editor && richEditor && item.Item.Kind == Kind.Image && item.Item.PngBytes * 4L / 3 >= TextFormats.Limit)
                throw new InvalidOperationException(Words.InlineLimit);
            return (item, null);
        }

        (Entry?, PictureDocument?) Document(PictureDocument result)
        {
            if (editor && richEditor && result.Html.Length >= TextFormats.Limit)
                throw new InvalidOperationException(Words.InlineLimit);
            return (null, result);
        }
    }

    private (Entry? Value, PictureDocument? Document) MergeSelection(Clip[] selected, bool plain, CancellationToken token)
    {
        if (selected.Length == 1)
        {
            var item = selected[0];
            return (plain && item.HasFormatting
                ? new Entry(Clip.FromText(TextOutput.Plain(PlainSource(item)), item.Source)) : LoadAttachment(item), null);
        }
        if (selected.All(c => c.Editable))
        {
            if (plain)
            {
                for (int i = 0; i < selected.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    selected[i] = PlainSource(selected[i]);
                }
                return (new Entry(Clip.TextSelection(selected, true, token)), null);
            }
            if (selected.Any(c => c.HasFormatting) &&
                selected.Sum(c => (long)c.Text.Length) + 2L * (selected.Length - 1) <= Clip.MaxText)
            {
                var content = new InlineBatch();
                try
                {
                    for (int i = 0; i < selected.Length; ++i)
                    {
                        token.ThrowIfCancellationRequested();
                        content.Append(LoadAttachment(selected[i]), false, token);
                    }
                    var merged = content.Build();
                    if (merged.Count != 0)
                        return (null, PictureDocument.FromInline(merged, token, retainAlt: true));
                    return (merged.Value.Encode("Open Clipboard"), null);
                }
                catch (InvalidDataException) when (!content.HasPictures) { /* Plain fallback for text styles only. */ }
            }
            // The text-only transport can exceed a single draft's limits.
            // A style overflow, even before the first picture, must not turn
            // a selection containing embedded media into a partial copy.
            foreach (var item in selected)
            {
                token.ThrowIfCancellationRequested();
                if (!item.HasFormatting || LoadAttachment(item).Attachment is not { } data) continue;
                if (EmbeddedPictures.HasPict(data) || EmbeddedPictures.HasImageTag(data) &&
                    EmbeddedPictures.Indicators(data, null).HasImages)
                    throw new InvalidOperationException(Words.IllustratedTextLimit);
            }
            return (new Entry(Clip.TextSelection(selected, false, token)), null);
        }
        if (selected.All(c => c.Kind == Kind.Files))
            return (new Entry(Clip.FileSelection(selected)), null);
        throw new InvalidOperationException(Words.BatchMedia);
    }

    public Entry Delete(long id) => DeleteMany([id])[0];

    public string ConvertSelection(long[] ids, OutputFormat format, System.Threading.CancellationToken token) =>
        TextOutput.Format(Resolve(ids), format, token, demo: IsDemo);

    public Entry[] DeleteMany(long[] ids) => Remove(ids, false).Deleted;

    public Removal Remove(long[] ids, bool fromHome)
    {
        if (ids.Length > 10000) throw new InvalidOperationException(Words.MaxRemove);
        var selected = Resolve(ids);
        if (fromHome && selected.Any(c => c.Hidden))
            throw new InvalidOperationException(Words.HomeChanged);
        var hidden = selected.Where(c => fromHome && c.Groups.Length > 0).ToArray();
        var removing = new HashSet<long>(ids.Except(hidden.Select(c => c.Id)));
        var deleted = selected.Where(c => removing.Contains(c.Id)).Select(c => ReadFiles(c, deleting: true)).ToArray();
        Change(list =>
        {
            ChangeVisibility(list, hidden.Select(c => c.Id), true);
            foreach (var id in removing) DeleteRow(id);
            list.RemoveAll(c => removing.Contains(c.Id));
        });
        return new Removal(ids, deleted, hidden.Select(c => c.Id).ToArray());
    }

    public void Restore(Entry deleted) => RestoreMany([deleted]);

    public int RestoreMany(Entry[] entries) => Undo(new Removal(entries.Select(c => c.Item.Id).ToArray(), entries, []));

    public int Undo(Removal removal)
    {
        int restored = 0;
        Change(list =>
        {
            restored += ChangeVisibility(list, removal.Hidden, false);
            var seen = new HashSet<string>(list.Select(c => c.Digest));
            foreach (var entry in removal.Deleted)
            {
                var clip = entry.Item;
                // Do not overwrite an intervening copy or restore deleted groups.
                if (!seen.Add(clip.Digest)) continue;
                clip = clip.With(groups: ActiveGroups(clip.Groups)).WithColors(Settings.HexMode);
                db.Execute("INSERT INTO history (id,copied,pinned,info,image) VALUES (?,?,?,?,?)", clip.Id,
                    clip.CopiedUtc.Ticks, clip.Pinned ? 1 : 0, Protect(clip.Serialize()),
                    entry.Attachment == null ? null! : Protect(entry.Attachment));
                StoreImages(clip, entry.Snapshots);
                if (clip.Annotated) WriteAnnotation(clip);
                list.Add(clip);
                restored++;
            }
            if (OverBudget(list)) throw new InvalidOperationException(Words.RestoreFull);
        });
        return restored;
    }

    public void Pin(long id)
    {
        Change(list =>
        {
            var clip = Find(list, id);
            Replace(list, clip, clip.With(pinned: !clip.Pinned, sample: false));
            Trim(list, Settings, id);
        });
    }

    public Clip Edit(long id, string text) => EditText(id, Find(items, id).Digest, StyledText.Plain(text));

    // Compare the actual body, not its position. Pin, group, source and title
    // changes made in another window while editing are deliberately kept.
    internal Clip EditText(long id, string expected, StyledText draft) =>
        EditText(id, expected, new InlineDocument(draft, []));

    internal Clip EditText(long id, string expected, InlineDocument draft)
    {
        Clip old = Find(items, id);
        if (!old.Editable || old.Digest != expected)
            throw new InvalidOperationException(Words.SaveDraftAsNew);
        var entry = draft.Encode(old.Source);
        var edited = entry.Item.With(id, old.CopiedUtc, old.Pinned, sample: false,
            title: old.Title, groups: old.Groups, hidden: old.Hidden);
        if (edited.Digest == old.Digest) return old;
        if (Settings.ItemMiB > 0 && edited.Cost > Settings.ItemMiB * 1024L * 1024L)
            throw new InvalidDataException(Words.EditedTextLimit);
        if (items.Any(c => c.Id != id && c.Digest == edited.Digest))
            throw new InvalidOperationException(Words.DuplicateContent);
        Change(list =>
        {
            edited = Replace(list, old, edited);
            if (OverBudget(list)) throw new InvalidOperationException(Words.TextStorageFull);
            if (old.HasFormatting || edited.HasFormatting)
                db.Execute("UPDATE history SET image=? WHERE id=?", entry.Attachment == null ? null! : Protect(entry.Attachment), id);
        });
        return edited;
    }

    public void Used(params long[] ids)
    {
        var indices = Positions(ids);
        if (Settings.KeepOrder)
        {
            // Reusing an example still makes it a regular record. Other
            // entries need no SQL at all when their timestamp is preserved.
            var samples = indices.Where(index => items[index].Sample).ToArray();
            if (samples.Length == 0) return;
            Change(list =>
            {
                foreach (int index in samples) Replace(list, list[index], list[index].With(sample: false), index);
            });
            return;
        }
        Change(list =>
        {
            var now = DateTime.UtcNow;
            using var update = db.Prepare("UPDATE history SET copied=? WHERE id=?");
            for (int i = 0; i < indices.Length; i++)
            {
                int index = indices[i];
                var clip = list[index];
                var next = clip.With(time: now.AddTicks(-i), sample: false);
                if (clip.Sample) Replace(list, clip, next, index);
                else
                {
                    update.ExecutePair(next.CopiedUtc.Ticks, clip.Id);
                    list[index] = next;
                }
            }
        });
    }

    private Clip Upsert(List<Clip> list, Entry entry, int at, long otherSnapshots, ClipGroup? group)
    {
        var clip = entry.Item;
        if (clip.Attached != (entry.Attachment != null)) throw new InvalidDataException();
        if (clip.Kind == Kind.Pdf && !clip.MatchesPdf(entry.Attachment!)) throw PdfData.Invalid();
        if (clip.Vector) _ = entry.Vector;
        if (clip.IsImageGroup) _ = entry.Group;
        var existing = at < 0 ? null : list[at];
        if (entry.Snapshots.Length > 0 && otherSnapshots + clip.SnapshotBytes > SnapshotBudget)
        {
            // Optional images can never evict a history entry or prevent a
            // normal path capture when their separate allowance is full.
            clip = clip.WithImages([]);
            entry = new Entry(clip);
        }
        if (existing != null)
            clip = clip.With(id: existing.Id, pinned: existing.Pinned || clip.Pinned, title: existing.Title, groups: existing.Groups);
        if (group?.CanAdd == true) clip = Membership(clip, group, true);
        if (existing != null)
        {
            if (entry.Snapshots.Length > 0) ReplaceImages(clip, entry.Snapshots);
            else clip = clip.WithImages(existing.FileImages);
            return Replace(list, existing, clip, at);
        }

        return Insert(list, clip, entry.Attachment, entry.Snapshots);
    }

    private Clip Insert(List<Clip> list, Clip clip, byte[]? attachment, FileSnapshot[]? snapshots = null)
    {
        db.Execute("INSERT INTO history (copied, pinned, info, image) VALUES (?, ?, ?, ?)",
            clip.CopiedUtc.Ticks, clip.Pinned ? 1 : 0, Protect(clip.Serialize()),
            attachment == null ? null! : Protect(attachment));
        clip = clip.With(id: db.LastId).WithColors(Settings.HexMode);
        StoreImages(clip, snapshots);
        if (clip.Annotated) WriteAnnotation(clip);
        list.Add(clip);
        return clip;
    }

    private Clip Replace(List<Clip> list, Clip old, Clip next, int? at = null)
    {
        next = next.WithColors(Settings.HexMode);
        db.Execute("UPDATE history SET copied=?, pinned=?, info=? WHERE id=?",
            next.CopiedUtc.Ticks, next.Pinned ? 1 : 0, Protect(next.Serialize()), old.Id);
        if (old.Title != next.Title || old.Hidden != next.Hidden || !old.Groups.SequenceEqual(next.Groups) ||
            old.LinkIndex != next.LinkIndex || old.LinkConflict != next.LinkConflict || old.Portable != next.Portable ||
            !old.SuggestedFormats.SequenceEqual(next.SuggestedFormats)) WriteAnnotation(next);
        list[at ?? list.IndexOf(old)] = next;
        return next;
    }

    private void DeleteRow(long id) => db.Execute("DELETE FROM history WHERE id=?", id);
    private static Clip Find(List<Clip> list, long id) =>
        list.Find(c => c.Id == id) ?? throw new InvalidOperationException(Words.ClipRemoved);

    private bool OverBudget(List<Clip> list) => new Capacity(list).Excess(Settings);

    private void Trim(List<Clip> list, Preferences settings, long keep = 0)
    {
        var remove = new Capacity(list).Evictions(list, settings, keep);
        if (remove.Length == 0) return;
        var evicted = new HashSet<long>(remove.Select(c => c.Id));
        foreach (long id in evicted) DeleteRow(id);
        list.RemoveAll(c => evicted.Contains(c.Id));
    }

    private void Change(Action<List<Clip>> body, Func<ClipGroup[]>? updatedGroups = null)
    {
        var next = new List<Clip>(items);
        var plan = Groups;
        db.Transaction(() =>
        {
            body(next);
            plan = ResolvePins(updatedGroups?.Invoke() ?? Groups, next);
            if (plan == Groups) return;
            ValidateGroups(plan);
            db.Execute("INSERT OR REPLACE INTO library (id, data) VALUES (1, ?)", Encode(plan));
        });
        Groups = plan;
        items = next.OrderByDescending(c => c.CopiedUtc).ThenByDescending(c => c.Id).ToList();
    }

    // Called on the existing store worker, between capture/edit transactions.
    // This only asks the connection to release unused pages.
    internal bool ReleaseCachedPages()
    {
        try { db.Execute("PRAGMA shrink_memory"); return true; }
        catch (DatabaseFailure) { return false; }
    }

    public void Dispose() => db.Dispose();
}
