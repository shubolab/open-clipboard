using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTiffFiles(string root)
    {
        Directory.CreateDirectory(root);
        string FileOf(string name, byte[] data)
        {
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, data);
            return path;
        }
        var data = EncodedRaster(RasterKind.Tiff);
        var original = data.ToArray();
        Check(TiffPages.Count(data) == 2, "count TIFF pages without decoding");
        var first = ArtworkProcess.ReadPage(data, 0, default, true).GetAwaiter().GetResult();
        var second = ArtworkProcess.ReadPage(data, 1, default, true).GetAwaiter().GetResult();
        Check(first.Pages == 2 && first.Picture.IsFrozen && first.Picture.PixelWidth == 2 &&
            second.Pages == 2 && second.Picture.PixelWidth == 6 && data.SequenceEqual(original),
            "render one TIFF page per process without changing the input");
        Fails<InvalidDataException>(() => ArtworkProcess.ReadPage(data, 2, default, true).GetAwaiter().GetResult(),
            "reject stale TIFF page");
        Fails<OperationCanceledException>(() => ArtworkProcess.ReadPage(data, 0, new(true), true).GetAwaiter().GetResult(),
            "do not launch cancelled TIFF page");
        var broken = data.ToArray();
        int page = BitConverter.ToInt32(data, 4);
        int end = page + 2 + BitConverter.ToUInt16(data, page) * 12;
        BitConverter.GetBytes(page).CopyTo(broken, end);
        Fails<InvalidDataException>(() => TiffPages.Count(broken), "cyclic page chain");
        BitConverter.GetBytes(int.MaxValue).CopyTo(broken, end);
        Fails<InvalidDataException>(() => TiffPages.Count(broken), "out-of-range page");
        Check(FormatPreview.Create(new(6, "CF_TIFF"), broken).HexOnly, "invalid chain still allows inspection of bytes");
        Fails<InvalidDataException>(() => TiffPages.Count(data.Take(9).ToArray()), "truncated directory");
        byte[] big = [77,77,0,42,0,0,0,8, 0,1, .. new byte[12], 0,0,0,26, 0,1, .. new byte[12], 0,0,0,0];
        Check(TiffPages.Count(big) == 2 && TiffPages.SelectInWorker(big, 1) == 2 && big[7] == 26 &&
            TiffPages.Count(big) == 1, "big-endian page chain");
        var bounded = new byte[8 + 18 * (TiffPages.MaxPages + 1)];
        Array.Copy(data, bounded, 4);
        bounded[4] = 8;
        for (int i = 8; i < bounded.Length; i += 18)
        {
            bounded[i] = 1;
            if (i + 18 < bounded.Length) BitConverter.GetBytes(i + 18).CopyTo(bounded, i + 14);
        }
        Fails<InvalidDataException>(() => TiffPages.Count(bounded), "too many pages");
        var icon = IconBytes(Pixels(), AlphaSample());
        string tiff = FileOf("两页文档.TiF", data);
        string rotated = FileOf("竖排.tiff", EncodedRaster(RasterKind.Tiff, 6));
        string ico = FileOf("程序图标.ICO", icon);
        string jpeg = FileOf("相机.jpeg", EncodedRaster(RasterKind.Jpeg, 8));
        Check(FilePreview.Read(tiff, default) is { Tiff.Length: 2, Image: null }, "load page directory without reading pixels");
        Check(FilePreview.Read(rotated, default) is { Image.PixelHeight: 2, Description: "TIFF  ·  1 × 2" } &&
            FilePreview.Read(jpeg, default) is { Image.PixelWidth: 1, Description: "JPEG  ·  1 × 2" },
            "file dimensions and preview respect EXIF orientation");
        Check(AlphaMatches(FilePreview.Read(ico, default).Image!), "ICO file uses largest frame");
        var p = new Preferences { SplitFiles = false, FileImages = true };
        Entry Capture() => FileCapture.AddSnapshots(
            new CaptureInput("explorer", ["CF_HDROP"]) { Paths = [tiff, rotated, ico] }.Filter(p), p).Entries.Single();
        foreach (string type in new[] { "public.tiff", Raster.IconType, "public.image" })
        {
            p.Rules = [new(ExclusionField.Format, Comparison.Exact, type, pasteNowKind: "pasteboardType")];
            var filtered = Capture();
            Check(filtered.Item.FileCount == 3 && filtered.Snapshots.Length ==
                (type == "public.image" ? 0 : type == Raster.IconType ? 2 : 1), "exclude optional snapshots only " + type);
        }
        p.Rules = [];
        var entry = Capture();
        Check(entry.Snapshots.Length == 3 && entry.Snapshots[0].Bytes.SequenceEqual(data) &&
            entry.Snapshots[2].Bytes.SequenceEqual(icon), "complete source files are retained");
        using var history = new History(Path.Combine(root, "source"));
        var files = history.Add(entry);
        var live = history.Add(new Entry(Clip.FromFiles([rotated, ico], "explorer")));
        var images = FilePictures.Read(history, [live], false, default)[live];
        Check(images[0].Item.Height == 2 && AlphaMatches(Pictures.Decode(images[1].Image!)), "embed upright TIFF and largest ICO");
        Fails<InvalidOperationException>(() => FilePictures.Read(history, [files], false, default), "never silently embed only the first page");
        File.Delete(tiff);
        File.Delete(ico);
        Fails<InvalidOperationException>(() => FilePictures.Read(history, [files], true, default), "same page rule for snapshots");
        using var backup = new MemoryStream();
        history.WriteArchive(backup);
        var bytes = backup.ToArray();
        Check(bytes[6] == 8, "TIFF/ICO snapshot archives signal the minimum reader");
        using var restored = new History(Path.Combine(root, "target"));
        restored.ImportArchive(ArchiveFile.Read(new MemoryStream(bytes)));
        var group = restored.Items.Single(c => c.FileCount == 3);
        var one = restored.GetSnapshot(group, 0);
        var two = restored.GetSnapshot(group, 2);
        Exports.SaveSnapshot(one, tiff, false);
        Exports.SaveSnapshot(two, ico, false);
        Check(one.Format == "TIFF" && two.Extension == ".ico" &&
            File.ReadAllBytes(tiff).SequenceEqual(data) && File.ReadAllBytes(ico).SequenceEqual(icon),
            "recover all pages and sizes, not just preview pixels");
        bytes[6] = 7;
        Fails<InvalidDataException>(() => ArchiveFile.Read(new MemoryStream(bytes)), "reject downgraded version");
    }
}
