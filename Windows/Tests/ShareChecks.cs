using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Exercise actual Windows DataPackage consumers without invoking the
    // picker, selecting a recipient, writing to the clipboard or sending data.
    private static void CheckShare(string root)
    {
        Directory.CreateDirectory(root);
        using var history = new History(Path.Combine(root, "cache"));
        int reads = 0, backups = 0;
        Task<Entry> Load(Clip clip) { ++reads; return Task.FromResult(history.Get(clip.Id)); }
        Task<FileSnapshot> Recover(Clip clip, int i) { ++backups; return Task.FromResult(history.GetSnapshot(clip, i)); }
        DataPackage Package(Clip[] clips, bool link = false, CancellationToken token = default) =>
            Task.Run(() => SharePackage.Build(clips, link, true, Load, Recover, token)).GetAwaiter().GetResult();
        T Wait<T>(Task<T> work)
        {
            if (Task.WhenAny(work, Task.Delay(10000)).GetAwaiter().GetResult() != work)
                throw new TimeoutException("Reading local Windows share package");
            return work.GetAwaiter().GetResult();
        }
        var text = history.Add(Text("山海 · alpha"));
        var address = history.Add(Text("https://example.org/notes"));
        var plain = Package([text, address]);
        var plainView = plain.GetView();
        Check(plain.RequestedOperation == DataPackageOperation.Copy &&
            Wait(plainView.GetTextAsync().AsTask()) == text.Text + "\r\n" + address.Text &&
            !plainView.Contains(StandardDataFormats.WebLink), "share complete ordered text");
        var uri = Package([address]).GetView();
        Check(Wait(uri.GetWebLinkAsync().AsTask()).AbsoluteUri == address.Text &&
            Wait(uri.GetTextAsync().AsTask()) == address.Text, "share URL and plain fallback");
        var pair = history.Add(Text(address.Text + "\r\nhttps://example.org/album"));
        var multiple = Package([pair]).GetView();
        Check(Wait(multiple.GetTextAsync().AsTask()) == pair.Text && !multiple.Contains(StandardDataFormats.WebLink),
            "no truncation of multiple URLs");
        var bookmarks = history.Add(LinkFixture(GroupLabels, DescribedAnchors));
        var sharedGroup = Package([text, bookmarks]).GetView();
        Check(Wait(sharedGroup.GetTextAsync().AsTask()) == text.Text + "\r\n" + DescribedGroup &&
            !sharedGroup.Contains(StandardDataFormats.WebLink), "sharing preserves every group caption, description and URL");
        var longNote = Text(new string('水', Clip.MaxText)).Item;
        var many = Package([longNote, bookmarks, text]).GetView();
        Check(Wait(many.GetTextAsync().AsTask()) == longNote.Text + "\r\n" + DescribedGroup + "\r\n" + text.Text,
            "WinRT text package above single capture length includes bookmark details");
        Fails<InvalidOperationException>(() => Package(Enumerable.Repeat(longNote, 22).ToArray()), "share rejects over 32 MiB UTF-8");
        var reference = Package([text], true).GetView();
        var appUri = Wait(reference.GetApplicationLinkAsync().AsTask()).AbsoluteUri;
        Check(appUri == "openclipboard://demo/" + text.Id &&
            Wait(reference.GetTextAsync().AsTask()) == appUri && !reference.Properties.Title.Contains("alpha"),
            "local record link contains no record data");
        Check(reads == 0 && backups == 0, "text and link metadata need no attachments");

        var png = AlphaSample();
        var image = history.Add(new Entry(Clip.FromImage(png, "paint"), png));
        var pdf = SamplePdf();
        var document = history.Add(Entry.FromPdf(pdf, "reader", PdfData.Mime));
        var original = Path.Combine(root, "湖面.png");
        var note = Path.Combine(root, "手记.txt");
        File.WriteAllBytes(original, png);
        File.WriteAllText(note, "QA only");
        var paths = history.Add(new Entry(Clip.FromFiles([note, original], "explorer"),
            snapshots: [new FileSnapshot(1, original, png)]));
        var live = Wait(Package([paths]).GetView().GetStorageItemsAsync().AsTask());
        Check(live.Select(f => f.Path).SequenceEqual(new[] { note, original }) && backups == 0 && reads == 0,
            "prefer original files without opening saved images");
        File.Delete(original);
        var list = Wait(Package([paths, document, image]).GetView().GetStorageItemsAsync().AsTask());
        Check(list.Count == 4 && list[0].Path == note && list[1].Name == "湖面.png" &&
            list[2].Name.EndsWith(".pdf") && list[3].Name.EndsWith(".png") && reads == 2 && backups == 1,
            "ordered streamed fallback, PDF and image");
        for (int i = 1; i < list.Count; ++i)
        {
            var file = (StorageFile)list[i];
            using var input = Wait(file.OpenStreamForReadAsync());
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            Check(buffer.ToArray().SequenceEqual(i == 2 ? pdf : png), "shared stream preserves bytes " + i);
        }
        var bitmap = Package([image]).GetView();
        var picture = Wait(bitmap.GetBitmapAsync().AsTask());
        using var stream = Wait(picture.OpenReadAsync().AsTask());
        using var data = new MemoryStream();
        stream.AsStreamForRead().CopyTo(data);
        Check(data.ToArray().SequenceEqual(png), "standalone image offers original PNG as bitmap");
        using var again = Wait(picture.OpenReadAsync().AsTask());
        Check((int)again.Size == png.Length && again.Position == 0, "multiple consumers open independent image streams");
        Fails<InvalidOperationException>(() => Package(Enumerable.Repeat(paths, 257).ToArray()), "enforce file count before I/O");
        Fails<InvalidOperationException>(() => Package([document, image], link: true), "entry link restricted to a single ID");
        var remote = Clip.FromFiles([@"\\server\private\photo.png"], "explorer");
        Fails<InvalidDataException>(() => Package([remote]), "never probe a remote file to share");
        var bytes = new byte[3 * 1024 * 1024];
        pdf.CopyTo(bytes, 0);
        for (int i = pdf.Length; i < bytes.Length; ++i) bytes[i] = 32;
        var large = Entry.FromPdf(bytes, "reader", PdfData.Native).Item;
        int before = reads;
        Fails<InvalidOperationException>(() => Package(Enumerable.Repeat(large, 11).ToArray()), "generated attachments limited to 32 MiB");
        Check(reads == before, "preflight failed without loading attachments");
        File.Delete(note);
        Fails<InvalidOperationException>(() => Package([paths]), "missing file aborts whole share");
        Fails<InvalidOperationException>(() => Package([text, image]), "do not share partial selection");
        Fails<OperationCanceledException>(() => Package([image], token: new CancellationToken(true)), "cancel before read");
        Check(!SharePackage.Supports([]), "nothing selected");

        var vector = history.Add(VectorImage.Capture(VectorLake, "ink", SvgDocument.Mime));
        var shared = Package([vector]).GetView();
        var svg = (StorageFile)Wait(shared.GetStorageItemsAsync().AsTask()).Single();
        using var svgInput = Wait(svg.OpenStreamForReadAsync());
        using var svgOutput = new MemoryStream();
        svgInput.CopyTo(svgOutput);
        Check(svg.Name.EndsWith(".svg") && svgOutput.ToArray().SequenceEqual(VectorLake), "share original SVG file");
        var fallback = Wait(shared.GetBitmapAsync().AsTask());
        using var preview = Wait(fallback.OpenReadAsync().AsTask());
        using var previewData = new MemoryStream();
        preview.AsStreamForRead().CopyTo(previewData);
        Check(previewData.ToArray().SequenceEqual(history.Get(vector.Id).Image!), "bitmap-only share targets receive PNG");
        var group = history.Add(ImageGroup.Create([png, Pixels(), png], "paint"));
        var grouped = Package([group]).GetView();
        var members = Wait(grouped.GetStorageItemsAsync().AsTask());
        Check(members.Count == 3 && !grouped.Contains(StandardDataFormats.Bitmap), "group shares all images as files");
        for (int n = 0; n < members.Count; ++n)
        {
            using var bytesIn = Wait(((StorageFile)members[n]).OpenStreamForReadAsync());
            using var bytesOut = new MemoryStream();
            bytesIn.CopyTo(bytesOut);
            Check(bytesOut.ToArray().SequenceEqual(n == 1 ? Pixels() : png), "share group in page order " + n);
        }

        var report = new DiagnosticLog().Take();
        string path = Path.Combine(root, "private-test-name.txt");
        report.Export(path, false);
        var pack = Task.Run(() => SharePackage.Report(report, path, default)).GetAwaiter().GetResult();
        byte[] changed = File.ReadAllBytes(path);
        changed[0] ^= 1;
        File.WriteAllBytes(path, changed);
        Fails<InvalidDataException>(() => report.Verified(path), "same size changed report rejected");
        File.Delete(path);
        Fails<IOException>(() => report.Verified(path), "removed report rejected");
        var fileReport = (StorageFile)Wait(pack.GetView().GetStorageItemsAsync().AsTask()).Single();
        using var streamReport = Wait(fileReport.OpenStreamForReadAsync());
        using var reading = new StreamReader(streamReport);
        Check(fileReport.Name == "Open Clipboard - 诊断报告.txt" && reading.ReadToEnd() == report.Text,
            "diagnostic attachment retains only the verified snapshot and omits chosen file name");
    }
}
