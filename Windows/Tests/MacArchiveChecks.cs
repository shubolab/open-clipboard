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
    private static string SwiftArchive(string temp, string name = "雾桥 #100%23.ocarchive")
    {
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, name);
        using var embedded = typeof(Program).Assembly.GetManifestResourceStream("main.ocarchive.gz")!;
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
    }
}
