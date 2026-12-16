using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFilePictures(IntPtr owner)
    {
        using var history = History.Demo([]);
        string root = Path.Combine(Path.GetTempPath(), "OpenClipboard.Pictures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string FileOf(string name, byte[] data)
            {
                string path = Path.Combine(root, name);
                File.WriteAllBytes(path, data);
                return path;
            }
            byte[] alpha = AlphaSample();
            string first = FileOf("曾经是透明图.PNG", Pixels());
            string second = FileOf("当前有方向.jpeg", EncodedRaster(RasterKind.Jpeg, 6));
            string third = Path.Combine(root, "文件已移走.png");
            string gone = Path.Combine(root, "missing.png");
            var group = history.Add(new Entry(Clip.FromFiles([first, third], "explorer"),
                snapshots: [new FileSnapshot(0, first, alpha), new FileSnapshot(1, third, Pixels())]));
            var single = history.Add(new Entry(Clip.FromFiles([first], "explorer"), snapshots: [new FileSnapshot(0, first, alpha)]));
            var partial = history.Add(new Entry(Clip.FromFiles([first, gone], "explorer"),
                snapshots: [new FileSnapshot(0, first, alpha)]));
            var files = history.Add(new Entry(Clip.FromFiles([first, second, first], "explorer")));
            var title = history.Add(Entry.FromText("标题 📎", "Edge", FormattedHtml("<i>标题 📎</i>"), null));
            var native = history.Add(new Entry(Clip.FromImage(alpha, "Snip"), alpha));

            Check(FilePictures.Supports([group, native, title], true) && !FilePictures.Supports([partial, title], true) &&
                FilePictures.Supports([partial, title], false), "file menu uses metadata without probing for existence");
            foreach (string path in new[] { @"\\server.invalid\image.png", @"C:\a.png:zone", @"C:\a\..\b.png", @"C:\folder\link.lnk", @"C:\book.pdf" })
                Check(!FilePictures.Supports([Clip.FromFiles([path], "Explorer")], false), "no file conversion for " + path);
            Check(!FilePictures.Supports([Clip.FromFiles(Enumerable.Repeat(first, 65).ToArray(), "explorer")], false),
                "preflight picture count before expanding files");
            void Send(long[] ids, OutputFormat? format, bool plain = false, bool cancel = false) =>
                SystemClipboard.WriteSelection(owner, history, ids, SystemClipboard.Sequence, plain, false, () => cancel, default, format);

            const OutputFormat saved = OutputFormat.SnapshotPictures, current = OutputFormat.FilePictures;
            Send([group.Id], null);
            Check(Clipboard.GetFileDropList().Cast<string>().SequenceEqual([first, third]) && !Clipboard.ContainsImage(),
                "no implicit I/O, even with all snapshots present");
            Send([group.Id], OutputFormat.Paths);
            Check(Clipboard.GetText() == first + "\r\n" + third, "explicit paths survive missing files");
            uint seq = SystemClipboard.Sequence;
            Fails<InvalidOperationException>(() => Send([partial.Id], saved), "never mix saved and current files");
            Fails<InvalidOperationException>(() => Send([title.Id, group.Id], current), "one missing file cancels the document");
            Fails<InvalidOperationException>(() => Send([native.Id, title.Id], current), "explicit command requires files");
            Fails<OperationCanceledException>(() => Send([files.Id], current, cancel: true), "interrupted multi-image file");
            Fails<OperationCanceledException>(() => FilePictures.Read(history, [files], false, new(true)), "cancel before disk access");
            foreach (var path in new[]
            {
                FileOf("movie.gif", EncodedRaster(RasterKind.Gif)), FileOf("wrong.jpg", alpha),
                FileOf("bad.png", [137, 80, 78, 71, 13, 10, 26, 10]), FileOf("big.png", new byte[FilePictures.MaxFile + 1])
            })
            {
                var bad = history.Add(new Entry(Clip.FromFiles([first, path], "explorer")));
                Fails<InvalidOperationException>(() => Send([title.Id, bad.Id], current), "reject malformed, animated or oversized image");
            }
            Check(SystemClipboard.Sequence == seq && Clipboard.GetText() == first + "\r\n" + third, "failed file batches leave clipboard untouched");
            Send([single.Id], current);
            Check(Clipboard.GetImage().PixelWidth == 2 && !Clipboard.ContainsFileDropList(), "single file pastes as bitmap");
            Send([single.Id], saved);
            Check(Clipboard.GetImage().PixelWidth == 3, "snapshot wins only on explicit request");
            var state = history.Items;
            string Expected(string images) => "[图片 3 × 2]\r\n标题 📎\r\n" + images;
            foreach (bool plain in new[] { false, true })
            {
                Send([native.Id, title.Id, group.Id], saved, plain);
                string html = Clipboard.GetText(TextDataFormat.Html);
                Check(Clipboard.GetText() == Expected("[图片 3 × 2]\r\n[图片 2 × 1]") &&
                    html.Split(["data:image/png;base64,"], StringSplitOptions.None).Length == 4 &&
                    html.Contains("font-style:italic") != plain && !html.Contains(root), "saved files, styles and native pixels in order");
                Send([native.Id, title.Id], null, plain);
                Check(Clipboard.GetText() == "[图片 3 × 2]\r\n标题 📎" &&
                    Clipboard.GetText(TextDataFormat.Html).Contains("font-style:italic") != plain, "plain preference affects text only");
            }
            Send([native.Id, title.Id, files.Id], current);
            Check(Clipboard.GetText() == Expected("[图片 2 × 1]\r\n[图片 1 × 2]\r\n[图片 2 × 1]") &&
                history.Items.SequenceEqual(state), "orientation, duplicates and preserved history");
            var wide = new TransformedBitmap(Pictures.Decode(alpha), new ScaleTransform(800, 800));
            var large = history.Add(new Entry(Clip.FromFiles([FileOf("取样.png", Pictures.AsPng(wide))], "explorer")));
            Send([large.Id], current);
            Check(Clipboard.GetImage().PixelWidth == 1600 && Math.Abs(Clipboard.GetImage().PixelHeight - 1067) <= 1,
                "longest edge is 1600 without stretching");
            var svgPath = FileOf("晚霞.svg", VectorLake);
            var vector = history.Add(new Entry(Clip.FromFiles([svgPath], "explorer"), snapshots: [new FileSnapshot(0, svgPath, VectorLake)]));
            Send([vector.Id], current);
            Check(Clipboard.GetImage().PixelWidth == 1600 && Clipboard.GetImage().PixelHeight == 933 &&
                !Clipboard.ContainsFileDropList(), "SVG file pastes as rendered pixels");
            File.Delete(svgPath);
            var snapshotSequence = SystemClipboard.Sequence;
            Fails<InvalidOperationException>(() => Send([vector.Id], current), "current SVG requires current file");
            Check(snapshotSequence == SystemClipboard.Sequence, "missing files never replace the clipboard");
            Send([vector.Id], saved);
            Check(Clipboard.GetImage().PixelWidth == 1600, "explicit missing SVG snapshot paste");
            Send([title.Id, vector.Id], saved);
            var mixed = Clipboard.GetText(TextDataFormat.Html);
            Check(mixed.Contains("data:image/png;base64,") && !mixed.Contains("<svg") && !mixed.Contains("image/svg+xml") && !mixed.Contains(root),
                "no source code or file paths in rich SVG result");
            Clipboard.Clear();
        }
        finally { Directory.Delete(root, true); }
    }
}
