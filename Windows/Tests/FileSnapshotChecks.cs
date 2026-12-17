using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSnapshots(string root)
    {
        Directory.CreateDirectory(root);
        var image = Pixels();
        string FileOf(string name, byte[] raw)
        {
            var filename = Path.Combine(root, name);
            File.WriteAllBytes(filename, raw);
            return filename;
        }
        var one = FileOf("第一张.PNG", image);
        var two = FileOf("第二张.png", image);
        var note = FileOf("备忘录.txt", Encoding.UTF8.GetBytes("Hello, world!"));
        var prefs = new Preferences { SplitFiles = false };
        CaptureResult Read(params string[] paths) => FileCapture.AddSnapshots(
            new CaptureInput("explorer", ["CF_HDROP"]) { Paths = paths }.Filter(prefs), prefs);
        Check(!prefs.FileImages && Read(one).Entries.Single().Snapshots.Length == 0, "fresh profiles keep paths only");
        prefs.FileImages = true;
        using (var me = Process.GetCurrentProcess())
            Check(!FileCapture.Explorer((uint)me.Id) && !FileCapture.Explorer(0), "require the genuine Explorer binary");
        prefs.Images = false;
        Check(Read(one).Entries.Single().Snapshots.Length == 0, "no file snapshots when images are off");
        prefs.Images = true;
        prefs.Files = false;
        Check(Read(one).Entries.Length == 0, "no snapshots when files are off");
        prefs.Files = true;
        var other = new CaptureInput("other", []) { Paths = [one] }.Filter(prefs);
        Check(FileCapture.AddSnapshots(other, prefs) == other, "no third-party reads");
        prefs.Rules = [new Exclusion(ExclusionField.FileName, Comparison.Exact, "第一张.PNG", "omit")];
        Check(Read(one, note, two).Entries.Length == 0, "excluded merged batch is never opened");
        prefs.SplitFiles = true;
        var filtered = Read(one, note, two);
        Check(filtered.Skipped == 1 && filtered.Match == prefs.Rules[0].Id && filtered.Entries.Length == 2 &&
            filtered.Entries[0].Snapshots.Length == 0 && filtered.Entries[1].Snapshots.Single().Slot.Index == 0,
            "only accepted split files can get images");
        prefs.Rules = [];
        foreach (var pair in new (string suffix, BitmapEncoder encoder)[]
            { (".jpeg", new JpegBitmapEncoder()), (".bmp", new BmpBitmapEncoder()), (".gif", new GifBitmapEncoder()) })
        {
            pair.encoder.Frames.Add(BitmapFrame.Create(Pictures.Decode(image)));
            using var data = new MemoryStream();
            pair.encoder.Save(data);
            var file = FileOf("图" + pair.suffix, data.ToArray());
            Check(Read(file).Entries[0].Snapshots.Single().Bytes.SequenceEqual(data.ToArray()), "keep raw " + pair.suffix);
        }
        var bad = Read(@"\\example.invalid\path\file.png", @"C:\A\..\B.png", one + ".gone.png",
            FileOf("bad.gif", image), FileOf("bad.jpg", [1, 2]), FileOf("bad.png", [137,80,78,71,13,10,26,10]),
            FileOf("bad.svg", image), FileOf("big.png", new byte[FileSnapshot.MaxImage + 1]));
        Check(bad.Entries.Length == 8 && bad.Entries.All(e => e.Item.FileImages.Length == 0), "opaque paths on failure");
        var full = new byte[FileSnapshot.MaxImage];
        image.CopyTo(full, 0);
        var left = FileOf("A.png", full);
        var right = FileOf("B.png", full);
        var bounded = Read(left, right, one);
        Check(bounded.Entries.Length == 3 && bounded.Entries.Sum(e => e.Item.SnapshotBytes) == FileSnapshot.MaxBatch &&
            bounded.Entries[2].Snapshots.Length == 0, "shared 8 MiB budget even when split");
        prefs.ItemMiB = 4;
        Check(Read(left, one).Entries.Select(e => e.Snapshots.Length).SequenceEqual([0, 1]), "allowance includes paths, skip big and retain small");
        prefs.ItemMiB = 16;
        prefs.SplitFiles = false;
        var merged = Read(one, note, two);
        var entry = merged.Entries.Single();
        Check(entry.Snapshots.Select(s => s.Slot.Index).SequenceEqual([0, 2]) &&
            entry.Item.TotalBytes == entry.Item.Cost + image.Length * 2, "sparse slots count exact raw size");
        Fails<InvalidDataException>(() => new Entry(entry.Item, snapshots: entry.Snapshots.Reverse().ToArray()), "incorrect slot order");
        Fails<InvalidDataException>(() => new Entry(entry.Item, snapshots: [entry.Snapshots[0], entry.Snapshots[0]]), "duplicate slot");
        Fails<InvalidDataException>(() => new Entry(Clip.FromText("x", ""), snapshots: entry.Snapshots), "text cannot hold file slots");
        Fails<InvalidDataException>(() => new FileSnapshot(0, one, new byte[FileSnapshot.MaxImage + 1]), "image cap");
        File.Delete(one);
        File.Delete(two);

        var path = Path.Combine(root, "library");
        string database = Path.Combine(path, "history.sqlite");
        int Rows()
        {
            using var store = new Database(database);
            using var rows = store.Prepare("SELECT COUNT(*) FROM file_images");
            return rows.Read() ? (int)rows.Number(0) : -1;
        }
        byte[] Backup(History history)
        {
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            return stream.ToArray();
        }
        long id;
        using (var history = new History(path))
        {
            history.Save(prefs);
            UseClassicGroupRules(history);
            history.Add(Text("separate note"));
            Check(Backup(history)[6] == 1, "continue writing legacy backups without snapshots");
            var clip = history.Accept(merged).Single();
            id = clip.Id;
            history.Rename(id, "本地照片");
            history.Pin(id);
            history.Used(id);
            Check(history.Get(id).Snapshots.Length == 0 && history.GetSelection([id]).Snapshots.Length == 0 &&
                history.GetSnapshot(clip, 2).Bytes.SequenceEqual(image), "native copy is lazy, metadata changes preserve images");
            Fails<InvalidDataException>(() => history.GetSnapshot(clip, 1), "slot without a snapshot");
            Fails<OperationCanceledException>(() => history.GetSnapshot(clip, 0, new CancellationToken(true)), "cancelled read");
        }
        var disk = File.ReadAllBytes(database);
        var latin = Encoding.GetEncoding(28591);
        Check(!latin.GetString(disk).Contains(latin.GetString(image)) && !latin.GetString(disk).Contains(latin.GetString(Encoding.UTF8.GetBytes(one))),
            "no clear photo or path in storage");
        Check(Rows() == 2, "one row per saved file");
        using var reopened = new History(path);
        var current = reopened.Items.Single(c => c.Id == id);
        Check(reopened.Settings.FileImages && current.FileImages.Length == 2 && reopened.GetSnapshot(current, 0).Bytes.SequenceEqual(image),
            "only sparse metadata loaded on reopen");
        var plain = reopened.Add(new Entry(Clip.FromFiles(current.Paths, "drag")));
        Check(plain.Id == id && plain.FileImages.Length == 2 && plain.Title == "本地照片", "path-only recopy preserves available capture");
        var latest = reopened.Accept(merged).Single();
        Fails<InvalidOperationException>(() => reopened.GetSnapshot(plain, 0), "earlier preview cannot read a replacement snapshot");
        var backup = Backup(reopened);
        Check(backup[6] == 2 && !latin.GetString(backup).Contains(latin.GetString(image)), "encrypted v2 archive");
        var legacy = backup.ToArray();
        legacy[6] = 1;
        Fails<InvalidDataException>(() => ArchiveFile.Read(new MemoryStream(legacy)), "protected archive version");
        var archive = ArchiveFile.Read(new MemoryStream(backup));
        Check(archive.Entries.Single(e => e.Item.Id == id).Snapshots.Length == 2, "v2 file indices decoded offline");
        using (var sink = new History(Path.Combine(root, "restored")))
        {
            var local = sink.Add(new Entry(Clip.FromFiles(current.Paths, "existing")));
            sink.Rename(local.Id, "保留标题");
            Check(sink.ImportArchive(archive).Merged == 1, "merge file with new local id");
            var saved = sink.Items.Single(c => c.Id == local.Id);
            Check(local.Id != id && saved.Title == "保留标题" && saved.Pinned &&
                sink.GetSnapshot(saved, 2).Bytes.SequenceEqual(image) && !sink.Settings.FileImages, "slot rebound without enabling capture");
            sink.Reset();
            sink.ImportArchive(archive);
            Check(sink.GetFull(sink.Items.Single(c => c.Kind == Kind.Files)).Snapshots.Length == 2, "fresh insert and load");
        }
        var removed = reopened.Delete(id);
        Check(removed.Snapshots.Length == 2 && Rows() == 0, "delete cascades into file table");
        reopened.Restore(removed);
        Check(Rows() == 2 && reopened.GetSnapshot(reopened.Items.Single(c => c.Id == id), 0).Bytes.SequenceEqual(image),
            "undo restores encrypted file images");
        using (var store = new Database(database))
            store.Execute("UPDATE file_images SET data=(SELECT data FROM file_images WHERE slot=0) WHERE slot=2");
        var restored = reopened.Items.Single(c => c.Id == id);
        Check(reopened.GetSnapshot(restored, 0).Bytes.SequenceEqual(image) && reopened.Get(id).Item.Paths.Length == 3,
            "an unrelated damaged slot cannot prevent preview or paste");
        Fails<CryptographicException>(() => reopened.GetSnapshot(restored, 2), "encrypted slot identity");
        Fails<CryptographicException>(() => Backup(reopened), "a backup cannot silently omit a damaged slot");
        var damaged = reopened.Delete(id);
        Check(damaged.Snapshots.Length == 1 && Rows() == 0, "damaged slot cannot prevent deletion");
        reopened.Restore(damaged);
        Check(Rows() == 1, "undo after corruption preserves all readable images");
        reopened.Reset();
        Check(Rows() == 0, "reset eliminates snapshots");
        prefs.SplitFiles = true;
        reopened.Save(prefs);
        var split = reopened.Accept(filtered);
        Check(split.Length == 2 && reopened.GetSnapshot(split[1], 0).Bytes.SequenceEqual(image), "split insertion retains raw bytes");
        reopened.Clear();
        Check(Rows() == 0, "history cleanup eliminates unpinned images");
    }
}
