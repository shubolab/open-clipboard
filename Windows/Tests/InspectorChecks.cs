using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private sealed class CancellingStream(CancellationTokenSource cancel) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            if (Length > 8192) cancel.Cancel();
        }
    }

    private static void CheckFormatPreview()
    {
        var unicode = new ClipFormat(13, "CF_UNICODETEXT");
        var longText = new string('里', 23999) + "🥝" + "suffix";
        var display = FormatPreview.Create(unicode, Encoding.Unicode.GetBytes(longText));
        Check(display.Text == new string('里', 23999) && display.Note != null, "split surrogate discarded");
        Check(display.Hex.Split('\n').Length == 256 && display.Hex.Contains("0FF0  "), "bounded hex has ASCII and offsets");
        var html = new ClipFormat(0xc000, "HTML Format");
        var utf8 = FormatPreview.Create(html, Encoding.UTF8.GetBytes(new string('a', 47999) + "文"));
        Check(utf8.Text == new string('a', 47999), "preview does not split a UTF-8 scalar");
        const string address = "https://example.org/notes?day=4#morning";
        var link = new ClipFormat(0xca12, "UniformResourceLocatorW");
        var linkAnsi = new ClipFormat(0xca13, "UniformResourceLocator");
        var uriList = new ClipFormat(0xca14, "text/uri-list");
        byte[] Url(string value) => Encoding.Unicode.GetBytes(value + "\0");
        Check(FormatPreview.Create(link, Url(address)).WebAddress == address &&
            FormatPreview.Create(linkAnsi, Encoding.Default.GetBytes(address)).WebAddress == address &&
            FormatPreview.Create(uriList, Encoding.UTF8.GetBytes(address + "\r\n")).WebAddress == address,
            "web actions are available on explicit URI formats");
        foreach (string invalid in new[] { "file:///E:/demo.txt", "openclipboard://demo/1", "javascript:alert(1)",
            "https://name@host.test/", "https://example.org/ profile", "https://example.org/\u202ecba",
            "http://host.test\0" + address, address + "\n" + address, address + " bad", "https://host.test/\ufffd" })
            Check(FormatPreview.Create(link, Url(invalid)).WebAddress == null, "no unsafe or ambiguous URL actions");
        Check(FormatPreview.Create(unicode, Url(address)).WebAddress == null &&
            FormatPreview.Create(link, Url(address), 99999).WebAddress == null &&
            FormatPreview.Create(uriList, Encoding.UTF8.GetBytes(address + "\r\n" + address)).WebAddress == null,
            "no link action on ordinary text, prefixes or multi-line URLs");
        var dropType = new ClipFormat(15, "CF_HDROP");
        string[] local = [@"C:\旅行笔记\航程.pdf", @"C:\旅行笔记\山谷.md"];
        byte[] dropData = SystemClipboard.NativeFormats(new Entry(Clip.FromFiles(local, "explorer")))[15];
        Check(FormatPreview.Create(dropType, dropData).FilePaths.SequenceEqual(local), "parse paths from native terminators");
        Check(FormatPreview.Create(dropType, dropData.Take(dropData.Length - 2).ToArray()).FilePaths.Length == 0 &&
            FormatPreview.Create(dropType, dropData, (ulong)dropData.Length + 1).FilePaths.Length == 0,
            "truncated path displays cannot trigger file actions");
        var binary = FormatPreview.Create(new ClipFormat(0xcc10, "example"), [0, 1, 32, 65, 255]);
        Check(binary.HexOnly && binary.Hex.StartsWith("0000  00 01 20 41 FF") && binary.Hex.EndsWith(".. A."), "binary representation");
        var pdf = new ClipFormat(0xc111, "Application/PDF");
        byte[] sample = SamplePdf();
        Check(pdf.Pdf && pdf.Category == "PDF" && pdf.Limit == PdfData.Limit &&
            PdfData.Names.All(name => new ClipFormat(0xc000, name).Pdf), "registered PDF formats only");
        Check(!new ClipFormat(8, "PDF").Pdf && !new ClipFormat(0xc001, "text/pdf").Pdf, "no PDF guessing");
        Check(FormatPreview.Create(pdf, sample) is { HexOnly: false, PdfBytes: not null, Picture: null },
            "materialize bytes without eagerly rendering");
        Check(FormatPreview.Create(pdf, [7, 8]).HexOnly && FormatPreview.Create(pdf, sample, PdfData.Limit + 1UL).HexOnly &&
            FormatPreview.Create(pdf, sample, (ulong)sample.Length + 1).HexOnly, "PDF format has a bounded fallback");
        var image = new ClipFormat(0xc000, "PNG");
        Check(FormatPreview.Create(image, [1, 2, 3]).HexOnly, "malformed image falls back to bytes");
        Check(FormatPreview.Create(image, Pixels(), FormatPreview.ImageLimit + 1UL).HexOnly, "large image prefix cannot be decoded");
        Check(FormatPreview.Create(new ClipFormat(15, "CF_HDROP"), new byte[60]).HexOnly, "invalid DROPFILES offset");
        Check(new uint[] { 2, 3, 9, 14, 0x80, 0x201, 0x310 }.All(id => !new ClipFormat(id, "object").Memory), "never lock GDI or private handles");
        Fails<InvalidDataException>(() => FormatPreview.Create(html, []), "empty data");
    }

    private static void CheckInspectorClipboard(IntPtr owner)
    {
        CheckPdfClipboard(owner);
        var prefs = new Preferences { Paused = true };
        var html = FormattedHtml("<strong>样例</strong>");
        var rich = Entry.FromText("样例", "Chrome", html, Encoding.ASCII.GetBytes(@"{\rtf1 sample}"));
        uint sequence = SystemClipboard.Write(owner, rich, SystemClipboard.Sequence);
        var index = SystemClipboard.Inspect(prefs);
        Check(index.Sequence == sequence && index.Source == Process.GetCurrentProcess().ProcessName &&
            index.Formats.Any(f => f.Name == "HTML Format"), "enumerate without changing content during manual inspection");
        FormatPreview Read(ClipboardIndex input, string name) =>
            SystemClipboard.InspectFormat(prefs, input, input.Formats.First(f => f.Name == name));
        Check(Read(index, "CF_UNICODETEXT").Text == "样例", "inspect Unicode without NUL padding");
        Check(Read(index, "HTML Format").Text?.Contains("<strong>样例</strong>") == true, "HTML is displayed as source");
        Check(Read(index, "Rich Text Format").Text == @"{\rtf1 sample}", "RTF as inert source");
        Check(sequence == SystemClipboard.Sequence, "inspecting multiple formats is read-only");
        var blocked = new Preferences { Exclusions = index.Source };
        Fails<InvalidOperationException>(() => SystemClipboard.Inspect(blocked), "excluded app");
        blocked = new Preferences { Rules = [new(ExclusionField.Format, Comparison.Exact, "HTML Format")] };
        Fails<InvalidOperationException>(() => SystemClipboard.Inspect(blocked), "excluded native type");
        blocked = new Preferences { Rules = [new(ExclusionField.Text, Comparison.Contains, "样例")] };
        Fails<InvalidOperationException>(() => SystemClipboard.InspectFormat(blocked, index, index.Formats.First(f => f.Id == 13)), "excluded preview text");
        Fails<OperationCanceledException>(() => SystemClipboard.InspectFormat(prefs, index, index.Formats[0], new CancellationToken(true)), "cancel a preview");
        Fails<InvalidOperationException>(() => SystemClipboard.InspectFormat(prefs, index, new ClipFormat(13, "CF_UNICODETEXT")), "format must belong to snapshot");

        var png = Pixels();
        SystemClipboard.Write(owner, new Entry(Clip.FromImage(png, "paint"), png), sequence);
        Fails<ClipboardChangedException>(() => Read(index, "CF_UNICODETEXT"), "old clipboard never previews a new item");
        var picture = SystemClipboard.Inspect(prefs);
        Check(Read(picture, "PNG").Picture?.PixelWidth == 2 && Read(picture, "CF_DIB").Picture?.PixelHeight == 1, "native PNG and DIB");
        var files = new Entry(Clip.FromFiles([@"C:\not a file\猫.txt", @"Z:\not-loaded.png"], "explorer"));
        SystemClipboard.Write(owner, files, SystemClipboard.Sequence);
        Check(Read(SystemClipboard.Inspect(prefs), "CF_HDROP").Text == files.Item.Text, "file paths without probing the filesystem");
        const string url = "https://example.org/open";
        uint urlType = SystemClipboard.RegisterClipboardFormat("UniformResourceLocatorW");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [urlType] = Encoding.Unicode.GetBytes(url + "\0") },
            SystemClipboard.Sequence);
        Check(Read(SystemClipboard.Inspect(prefs), "UniformResourceLocatorW").WebAddress == url, "native URL format");
        var pdfType = SystemClipboard.RegisterClipboardFormat("Portable Document Format");
        var pdf = SamplePdf();
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [pdfType] = pdf }, SystemClipboard.Sequence);
        var pdfSource = SystemClipboard.Inspect(prefs);
        Check(Read(pdfSource, "Portable Document Format").PdfBytes?.Take(pdf.Length).SequenceEqual(pdf) == true,
            "PDF native clipboard bytes");
        var privatePdf = new Preferences { Rules = [new(ExclusionField.Format, Comparison.Exact, "Portable Document Format")] };
        Fails<InvalidOperationException>(() => SystemClipboard.Inspect(privatePdf), "excluded PDF representation");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [pdfType] = new byte[PdfData.Limit + 1] }, SystemClipboard.Sequence);
        var oversized = Read(SystemClipboard.Inspect(prefs), "Portable Document Format");
        Check(oversized.HexOnly && oversized.Note?.Contains("16 MiB") == true && oversized.Hex.Split('\n').Length == 256,
            "oversized PDF read only hex prefix");
        uint svg = SystemClipboard.RegisterClipboardFormat(SvgDocument.Mime);
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [svg] = [.. VectorLake, 0] }, SystemClipboard.Sequence);
        var vectorIndex = SystemClipboard.Inspect(prefs);
        var vector = Read(vectorIndex, SvgDocument.Mime);
        Check(vector.Picture?.PixelWidth == 1600 && vector.Format.Image && vector.Format.Category == "SVG" &&
            vector.Note!.Contains("720 × 420") && !vector.HexOnly && vector.Hex.Contains("3C 73 76 67") &&
            vectorIndex.Sequence == SystemClipboard.Sequence, "native SVG inspection, trailing NUL, static picture and raw bytes");
        Fails<InvalidOperationException>(() => SystemClipboard.Inspect(new Preferences { Rules =
            [new(ExclusionField.Format, Comparison.Exact, "public.svg-image", pasteNowKind: "pasteboardType")] }),
            "honor portable SVG exclusion before inspecting");
        var capture = SystemClipboard.Read(vectorIndex.Sequence, new Preferences(), IntPtr.Zero).Entries.Single();
        Check(capture.Item.Vector && capture.Vector!.Original.SequenceEqual(VectorLake), "store SVG without native padding");
        Check(SystemClipboard.Read(vectorIndex.Sequence, new Preferences { Images = false }, IntPtr.Zero).Entries.Length == 0 &&
            SystemClipboard.Read(vectorIndex.Sequence, new Preferences { Rules =
                [new(ExclusionField.Format, Comparison.Exact, "public.svg-image", pasteNowKind: "pasteboardType")] },
                IntPtr.Zero).Entries.Length == 0, "SVG capture honors image switch and portable rules");
        var dual = SystemClipboard.Write(owner, capture, vectorIndex.Sequence);
        var dualIndex = SystemClipboard.Inspect(prefs);
        Check(dualIndex.Formats.Any(f => f.Vector) && dualIndex.Formats.Any(f => f.Name == "PNG") &&
            dualIndex.Formats.Any(f => f.Id == 8) && SystemClipboard.Read(dual, new(), IntPtr.Zero).Entries.Single().Item.Vector,
            "native clipboard carries vector plus raster with vector priority");
        var alternative = SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]>
        {
            [svg] = Encoding.UTF8.GetBytes("<svg><foreignObject/></svg>"),
            [SystemClipboard.RegisterClipboardFormat("PNG")] = png
        }, dual);
        Check(SystemClipboard.Read(alternative, new(), IntPtr.Zero).Entries.Single().Image!.Take(png.Length).SequenceEqual(png),
            "unsupported SVG does not suppress PNG");
        var dragSvg = new System.Windows.DataObject();
        dragSvg.SetData(SvgDocument.Mime, new MemoryStream(VectorLake), false);
        var dragVector = SystemClipboard.InspectDrop((System.Runtime.InteropServices.ComTypes.IDataObject)dragSvg);
        Check(dragVector.Read(dragVector.Formats.First(f => f.Vector)).Picture?.PixelHeight == 933, "dragged static SVG");
        var droppedSvg = SystemClipboard.ImportDrop((System.Runtime.InteropServices.ComTypes.IDataObject)dragSvg, "studio", new());
        Check(droppedSvg.Filter(new()).Entries.Single().Vector!.Original.SequenceEqual(VectorLake) &&
            droppedSvg.Filter(new() { Images = false }).Entries.Length == 0, "capture original-only SVG drag");
        var invalidVector = FormatPreview.Create(vector.Format, Encoding.UTF8.GetBytes("<svg><foreignObject/></svg>"));
        Check(invalidVector.HexOnly && invalidVector.Note!.Contains("静态"), "unsupported SVG offers only hex");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [svg] = new byte[SvgDocument.Limit + 4096] }, SystemClipboard.Sequence);
        var largeVector = Read(SystemClipboard.Inspect(prefs), SvgDocument.Mime);
        Check(largeVector.HexOnly && largeVector.Note!.Contains("512 KiB") && largeVector.Hex.Split('\n').Length == 256,
            "over-limit SVG only copied as a 4 KiB excerpt");
        var custom = SystemClipboard.RegisterClipboardFormat("Open Clipboard Example");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [custom] = new byte[8200] }, SystemClipboard.Sequence);
        var raw = Read(SystemClipboard.Inspect(prefs), "Open Clipboard Example");
        Check(raw.HexOnly && raw.Hex.Split('\n').Length == 256 && raw.Size >= 8200, "unknown format reads bounded prefix");
        CheckNativePropertyList(owner);
        Check(SystemClipboard.Describe(SystemClipboard.NativeFormats(rich)).Select(f => f.Name).SequenceEqual(
            new[] { "HTML Format", "Rich Text Format", "CF_UNICODETEXT" }), "record formats match native clipboard");
        var saved = new StoredFormats(rich);
        var before = SystemClipboard.Sequence;
        Check(saved.Read(saved.Formats[0]).Text?.StartsWith("Version:") == true, "stored original HTML header");
        using var output = new MemoryStream();
        saved.Export(output);
        var json = Encoding.UTF8.GetString(output.ToArray()).Replace("\\/", "/");
        Check(json.StartsWith("[{\"type\":\"HTML Format\",\"data\":\"") && json.Contains(Convert.ToBase64String(html)) &&
              json.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes("样例\0"))), "raw export includes native terminator and CF_HTML");
        Fails<OperationCanceledException>(() => saved.Export(Stream.Null, new CancellationToken(true)), "cancel raw export");
        for (int i = 0; i < 3; ++i)
        {
            string text = new string('语', 95000 + i) + " 🍑\r\n";
            var formats = new StoredFormats(Text(text));
            using var multi = new MemoryStream();
            formats.Export(multi);
            string value = Convert.ToBase64String(Encoding.Unicode.GetBytes(text + "\0"));
            Check(multi.CanWrite && Encoding.UTF8.GetString(multi.ToArray()).Replace("\\/", "/") ==
                "[{\"type\":\"CF_UNICODETEXT\",\"data\":\"" + value + "\"}]", "chunked Base64 including terminal padding " + i);
            Check(formats.SizeOf(formats.Formats.Single()) == (text.Length + 1) * 2, "display native byte count");
            using var abort = new CancellationTokenSource();
            using var partial = new CancellingStream(abort);
            Fails<OperationCanceledException>(() => formats.Export(partial, abort.Token), "abort a single large value in flight");
            Check(partial.Length is > 8192 and < 65536, "a cancelled stream writes at most one more block");
        }
        var drop = new System.Windows.DataObject();
        drop.SetText("拖入的段落 🟢");
        var dropped = SystemClipboard.InspectDrop((System.Runtime.InteropServices.ComTypes.IDataObject)drop);
        drop.SetText("后来的内容");
        Check(dropped.Read(dropped.Formats.First(f => f.Id == 13)).Text == "拖入的段落 🟢", "drag owns only bounded native bytes");
        var urlOffer = new System.Windows.DataObject();
        urlOffer.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes(url + "\0")), false);
        var urlDrop = SystemClipboard.InspectDrop((System.Runtime.InteropServices.ComTypes.IDataObject)urlOffer);
        Check(urlDrop.Read(urlDrop.Formats.First(f => f.Url)).WebAddress == url, "URI inspection by drag");
        var pdfOffer = new System.Windows.DataObject();
        pdfOffer.SetData("application/pdf", new MemoryStream(pdf), false);
        var pdfDrop = SystemClipboard.InspectDrop((System.Runtime.InteropServices.ComTypes.IDataObject)pdfOffer);
        Check(pdfDrop.Read(pdfDrop.Formats.First(f => f.Pdf)).PdfBytes?.Take(pdf.Length).SequenceEqual(pdf) == true,
            "drag reads PDF snapshot without associated paths");
        var paths = new System.Windows.DataObject();
        paths.SetFileDropList(new System.Collections.Specialized.StringCollection { @"C:\local.txt", @"D:\示例.png" });
        var fileDrop = SystemClipboard.InspectDrop((System.Runtime.InteropServices.ComTypes.IDataObject)paths);
        Check(fileDrop.Read(fileDrop.Formats.First(f => f.Id == 15)).Text == "C:\\local.txt\r\nD:\\示例.png", "drag reads paths without resolving");
        Check(before == SystemClipboard.Sequence, "inspecting dragged and stored data leaves clipboard unchanged");
    }
}
