using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    private static void CheckExportDrop(string path)
    {
        using var history = new History(path);
        var seq = SystemClipboard.Sequence;
        var first = history.Add(Text("OC-634"));
        var second = history.Add(Entry.FromText("标题", "Edge", FormattedHtml("<i>标题</i>"), null));
        var file = history.Add(new Entry(Clip.FromFiles([@"C:\a.txt", @"D:\图.png"], "explorer")));
        var more = history.Add(new Entry(Clip.FromFiles([@"C:\b.txt"], "explorer")));
        var png = Pixels();
        var photo = history.Add(new Entry(Clip.FromImage(png, "paint"), png));
        bool current = true;
        int reads = 0;
        DragData Payload(Clip[] selected, bool plain = false) => DragData.Prepare(history, selected, plain, () => current,
            (clip, part, page) => { ++reads; return DragData.ReadAttachment(history, clip, part, page); });
        FORMATETC Request(string name, int index, TYMED medium = TYMED.TYMED_HGLOBAL) => new()
        {
            cfFormat = unchecked((short)SystemClipboard.RegisterClipboardFormat(name)), dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = index, tymed = medium
        };
        using var rich = Payload([first, second]);
        bool allowed = false;
        var source = new NativeDrag.Source(() => current, value => allowed = value);
        var oleObject = Marshal.GetComInterfaceForObject(rich, typeof(IDataObject));
        var oleSource = Marshal.GetComInterfaceForObject(source, typeof(NativeDrag.IDropSource));
        try { Check(oleObject != IntPtr.Zero && oleSource != IntPtr.Zero, "native OLE drop interfaces exposed"); }
        finally { Marshal.Release(oleObject); Marshal.Release(oleSource); }
        Check(source.QueryContinueDrag(false, 1) == 0 && source.QueryContinueDrag(false, 0) == 0x40100 &&
            source.QueryContinueDrag(true, 1) == 0x40101 && source.QueryContinueDrag(false, 3) == 0x40101,
            "left button release, Escape and right button cancel");
        Check(source.GiveFeedback(2) == 0x40102 && !allowed && source.GiveFeedback(1) == 0x40102 && allowed,
            "OLE cursor feedback only accepts copy");
        Check(SystemClipboard.CanImportDrop(rich), "outgoing Unicode and HTML readable by drop target");
        var incoming = SystemClipboard.ImportDrop(rich, "test", new Preferences());
        Check(incoming.Text == "OC-634\r\n标题" && incoming.Rtf != null &&
            StyledText.Read(incoming.Filter(new()).Entries.Single()).Pieces.Last().Style.Italic, "merged rich drag includes styled text");
        var ready = new TaskCompletionSource<DragData>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var early = DragData.PendingText(ready.Task, () => current))
        {
            var dragSource = new NativeDrag.Source(() => !early.Invalidated && current, value => allowed = value);
            Check(!ready.Task.IsCompleted && dragSource.QueryContinueDrag(false, 1) == 0 &&
                dragSource.QueryContinueDrag(false, 0) == 0x40100, "enter drag loop and observe release before rich read completes");
            var payload = Payload([first, second]);
            var send = Task.Run(async () => { await Task.Delay(30); ready.SetResult(payload); });
            var text = SystemClipboard.ImportDrop(early, "test", new Preferences());
            send.GetAwaiter().GetResult();
            Check(text.Text == incoming.Text && text.Rtf!.SequenceEqual(incoming.Rtf!) && text.Html!.SequenceEqual(incoming.Html!) &&
                early.Delivered && !early.Invalidated, "delayed output includes both verified formats without losing the drop");
        }
        var unicodeRequest = new FORMATETC { cfFormat = 13, dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        var stalled = new TaskCompletionSource<DragData>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var timedOut = DragData.PendingText(stalled.Task, () => current, 1))
        {
            Check(timedOut.QueryGetData(ref unicodeRequest) != 0 && timedOut.Invalidated, "do not hang OLE on a stalled read");
            stalled.SetResult(Payload([second]));
            Fails<COMException>(() => timedOut.GetData(ref unicodeRequest, out _), "timeout never accepts late results");
        }
        using (var broken = DragData.PendingText(Task.FromException<DragData>(new IOException()), () => true))
            Check(broken.QueryGetData(ref unicodeRequest) != 0 && broken.Invalidated &&
                !SystemClipboard.CanImportDrop(broken), "failed rich preparation never advertises a subset");
        int calls = 0;
        using (var stale = DragData.PendingText(Task.FromResult(Payload([second])), () => ++calls == 1))
            Check(stale.QueryGetData(ref unicodeRequest) != 0 && stale.Invalidated && calls == 2, "check selection again after waiting");
        var cancelled = new TaskCompletionSource<DragData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var abandoned = DragData.PendingText(cancelled.Task, () => current);
        abandoned.Dispose();
        cancelled.SetException(new IOException());
        Check(abandoned.QueryGetData(ref unicodeRequest) != 0 && !abandoned.Delivered, "abandoned request cannot serve a later drop");
        using var plain = Payload([second, first], true);
        var simple = SystemClipboard.ImportDrop(plain, "test", new Preferences());
        Check(simple.Text == "标题\r\nOC-634" && simple.Html == null && simple.Rtf == null, "explicitly plain drag in supplied order");
        var bookmarks = history.Add(LinkFixture(GroupLabels, DescribedAnchors));
        using var linkDrag = Payload([first, bookmarks], true);
        var linkText = SystemClipboard.ImportDrop(linkDrag, "test", new Preferences());
        Check(linkText.Text == "OC-634\r\n" + DescribedGroup && linkText.Html == null && linkText.Rtf == null,
            "dragging grouped links as plain text keeps every destination");
        byte[] NoImageRead(Clip _, DragPart __, int ___) => throw new Exception("early database read");
        using var immediate = DragData.FromSnapshot([first, second], true, () => true, NoImageRead);
        Check(SystemClipboard.ImportDrop(immediate, "test", new Preferences()).Text == "OC-634\r\n标题",
            "plain snapshot drags before worker read");
        var large = history.Add(Text(new string('剪', Clip.MaxText)));
        using (var transfer = Payload([large, bookmarks, first], true))
        {
            var wide = SystemClipboard.ImportDrop(transfer, "test", new()).Filter(new()).Entries.Single();
            Check(wide.Item.LongText && wide.Item.Text == large.Text + "\r\n" + DescribedGroup + "\r\n" + first.Text,
                "read large Unicode OLE data without treating it as a formatted draft");
            var unicode = new FORMATETC { cfFormat = 13, dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
            transfer.GetData(ref unicode, out var full);
            try
            {
                var expected = large.Text + "\r\n" + DescribedGroup + "\r\n" + first.Text + "\0";
                Check(Encoding.Unicode.GetString(ReadGlobal(full.unionmember, 2 * expected.Length)) == expected,
                    "large OLE Unicode text includes ordered destinations, CRLF and terminator");
            }
            finally { ReleaseStgMedium(ref full); }
        }
        using var initial = DragData.FromSnapshot([photo], false, () => true, NoImageRead);
        Check(SystemClipboard.CanImportDrop(initial), "native image drag starts without decoding");
        Fails<InvalidOperationException>(() => DragData.FromSnapshot([second], false, () => true, NoImageRead),
            "missing rich attachment can't silently lose style");
        using var paths = Payload([more, file]);
        Check(SystemClipboard.ImportDrop(paths, "test", new Preferences()).Paths.SequenceEqual(new[] { @"C:\b.txt", @"C:\a.txt", @"D:\图.png" }),
            "flatten grouped file drag without accessing files");
        Check(!DragData.Supports([first, file]) && !DragData.Supports([photo, file]) && !DragData.Supports([]), "no partial mixed drag");
        Fails<InvalidOperationException>(() => Payload([first, first]), "reject repeated ids");
        var format = Request("Preferred DropEffect", -1);
        paths.GetData(ref format, out var memory);
        try { Check(ReadGlobal(memory.unionmember, 4).SequenceEqual(BitConverter.GetBytes(1)), "copy is preferred"); }
        finally { ReleaseStgMedium(ref memory); }

        using var image = Payload([photo]);
        var descriptor = Request("FileGroupDescriptorW", -1);
        var stream = Request("FileContents", 0, TYMED.TYMED_ISTREAM);
        Check(image.QueryGetData(ref stream) == 0 && reads == 0, "advertising images does not fetch image bytes");
        image.GetData(ref descriptor, out var meta);
        try
        {
            byte[] bytes = ReadGlobal(meta.unionmember, 596);
            Check(BitConverter.ToInt32(bytes, 0) == 1 && BitConverter.ToInt32(bytes, 4 + 68) == png.Length &&
                Encoding.Unicode.GetString(bytes, 4 + 72, 520).TrimEnd('\0').EndsWith(".png") && reads == 0,
                "Unicode shell descriptor contains size and virtual filename only");
        }
        finally { ReleaseStgMedium(ref meta); }
        image.GetData(ref stream, out var content);
        try
        {
            var reader = (IStream)Marshal.GetObjectForIUnknown(content.unionmember);
            try
            {
                byte[] data = new byte[png.Length];
                reader.Read(data, data.Length, IntPtr.Zero);
                Check(data.SequenceEqual(png) && reads == 1, "requested file contents stream is lossless");
            }
            finally { Marshal.ReleaseComObject(reader); }
        }
        finally { ReleaseStgMedium(ref content); }
        Check(SystemClipboard.ImportDrop(image, "test", new Preferences()).Bitmap!.Take(png.Length).SequenceEqual(png),
            "image target can request direct PNG");
        var draggedMime = Request("image/png", -1);
        var draggedV5 = new FORMATETC { cfFormat = 17, lindex = -1, tymed = TYMED.TYMED_HGLOBAL, dwAspect = DVASPECT.DVASPECT_CONTENT };
        Check(image.QueryGetData(ref draggedMime) == 0 && image.QueryGetData(ref draggedV5) == 0, "MIME and DIBV5 drag formats");
        var transparent = AlphaSample();
        var layer = history.Add(new Entry(Clip.FromImage(transparent, "editor"), transparent));
        using var alpha = Payload([layer]);
        alpha.GetData(ref draggedV5, out var alphaBytes);
        try
        {
            var packed = ReadGlobal(alphaBytes.unionmember, 124 + 24);
            Check(AlphaMatches(Pictures.Decode(Pictures.DibToPng(packed))), "OLE alpha channel and row order");
        }
        finally { ReleaseStgMedium(ref alphaBytes); }
        var oversized = Request("FileContents", 2);
        Check(image.QueryGetData(ref oversized) != 0, "invalid image index");
        var badMedium = Request("FileGroupDescriptorW", -1, TYMED.TYMED_ISTORAGE);
        Check(image.QueryGetData(ref badMedium) != 0, "invalid storage request");
        var iter = image.EnumFormatEtc(DATADIR.DATADIR_GET);
        var one = new FORMATETC[1];
        int[] fetched = [0];
        Check(iter.Next(1, one, fetched) == 0 && fetched[0] == 1 && one[0].cfFormat == descriptor.cfFormat, "format enumeration starts with descriptor");
        iter.Clone(out var clone);
        Check(iter.Skip(100) == 1 && clone.Next(1, one, fetched) == 0 && one[0].cfFormat == stream.cfFormat && iter.Reset() == 0,
            "independent native format enumerators");
        var png2 = Pictures.AsPng(new System.Windows.Media.Imaging.TransformedBitmap(Pictures.Decode(png), new System.Windows.Media.ScaleTransform(2, 2)));
        var picture2 = history.Add(new Entry(Clip.FromImage(png2, "paint"), png2));
        using var pair = Payload([picture2, photo]);
        var raw = Request("PNG", -1);
        var which = Request("FileContents", 1);
        Check(pair.QueryGetData(ref raw) != 0 && pair.QueryGetData(ref which) == 0, "multiple images never expose a partial PNG");
        pair.GetData(ref which, out var fileBytes);
        try { Check(ReadGlobal(fileBytes.unionmember, png.Length).SequenceEqual(png), "indexed file bytes in display order"); }
        finally { ReleaseStgMedium(ref fileBytes); }
        var vector = history.Add(VectorImage.Capture(VectorLake, "ink", "SVG"));
        using var drawing = Payload([vector]);
        var svg = Request(SvgDocument.Mime, -1);
        Check(drawing.QueryGetData(ref svg) == 0 && drawing.QueryGetData(ref raw) == 0, "drag SVG with PNG fallback");
        drawing.GetData(ref descriptor, out var svgDescriptor);
        try
        {
            var header = ReadGlobal(svgDescriptor.unionmember, 596);
            Check(BitConverter.ToInt32(header, 4 + 68) == VectorLake.Length &&
                Encoding.Unicode.GetString(header, 4 + 72, 520).TrimEnd('\0').EndsWith(".svg"), "describe exact SVG bytes");
        }
        finally { ReleaseStgMedium(ref svgDescriptor); }
        foreach (var query in new[] { svg, Request("SVG", -1), Request("FileContents", 0), raw })
        {
            var requested = query;
            drawing.GetData(ref requested, out var svgBytes);
            try
            {
                var expected = query.cfFormat == raw.cfFormat ? history.Get(vector.Id).Image! : VectorLake;
                Check(ReadGlobal(svgBytes.unionmember, expected.Length).SequenceEqual(expected), "preserve each vector drag representation");
            }
            finally { ReleaseStgMedium(ref svgBytes); }
        }
        Check(SystemClipboard.ImportDrop(drawing, "test", new Preferences()).Filter(new()).Entries.Single().Item.Vector,
            "drag target retains SVG when raster fallback available");
        var pdf = SamplePdf();
        var document = history.Add(Entry.FromPdf(pdf, "reader", PdfData.Apple));
        int initialReads = reads;
        using var native = Payload([document], true);
        var adobe = Request(PdfData.Apple, -1);
        var mime = Request(PdfData.Mime, -1);
        var standard = Request(PdfData.Native, -1);
        Check(native.QueryGetData(ref adobe) == 0 && native.QueryGetData(ref mime) == 0 &&
            native.QueryGetData(ref standard) == 0 && native.QueryGetData(ref raw) != 0 && reads == initialReads,
            "drag PDF as original, interoperable aliases, and virtual file without eagerly loading");
        using var mixed = Payload([photo, document]);
        mixed.GetData(ref descriptor, out var names);
        try
        {
            var files = ReadGlobal(names.unionmember, 4 + 2 * 592);
            Check(BitConverter.ToInt32(files, 0) == 2 && BitConverter.ToInt32(files, 4 + 592 + 68) == pdf.Length &&
                Encoding.Unicode.GetString(files, 4 + 72, 520).TrimEnd('\0').EndsWith("-01.png") &&
                Encoding.Unicode.GetString(files, 4 + 592 + 72, 520).TrimEnd('\0').EndsWith("-02.pdf") &&
                reads == initialReads && mixed.QueryGetData(ref raw) != 0 && mixed.QueryGetData(ref mime) != 0,
                "ordered mixed virtual filenames and lengths, no misleading single formats");
        }
        finally { ReleaseStgMedium(ref names); }
        mixed.GetData(ref which, out var original);
        try { Check(ReadGlobal(original.unionmember, pdf.Length).SequenceEqual(pdf), "drag original PDF after image"); }
        finally { ReleaseStgMedium(ref original); }
        Fails<InvalidOperationException>(() => DragData.ReadAttachment(history, document, DragPart.Dib), "PDF cannot masquerade as DIB");
        var group = history.Add(ImageGroup.Create([transparent, png, transparent], "album"));
        int previousReads = reads;
        using var grouped = Payload([group, photo, document]);
        grouped.GetData(ref descriptor, out var filesGroup);
        try
        {
            var files = ReadGlobal(filesGroup.unionmember, 4 + 5 * 592);
            Check(BitConverter.ToInt32(files, 0) == 5 && reads == previousReads &&
                BitConverter.ToInt32(files, 4 + 68) == transparent.Length &&
                BitConverter.ToInt32(files, 4 + 592 + 68) == png.Length &&
                BitConverter.ToInt32(files, 4 + 4 * 592 + 68) == pdf.Length,
                "group sizes before any attachment reads");
        }
        finally { ReleaseStgMedium(ref filesGroup); }
        grouped.GetData(ref which, out var middle);
        try { Check(ReadGlobal(middle.unionmember, png.Length).SequenceEqual(png) && reads == previousReads + 1,
            "middle of group by virtual file index"); }
        finally { ReleaseStgMedium(ref middle); }
        using var singleGroup = Payload([group]);
        Check(singleGroup.QueryGetData(ref raw) != 0, "a single group cannot be mistaken for a single PNG");
        history.EditImage(group.Id, group.Digest, png, 0);
        Fails<COMException>(() => grouped.GetData(ref which, out _), "edit to a different frame invalidates pending request");
        history.Delete(document.Id);
        Fails<COMException>(() => native.GetData(ref adobe, out _), "removed PDF invalidates single representation");
        history.Delete(photo.Id);
        Fails<COMException>(() => pair.GetData(ref which, out _), "removed image invalidates pending transfer");
        current = false;
        Check(source.QueryContinueDrag(false, 0) == 0x40101, "stale selection cancels on release");
        Fails<COMException>(() => rich.GetData(ref format, out _), "pending stale text invalidated");
        Check(rich.Invalidated && pair.Invalidated && SystemClipboard.Sequence == seq, "never replace clipboard to serve drag request");
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);

    private static byte[] ReadGlobal(IntPtr handle, int length)
    {
        IntPtr data = GlobalLock(handle);
        if (data == IntPtr.Zero) throw new InvalidDataException();
        try { var bytes = new byte[length]; Marshal.Copy(data, bytes, 0, length); return bytes; }
        finally { GlobalUnlock(handle); }
    }
}
