using System;
using System.IO;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckImageSet(string folder)
    {
        Directory.CreateDirectory(folder);
        using var history = History.Demo([]);
        var left = Pixels();
        var right = Pictures.AsPng(SampleBitmap());
        var a = history.Add(new Entry(Clip.FromImage(left, "snip"), left));
        var b = history.Add(new Entry(Clip.FromImage(right, "paint"), right));
        var sorted = new[] { b, a };
        Entry Load(Clip c) => history.Get(c.Id);
        bool Current() => history.ImagesUnchanged(sorted);
        string Save() => ImageSetExport.Save(folder, sorted, Load, Current, default);
        string[] Contents() => Directory.GetFileSystemEntries(folder).OrderBy(x => x).ToArray();
        string original = Save();
        Check(Path.GetFileName(original) == "剪贴板图片" && Directory.GetFiles(original).Length == 2, "new folder for a set");
        Check(File.ReadAllBytes(Path.Combine(original, "001.png")).SequenceEqual(right) &&
            File.ReadAllBytes(Path.Combine(original, "002.png")).SequenceEqual(left), "display order and original bytes");
        Check(ImageSetExport.Number(0, 999) == "001.png" && ImageSetExport.Number(0, 1000) == "0001.png" &&
            ImageSetExport.Number(9999, 10000) == "10000.png", "fixed-width lexical numbering");

        string conflict = original + " (2)";
        File.WriteAllText(conflict, "keep");
        sorted = [a, b];
        var next = Save();
        Check(next == original + " (3)" && File.ReadAllText(conflict) == "keep" &&
            File.ReadAllBytes(Path.Combine(next, "001.png")).SequenceEqual(left) &&
            File.ReadAllBytes(Path.Combine(original, "001.png")).SequenceEqual(right), "skip existing files and directories");
        var before = Contents();
        Fails<InvalidOperationException>(() => ImageSetExport.Save(folder, [a, a], Load, Current, default), "unique selection");
        Fails<InvalidOperationException>(() => ImageSetExport.Save(folder, [b, Text("file").Item], Load, Current, default), "mixed selection");
        Fails<DirectoryNotFoundException>(() => ImageSetExport.Save(Path.Combine(folder, "missing"), sorted, Load, Current, default),
            "do not recreate a missing parent");
        Fails<IOException>(() => ImageSetExport.Save(folder, sorted,
            c => c == b ? throw new IOException() : Load(c), Current, default), "abort on unreadable second attachment");
        var corrupt = right.ToArray();
        corrupt[corrupt.Length / 2] ^= 1;
        Fails<InvalidDataException>(() => ImageSetExport.Save(folder, sorted,
            c => c == b ? new Entry(b, corrupt) : Load(c), Current, default), "equal-size payload mismatch");
        Fails<InvalidDataException>(() => ImageSetExport.Save(folder, sorted, _ => Load(a), Current, default), "wrong attachment");
        using var source = new CancellationTokenSource();
        Fails<OperationCanceledException>(() => ImageSetExport.Save(folder, sorted,
            c => { if (c == b) source.Cancel(); return Load(c); }, Current, source.Token), "cancel after writing first image");
        using var late = new CancellationTokenSource();
        Fails<OperationCanceledException>(() => ImageSetExport.Save(folder, sorted, Load,
            () => { late.Cancel(); return Current(); }, late.Token), "cancel before rename");
        history.Rename(a.Id, "title only");
        Check(Current(), "non-content edits do not invalidate images");
        Fails<InvalidOperationException>(() => ImageSetExport.Save(folder, sorted, c =>
        {
            if (c == b) history.Delete(a.Id);
            return Load(c);
        }, Current, default), "deletion after reading first image");
        Check(Contents().SequenceEqual(before), "no incomplete outputs or staging directories after failure or cancellation");
    }
}
