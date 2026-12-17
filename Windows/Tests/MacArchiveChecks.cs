using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // The compressed resource is a real HistoryStore.exportArchive result
    // produced with the Swift fixture at origin/main 6a8045e.
    private static string SwiftArchive(string temp, string name = "雾桥 #100%23.ocarchive", string resource = "main")
    {
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, name);
        using var embedded = typeof(Program).Assembly.GetManifestResourceStream(resource + ".ocarchive.gz")!;
        using var gzip = new GZipStream(embedded, CompressionMode.Decompress);
        using var file = File.Create(path);
        gzip.CopyTo(file);
        return path;
    }

    private static void RejectMac<T>(Action action, string description) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, description); return; }
        throw new Exception("Expected rejection: " + description);
    }

    private static void CheckMacArchive(string temp)
    {
        string path = SwiftArchive(temp);
        var original = File.ReadAllBytes(path);
        var mtime = File.GetLastWriteTimeUtc(path);
        using (var db = Database.OpenMac(path, default))
        {
            using var rows = db.Prepare("SELECT id,kind,created_at,pinned,data FROM clips JOIN clip_payloads ON id=clip_id ORDER BY id");
            Check(rows.Read() && rows.Integer(0) == 1 && rows.String(1, 32) == "text" &&
                rows.Real(2) == 1700000001.25 && rows.Flag(3), "Swift timestamps, types and flags");
            var payload = rows.Blob(4, 9000);
            var items = PropertyList.ClipboardItems(payload, default);
            var formats = items.Single();
            Check(formats.Count == 2 && formats["public.utf8-plain-text"].SequenceEqual(formats["public.plain-text"]) &&
                Encoding.UTF8.GetString(formats["public.plain-text"]).EndsWith("｜完整尾部"), "aliased binary data and Unicode tail");
            RejectMac<InvalidDataException>(() => rows.Blob(4, 512), "bounded blobs");
            RejectMac<InvalidDataException>(() => rows.String(4, 16384), "no implicit string coercion");
            RejectMac<InvalidDataException>(() => rows.Integer(1), "no implicit number coercion");
            RejectMac<InvalidDataException>(() => PropertyList.ClipboardItems(BinaryList(), default), "unrelated binary plist");
            RejectMac<InvalidDataException>(() => PropertyList.ClipboardItems(payload.Take(100).ToArray(), default), "truncated plist");
            RejectMac<OperationCanceledException>(() => PropertyList.ClipboardItems(payload, new(true)), "plist cancellation");
            int count = 1;
            while (rows.Read()) count += PropertyList.ClipboardItems(rows.Blob(4, 9000), default).Length;
            Check(count == 10, "all original items including multi-item text");
            RejectMac<DatabaseFailure>(() => db.Execute("DELETE FROM clips"), "SQLite import is read only");
            RejectMac<IOException>(() => { using var _ = File.OpenWrite(path); }, "immutable file cannot be changed");
        }
        Check(File.GetLastWriteTimeUtc(path) == mtime && File.ReadAllBytes(path).SequenceEqual(original) &&
            Directory.GetFiles(temp).Length == 1, "no writes, journals or lock files");
        RejectMac<OperationCanceledException>(() => Database.OpenMac(path, new(true)).Dispose(), "open cancellation");
        File.WriteAllText(path + "-wal", "");
        RejectMac<InvalidDataException>(() => Database.OpenMac(path, default).Dispose(), "live WAL rejected");
        File.Delete(path + "-wal");
        using (var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            RejectMac<IOException>(() => Database.OpenMac(path, default).Dispose(), "deny concurrent writer");
        File.WriteAllBytes(path, original.Take(original.Length - 1).ToArray());
        RejectMac<InvalidDataException>(() => Database.OpenMac(path, default).Dispose(), "short final page");
        original[71]++;
        File.WriteAllBytes(path, original);
        RejectMac<InvalidDataException>(() => Database.OpenMac(path, default).Dispose(), "other application ID");
        original[71]--;
        original[63]++;
        File.WriteAllBytes(path, original);
        RejectMac<InvalidDataException>(() => Database.OpenMac(path, default).Dispose(), "newer schema");
        CheckMacMerge(temp);
        CheckMacPrivacy(temp);
        CheckMacSelections(temp);
    }

    private static void CheckMacPrivacy(string temp)
    {
        var path = SwiftArchive(temp, "privacy.ocarchive");
        foreach (string marker in MacNoHistory.Concat(new[] { "COM.AGILEBITS.ONEPASSWORD", "Clipboard Viewer Ignore" }))
        {
            byte[] payload = PropertyList.EncodeClipboard([
                [("public.text", Encoding.UTF8.GetBytes("first"))],
                [("public.text", Encoding.UTF8.GetBytes("last")), (marker, Array.Empty<byte>())]], default);
            Check(PropertyList.ClipboardItems(payload, default)[1][marker].Length == 0, "real zero-length marker");
            using (var db = new Database(path))
            {
                db.Execute("UPDATE clip_payloads SET data=? WHERE clip_id=1", payload);
                db.Execute("UPDATE clip_pastenow_types SET primary_type=? WHERE clip_id=2", marker);
                db.Execute("UPDATE clip_pastenow_types SET secondary_type=? WHERE clip_id=3", marker);
            }
            var batch = MacArchive.Read(path);
            Check(batch.Entries.All(e => e.Item.Id > 3) && batch.Skipped == 4 && batch.Entries.Length == 5 &&
                batch.PrivateSkipped == 3 && batch.Unsupported == 1 &&
                batch.Groups.All(g => g.Order.All(id => id > 3)), "no partial clips or orphaned positions " + marker);
        }
    }

    private static void CheckMacMerge(string temp)
    {
        var stable = MacArchive.Read(SwiftArchive(temp, "stable.ocarchive", "stable"));
        Check(stable.SkippedGroups == 0 && stable.Entries.Length == 8, "stable Swift fixture");
        var legacy = stable.Groups.Single(g => g.Name == "雾桥检索");
        Check(!legacy.Any && legacy.Rules.Length == 4 && legacy.Rules[0].Field == RuleField.HistorySearch &&
            legacy.Rules[1].Value == "文本,富文本" && legacy.Rules[2].Value == "Notes" &&
            legacy.Rules[3].Value == "3650" && stable.Entries.Count(e => legacy.Matches(e.Item, new DateTime(2026,12,17))) == 2,
            "legacy encoding of a simple smart list matches Swift search, kinds, source and rolling window");
        var path = SwiftArchive(temp, "real.ocarchive");
        var batch = MacArchive.Read(path);
        Check(batch.Entries.Length == 8 && batch.Skipped == 1 && batch.SkippedGroups == 0 && batch.TextFallbacks == 1,
            $"actual Swift migration counts {batch.Entries.Length}/{batch.Skipped}/{batch.SkippedGroups}/{batch.TextFallbacks}");
        Clip Find(long id) => batch.Entries.Single(e => e.Item.Id == id).Item;
        Check(Find(1).Text.EndsWith("｜完整尾部") && Find(1).Title == "雾桥手记" && Find(1).Source == "Notes" &&
            Find(1).CopiedUtc == new DateTime(2023,11,14,22,13,21,250,DateTimeKind.Utc), "actual body, custom title and fractional UTC");
        Check(Find(2).Hidden && Find(2).HasFormatting && StyledText.Read(batch.Entries.Single(e => e.Item.Id == 2)).Styled,
            "hidden formatted item retains bold");
        var (html, _) = TextFormats.Unpack(batch.Entries.Single(e => e.Item.Id == 2).Attachment!);
        Check(Encoding.UTF8.GetString(TextFormats.Fragment(html)!) == "<strong>春潮</strong>来信",
            "prevent a synthetic trailing Chromium line in a single inline selection");
        string Inline(string content, string text) =>
            Encoding.UTF8.GetString(TextRepresentations.InlineFragment(Encoding.UTF8.GetBytes(content), text));
        const string link = "<a href=\"https://example.org/\"><b>甲</b>&amp;乙</a>";
        Check(Inline("<div>" + link + "</div>", "甲&乙") == link, "keep link and exact inline formatting");
        foreach (string protectedHtml in new[] { "<p>甲</p><p>乙</p>", "<p><br/>甲乙</p>", "<p style='color:red'>甲乙</p>",
            "<p><div>甲乙</div></p>", "<p>甲</p>", "<p><span>甲乙</p>", "<p>甲乙<img/></p>" })
            Check(Inline(protectedHtml, "甲乙") == protectedHtml, "leave meaningful or unmatched content intact");
        Check(Find(3).Bookmarks.Single().Title == "Spring" && Find(3).Kind == Kind.Link, "named URL");
        Check(Find(4).Text == "北岸\r\n南岸" && Find(5).Kind == Kind.Color, "multi-object selection and color");
        Check(Find(6).Kind == Kind.Text && Find(6).Text.StartsWith("file:///Users/") && Find(6).Paths.Length == 0 &&
            new SmartRule(RuleField.Extension, "doc,txt").Matches(Find(6), DateTime.Now), "no shell interaction for foreign file references");
        Check(Find(7).Text == "旧编码" && Find(8).Width == 2 && Find(8).Height == 1 && Find(8).Kind == Kind.Image,
            "UTF16 and PNG");
        Check(batch.Entries.All(e => !e.Item.Text.Contains("仅摘要") && !e.Item.Text.Contains("opaque")),
            "private data and excerpts never pasted");
        Check(batch.Groups.Single(g => g.Key == "Pinned").Order.SequenceEqual(new long[] { 1,3 }) &&
            batch.Groups.Single(g => g.Name == "雾桥资料").Order.SequenceEqual(new long[] { 2,1,3 }),
            "native pin and group order preserved");
        var smart = batch.Groups.Single(g => g.Name == "春潮精选");
        Check(smart.Any && smart.Rules.Length == 3 && smart.Rules[1].Matches(Find(8), DateTime.Now) &&
            smart.Rules[1].Matches(Find(3), DateTime.Now) && !smart.Rules[1].Matches(Find(1), DateTime.Now) &&
            smart.Rules[2].SourceValues.Single() == "Notes", "compound kinds and bundle resolution");
        Check(batch.Groups.Count(g => g.Smart) == 6 &&
            batch.Groups.Single(g => g.Name == "Mac 文本").Matches(Find(3), DateTime.Now) &&
            batch.Groups.Single(g => g.Name == "Mac 今天").Rules.Single().Field == RuleField.PortableDate,
            "all native default lists retain their matching semantics");
        string directory = Path.Combine(temp, "database");
        using (var history = new History(directory))
        {
            RejectMac<OperationCanceledException>(() => history.ImportPasteNow(batch, new(true)), "cancel before commit");
            Check(history.Items.Length == 0, "cancel retains local data");
            using (var db = new Database(path)) db.Execute("DELETE FROM clips");
            var counts = history.ImportPasteNow(batch);
            Check(counts.Added == 8 && counts.Merged == 0 && history.Items.Length == 8, "reviewed snapshot unaffected by file changes");
            var a = history.Items.Single(c => c.Title == "雾桥手记");
            history.Rename(a.Id, "本机标题");
            counts = history.ImportPasteNow(batch);
            Check(counts.Added == 0 && counts.Merged == 8 && history.Items.Single(c => c.Id == a.Id).Title == "本机标题",
                "repeated import retains local title");
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            Check(stream.ToArray()[6] == 11, "new local revision only for multi-kind rules");
            stream.Position = 0;
            var backup = ArchiveFile.Read(stream);
            Check(backup.Entries.Length == 8 && backup.Groups.Single(g => g.Name == "春潮精选")
                .Rules[1].Value == "链接,图片", "multi-kind rules round trip through a local encrypted archive");
            history.Prune(DateTime.UtcNow);
        }
        using (var history = new History(directory))
        {
            var group = history.Groups.Single(g => g.Key == MacArchive.HoldingKey);
            Check(history.Items.Length == 8 && history.Items.All(c => c.Groups.Contains(group.Key)),
                "imported history available after pruning and reopen");
            var manual = history.Groups.Single(g => g.Name == "雾桥资料");
            var ordered = manual.Arrange(history.Items.Where(c => c.Groups.Contains(manual.Key))).ToArray();
            Check(ordered.Length == 3 && ordered[0].Text == "春潮来信" && ordered[0].Hidden &&
                ordered[1].Title == "本机标题" && ordered[2].Kind == Kind.Link, "persisted order and visibility");
        }
        RejectMac<OperationCanceledException>(() => MacArchive.Read(path, new(true)), "parse cancellation");
        RejectMac<InvalidDataException>(() => MacArchive.Read(path), "dangling membership rejected");
        path = SwiftArchive(temp, "altered.ocarchive");
        using (var db = new Database(path))
        {
            db.Execute("UPDATE lists SET rule=? WHERE id=2", Encoding.UTF8.GetBytes(
                """{"matchMode":"all","conditions":[{"kinds":{"_0":["text"]}},{"unknown":{"_0":"secret"}}]}"""));
            db.Execute("UPDATE clip_payloads SET data=? WHERE clip_id=4", new byte[] { 1, 2 });
        }
        batch = MacArchive.Read(path);
        Check(batch.Entries.Length == 7 && batch.Skipped == 2 && batch.SkippedGroups == 1 &&
            batch.Groups.All(g => g.Name != "春潮精选"), "unknown predicates and malformed binary records skipped as units");
        using (var db = new Database(path)) db.Execute("CREATE VIEW unnecessary AS SELECT id FROM clips");
        RejectMac<InvalidDataException>(() => MacArchive.Read(path), "view instead of an ordinary archive schema");
    }
}
