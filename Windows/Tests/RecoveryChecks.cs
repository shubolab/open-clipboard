using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static byte[] FirstBlob(Database db, string sql, params object[] bind)
    {
        using var row = db.Prepare(sql, bind);
        if (!row.Read()) throw new Exception("Fixture row missing");
        return row.Bytes(0);
    }

    private static long FirstInteger(Database db, string sql, params object[] bind)
    {
        using var row = db.Prepare(sql, bind);
        if (!row.Read()) throw new Exception("Fixture row missing");
        return row.Number(0);
    }

    private static byte[] SealedFixture(params byte[] bytes) =>
        ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);

    private static void CheckRecovery(string root)
    {
        var path = Path.Combine(root, "rows");
        var file = Path.Combine(path, "history.sqlite");
        string note = "SELECT data FROM annotations WHERE id=?", info = "SELECT info FROM history WHERE id=?";
        var group = new ClipGroup("保密");
        var png = Pixels();
        Entry FileClip(string name) => new(Clip.FromFiles([name], "camera"),
            snapshots: [new FileSnapshot(0, name, png)]);
        long good, pinned, hidden, truncated, invalid, image, badFiles, files;
        using (var history = new History(path))
        {
            history.Save(new Preferences { Paused = true, Retention = 30 });
            history.SaveGroup(group);
            good = history.Add(Text("visible")).Id;
            pinned = history.Add(Text("pinned; keep bytes")).Id;
            history.SetMembership([good, pinned], "Pinned");
            history.SetOrder("Pinned", [pinned, good]);
            hidden = history.Add(Text("never expose in all"), group.Key).Id;
            history.Rename(hidden, "not in search");
            history.Remove([hidden], true);
            truncated = history.Add(Text("incomplete")).Id;
            invalid = history.Add(Text("timestamp")).Id;
            image = history.Add(new Entry(Clip.FromImage(png, "camera"), png)).Id;
            badFiles = history.Add(FileClip(@"C:\sample\bad.png")).Id;
            files = history.Add(FileClip(@"C:\sample\ok.png")).Id;
        }
        byte[] pinnedBytes, hiddenNote, imageBytes, fileBytes;
        byte[] damaged = [0x01, 0x00, 0xff, 0x33];
        using (var db = new Database(file))
        {
            pinnedBytes = FirstBlob(db, info, pinned);
            hiddenNote = FirstBlob(db, note, hidden);
            imageBytes = FirstBlob(db, "SELECT image FROM history WHERE id=?", image);
            fileBytes = FirstBlob(db, "SELECT data FROM file_images WHERE id=?", badFiles);
            db.Execute("UPDATE history SET info=? WHERE id=?", damaged, pinned);
            db.Execute("UPDATE annotations SET data=? WHERE id=?", damaged, hidden);
            db.Execute("UPDATE history SET info=?, copied=1 WHERE id=?", SealedFixture(1, 0, 0), truncated);
            db.Execute("UPDATE history SET copied=? WHERE id=?", long.MaxValue, invalid);
            db.Execute("UPDATE history SET image=NULL WHERE id=?", image);
            db.Execute("UPDATE file_images SET size=? WHERE id=?", long.MaxValue, badFiles);
        }
        using (var history = new History(path))
        {
            Check(history.Unavailable == 6 && history.Items.Select(c => c.Id).SequenceEqual([files, good]),
                "skip unreadable metadata, annotation, attachment and file catalog rows");
            Check(history.Settings.Paused && history.Settings.IsExcluded("KeePassXC"), "preserve capture policy");
            Fails<InvalidOperationException>(() => history.Get(hidden), "unreadable membership cannot expose a hidden clip");
            Fails<InvalidOperationException>(() => history.Delete(pinned), "stale delete cannot address an isolated item");
            Fails<InvalidOperationException>(() => history.GetSelection([good, truncated]), "selection fails as a unit");
            Check(history.GetSnapshot(history.Get(files).Item, 0).Bytes.SequenceEqual(png), "valid snapshot still lazy and readable");
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            var saved = ArchiveFile.Read(new MemoryStream(stream.ToArray()));
            Check(saved.Entries.Length == 2 && saved.Groups.Single(g => g.Key == "Pinned").Order.SequenceEqual([good]),
                "backup contains only accessible clips and valid ranks");
            history.RemovePins(history.Groups.Single(g => g.Key == "Pinned"), history.Items);
            Check(!history.Get(good).Item.Pinned, "remove visible pins");
            history.Clear();
            Check(history.Items.Length == 0 && history.Unavailable == 6, "clear keeps isolated rows");
            history.Add(Text("still writable"));
        }
        using (var db = new Database(file))
        {
            Check(FirstInteger(db, "SELECT count(*) FROM history") == 7 &&
                FirstInteger(db, "SELECT pinned FROM history WHERE id=?", pinned) == 1, "unpin, expiry and cleanup do not mutate missing rows");
            Check(FirstBlob(db, info, pinned).SequenceEqual(damaged) && FirstBlob(db, note, hidden).SequenceEqual(damaged) &&
                FirstBlob(db, "SELECT data FROM file_images WHERE id=?", badFiles).SequenceEqual(fileBytes),
                "all original bytes stay on disk");
            db.Execute("UPDATE history SET info=? WHERE id=?", pinnedBytes, pinned);
            db.Execute("UPDATE annotations SET data=? WHERE id=?", hiddenNote, hidden);
            db.Execute("UPDATE history SET image=? WHERE id=?", imageBytes, image);
            db.Execute("UPDATE file_images SET size=? WHERE id=?", png.Length, badFiles);
        }
        using (var history = new History(path))
        {
            Check(history.Items.Length == 5 && history.Unavailable == 2 && history.Get(hidden).Item.Hidden &&
                history.Get(hidden).Item.Title == "not in search", "restart retries repaired content with original visibility");
            Check(history.Get(pinned).Item.Pinned && !history.Groups.Single(g => g.Key == "Pinned").Removed,
                "repaired pin restores its tab");
            Check(history.Get(image).Image!.SequenceEqual(png) &&
                history.GetSnapshot(history.Get(badFiles).Item, 0).Bytes.SequenceEqual(png), "repaired attachments intact");
            history.Reset();
            Check(history.Items.Length == 0 && history.Unavailable == 0 && history.Settings.Paused, "explicit reset includes isolated clips");
        }
        using (var db = new Database(file))
            Check(FirstInteger(db, "SELECT count(*) FROM history") + FirstInteger(db, "SELECT count(*) FROM annotations") +
                FirstInteger(db, "SELECT count(*) FROM file_images") == 0, "explicit reset is complete");
        CheckRecoveryPolicy(Path.Combine(root, "policy"));
        CheckHistorySwitch(Path.Combine(root, "switch"));
    }

    private static void CheckRecoveryPolicy(string path)
    {
        string file = Path.Combine(path, "history.sqlite");
        long original;
        using (var history = new History(path))
        {
            original = history.Add(Text("again")).Id;
            history.Pin(original);
            history.SaveGroup(new ClipGroup("must decode"));
        }
        byte[] originalInfo;
        using (var db = new Database(file))
        {
            originalInfo = FirstBlob(db, "SELECT info FROM history");
            db.Execute("UPDATE history SET info=?", new byte[] { 0xf1 });
        }
        using (var history = new History(path))
        {
            Check(history.Items.Length == 0 && history.Unavailable == 1, "empty readable view with intact preferences");
            history.Add(Text("again"));
        }
        using (var db = new Database(file)) db.Execute("UPDATE history SET info=? WHERE id=?", originalInfo, original);
        using (var history = new History(path))
        {
            Check(history.Items.Single().Id == original && history.Add(Text("again")).Pinned && history.Unavailable == 1,
                "recovered duplicate cannot break deduplication or replace a protected item");
        }
        byte[] plan;
        using (var db = new Database(file))
        {
            plan = FirstBlob(db, "SELECT data FROM library");
            db.Execute("UPDATE library SET data=?", new byte[] { 0x45 });
        }
        Fails<CryptographicException>(() => new History(path).Dispose(), "group plan errors are not ignored");
        using (var db = new Database(file))
        {
            db.Execute("UPDATE library SET data=?", plan);
            db.Execute("UPDATE preferences SET data=?", new byte[] { 0xf3 });
        }
        Fails<CryptographicException>(() => new History(path).Dispose(), "capture exclusions are never silently reset");
        using (var db = new Database(file))
        {
            db.Execute("DELETE FROM preferences");
            db.Execute("UPDATE history SET info=?", new byte[] { 0xaa });
        }
        Fails<CryptographicException>(() => new History(path).Dispose(), "unknown legacy key cannot resume recording");
    }
}
