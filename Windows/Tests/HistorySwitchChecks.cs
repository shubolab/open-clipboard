using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static DamagedHistory ExpectDamage(string directory)
    {
        try { using var store = new History(directory); }
        catch (DamagedHistory failure) { return failure; }
        throw new Exception("Expected a recoverable database failure");
    }

    private static void CheckHistorySwitch(string path)
    {
        Directory.CreateDirectory(path);
        string original = Path.Combine(path, "history.sqlite");
        string pointer = Path.Combine(path, "active-history-name");
        foreach (int code in new[] { 11, 26, 267, 523, 779 })
            Check(new DatabaseFailure(Words.DbError, code).Damage, "SQLite primary or extended damage " + code);
        foreach (int code in new[] { 1, 5, 6, 7, 8, 10, 13, 14, 19, 261, 266, 1038 })
            Check(!new DatabaseFailure(Words.DbError, code).Damage, "not database corruption " + code);
        Check(HistoryLocation.Active(path).FilePath == original && !HistoryLocation.Active(path).Existing,
            "first install still uses default name");
        File.WriteAllBytes(original, []);
        Check(ExpectDamage(path).FilePath == original && new FileInfo(original).Length == 0, "never open an empty previous store as new");
        File.WriteAllBytes(original, Encoding.UTF8.GetBytes(new string('x', 1024)));
        foreach (var suffix in new[] { "-wal", "-journal", "-shm" })
            File.WriteAllText(original + suffix, "sidecar " + suffix);
        File.WriteAllText(Path.Combine(path, "leave me.txt"), "unrelated");
        using (File.Open(original, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { using var ignored = new History(path); throw new Exception("locked original reopened"); }
            catch (IOException ex) { Check(ex is not DamagedHistory, "sharing violations never offer recovery"); }
        }
        var stale = ExpectDamage(path);
        Check(Directory.GetFiles(path).Length == 5 && !File.Exists(pointer), "cancel needs no cleanup");
        File.AppendAllText(original + "-wal", "changed");
        Fails<IOException>(() => stale.StartFresh().Dispose(), "changed sidecar stops switch");
        Check(!File.Exists(pointer) && Directory.GetFiles(path).Length == 5, "stale decision leaves no files");
        var snapshot = Directory.GetFiles(path).ToDictionary(p => p, File.ReadAllBytes);
        void OriginalsIntact() => Check(snapshot.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)),
            "original data, sidecars and unrelated files unchanged");
        var failure = ExpectDamage(path);
        OriginalsIntact();
        string current;
        long id;
        using (var replacement = failure.StartFresh())
        {
            current = replacement.Inspect().Path!;
            Check(replacement.RecoveredDatabase && replacement.Items.Length == 0 && replacement.Unavailable == 0 &&
                replacement.Settings.Paused && !replacement.Settings.WelcomePending && replacement.Settings.IsExcluded("KeePassXC"),
                "new history starts paused before pointer publication");
            Check(File.ReadAllText(pointer) == Path.GetFileName(current) && current != original &&
                Path.GetDirectoryName(current) == path && HistoryLocation.Active(path).FilePath == current, "strict sibling pointer and inspect");
            var first = replacement.Add(Text("fresh history"));
            id = first.Id;
            Check(id > 1000000 && id < (1L << 53) && ClipLink.Parse(new ClipLink(id, false).Address)?.Id == id,
                "avoid previous links and keep JSON-safe numeric ids");
            Fails<InvalidOperationException>(() => replacement.Get(1), "prior numeric link cannot select new row");
            using var stream = new MemoryStream();
            replacement.WriteArchive(stream);
            var archive = ArchiveFile.Read(new MemoryStream(stream.ToArray()));
            Check(archive.Entries.Single().Item.Id == id, "archive retains new id range");
        }
        OriginalsIntact();
        Fails<IOException>(() => failure.StartFresh().Dispose(), "cannot reuse a prior confirmation");
        using (var reopened = new History(path))
        {
            Check(reopened.RecoveredDatabase && reopened.Get(id).Item.Text == "fresh history" &&
                reopened.Inspect().Path == current && reopened.Settings.Paused, "pointer and safe capture state persist");
            reopened.Reset();
            Check(reopened.Add(Text("after reset")).Id > id, "reset does not reuse stale links");
        }
        OriginalsIntact();
        File.WriteAllText(current, "bad replacement");
        var second = ExpectDamage(path);
        var priorPointer = File.ReadAllBytes(pointer);
        using (File.Open(pointer, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { using var ignored = second.StartFresh(); throw new Exception("locked pointer replaced"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Check(File.ReadAllBytes(pointer).SequenceEqual(priorPointer) && Directory.GetFiles(path).Length == 7,
                    "failed publication does not lose prior pointer or leave a temporary file");
            }
        }
        string newest;
        using (var fresh = second.StartFresh())
        {
            newest = fresh.Inspect().Path!;
            Check(newest != current && newest != original && fresh.Items.Length == 0 &&
                fresh.Settings.Paused && fresh.Add(Text("next")).Id != id, "repeated explicit switch");
        }
        Check(File.ReadAllText(current) == "bad replacement" && !Directory.GetFiles(path, "*.tmp").Any(), "retain previous database at each switch");
        OriginalsIntact();
        CheckInvalidHistoryPointers(path, newest, pointer);
        using (var db = new Database(newest)) db.Execute("DELETE FROM preferences");
        Fails<InvalidDataException>(() => new History(path).Dispose(), "missing privacy state on a replacement cannot resume capture");
        OriginalsIntact();
        string broken = Path.Combine(path, "sqlite");
        using (var db = new History(broken)) db.Add(Text("control"));
        string file = Path.Combine(broken, "history.sqlite");
        var bytes = File.ReadAllBytes(file);
        bytes[100] = 0xff; // corrupt B-tree page type, preserving the SQLite header
        File.WriteAllBytes(file, bytes);
        var damaged = ExpectDamage(broken);
        Check(damaged.InnerException is DatabaseFailure { Damage: true } && File.ReadAllBytes(file).SequenceEqual(bytes),
            "real SQLite damage reaches the same recovery flow");
    }

    private static void CheckInvalidHistoryPointers(string folder, string current, string pointer)
    {
        byte[] good = File.ReadAllBytes(pointer);
        var name = Path.GetFileName(current);
        foreach (string invalid in new[] { "", ".", "..", "../history.sqlite", name + "\n", "history.sqlite",
            new string('a', 81), "history-recovered-not-a-guid.sqlite", "history-recovered-" + Guid.NewGuid().ToString("D") + ".sqlite",
            @"C:\temp\" + name, name + ":stream", name.Replace('-', '/'), name.ToUpperInvariant() })
        {
            File.WriteAllBytes(pointer, Encoding.UTF8.GetBytes(invalid));
            Fails<InvalidDataException>(() => new History(folder).Dispose(), "reject invalid or missing pointer target");
        }
        File.WriteAllBytes(pointer, [0x81, 0xff, 0x00]);
        Fails<InvalidDataException>(() => new History(folder).Dispose(), "unsupported byte sequences");
        string subdirectory = "history-recovered-" + Guid.NewGuid().ToString("D") + ".sqlite";
        Directory.CreateDirectory(Path.Combine(folder, subdirectory));
        File.WriteAllBytes(pointer, Encoding.UTF8.GetBytes(subdirectory));
        Fails<InvalidDataException>(() => new History(folder).Dispose(), "reject directory target");
        File.WriteAllBytes(pointer, good);
        using var reopened = new History(folder);
        Check(reopened.Inspect().Path == current && reopened.Items.Single().Text == "next", "restored pointer opens exact database");
    }
}
