using System;
using System.IO;
using System.Linq;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static string[] FileSeries(int count, int units)
    {
        int content = units - 2 * (count - 1);
        return Enumerable.Range(0, count).Select(i =>
        {
            string name = $@"C:\山海\旅程-{i + 1:D5}-";
            return name.PadRight(content / count + (i < content % count ? 1 : 0) - 4, '图') + ".png";
        }).ToArray();
    }

    private static void CheckLargeFiles(string root)
    {
        const int count = 10000, limit = 2097152;
        var paths = FileSeries(count, limit);
        var capture = new CaptureInput("explorer", ["CF_HDROP"]) { Paths = paths };
        var settings = new Preferences { SplitFiles = false };
        var group = capture.Filter(settings).Entries.Single().Item;
        Check(group.FileCount == count && group.Cost == 4194304 && capture.Size == group.Cost &&
            group.Paths.SequenceEqual(paths), "ten thousand paths including CRLF at exact 4 MiB limit");
        var drop = SystemClipboard.FileList(paths);
        Check(SystemClipboard.UnpackPaths([.. drop, 0, 216]).SequenceEqual(paths),
            "decode large native drop ignoring invalid padding after double terminator");
        Check(new TargetList(group, ["山海", "旅程-10000"]).Best == count - 1, "match last of ten thousand in source order");
        Check(DragData.Supports([group]) && !DragData.Supports([group, Clip.FromFiles([paths[0]], "")]),
            "drag counts files within a record before preparing native formats");
        var more = paths.Concat([paths[0]]).ToArray();
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(SystemClipboard.FileList(more)), "reject 10001 even with duplicates");
        Fails<InvalidDataException>(() => Clip.FromFiles(more, ""), "group limit before concatenation");
        capture.Paths = more;
        Check(!capture.Filter(settings).Entries.Any(), "count overflow never saved as a partial group");
        var over = FileSeries(count, limit + 1);
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(SystemClipboard.FileList(over)), "reject extra UTF-16 unit");
        capture.Paths = over;
        Check(!capture.Filter(new()).Entries.Any(), "size overflow before splitting files");
        Fails<InvalidDataException>(() => Clip.FromFiles(over, ""), "count separators against size");
        var malformed = SystemClipboard.FileList([@"C:\a.txt"]);
        malformed[26] = 0;
        malformed[27] = 216;
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(malformed), "reject malformed path inside bounds");

        var png = Pixels();
        using (var db = new History(root))
        {
            var stored = db.Add(new Entry(group, snapshots: [new FileSnapshot(count - 1, paths.Last(), png)]));
            Check(stored.FileImages.Single().Index == count - 1, "sparse snapshot at final index");
        }
        using (var db = new History(root))
        {
            var stored = db.Items.Single();
            Check(stored.FileCount == count && db.GetSnapshot(stored, count - 1).Bytes.SequenceEqual(png),
                "reopen database with late encrypted snapshot");
            using var stream = new MemoryStream();
            db.WriteArchive(stream);
            stream.Position = 0;
            var archive = ArchiveFile.Read(stream).Entries.Single();
            Check(archive.Item.Paths.SequenceEqual(paths) && archive.Snapshots.Single().Slot.Index == count - 1 &&
                archive.Snapshots.Single().Bytes.SequenceEqual(png), "large encrypted archive keeps every path and its slot");
            var selected = db.GetSelection([stored.Id], true);
            Check(SystemClipboard.UnpackPaths(SystemClipboard.NativeFormats(selected, true)[15]).SequenceEqual(paths),
                "plain modifier still produces a complete shell list");
            var extra = db.Add(new Entry(Clip.FromFiles([paths[0]], "other")));
            Fails<InvalidOperationException>(() => db.GetSelection([stored.Id, extra.Id]), "cannot copy a partial batch");
        }

        using var split = new History(Path.Combine(root, "split"));
        split.Save(new Preferences { Limit = 1000, Rules = [new(ExclusionField.FileName, Comparison.Contains, "00601-")] });
        capture.Paths = FileSeries(1025, 80000);
        var filtered = capture.Filter(split.Settings);
        Check(filtered.Skipped == 1 && filtered.Entries.Length == 1024, "per-file exclusions beyond the former ceiling");
        Fails<InvalidOperationException>(() => split.Accept(filtered), "enforce ordinary history capacity before batch insert");
        Check(split.Items.Length == 0, "oversized split leaves history unchanged");
        var pinned = split.Accept(filtered, "Pinned");
        Check(pinned.Length == 1024 && pinned.All(c => c.Pinned) && pinned.SequenceEqual(split.Items), "manual pin bypasses only ordinary quota");
        split.Rename(pinned.Last().Id, "旅程终点");
        var reversed = split.Accept(new CaptureResult("", [], filtered.Entries.Reverse().ToArray()));
        Check(reversed.Select(c => c.Id).SequenceEqual(pinned.Reverse().Select(c => c.Id)) &&
            reversed[0].Title == "旅程终点" && reversed.All(c => c.Pinned) && split.Items.Length == pinned.Length,
            "indexed re-copy preserves IDs, titles, pinning and incoming order");
        var all = split.GetSelection(reversed.Select(c => c.Id).ToArray());
        Check(all.Item.Paths.SequenceEqual(reversed.Select(c => c.Text)), "large split reassembles in visible order");
        var block = Clip.FromFiles(FileSeries(1000, limit), "explorer");
        var blocks = Enumerable.Range(1, 9).Select(i => block.With(id: i)).ToArray();
        Check(Clip.FileSelection(blocks.Take(2).ToArray()).FileCount == 2000 && !DragData.Supports(blocks),
            "allow larger transient output up to the 32 MiB selection cap");
        Fails<InvalidOperationException>(() => Clip.FileSelection(blocks), "reject oversize selection before joining");
    }
}
