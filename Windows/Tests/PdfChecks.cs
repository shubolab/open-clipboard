using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Small, synthetic and deterministic. Opposite page orientations and
    // distinct artwork make regressions in page selection obvious.
    internal static byte[] SamplePdf()
    {
        const string cover = "0.09 0.11 0.22 rg 0 0 600 375 re f\n" +
            "0.98 0.73 0.42 rg 460 280 m 460 331 382 331 382 280 c 382 228 460 228 460 280 c f\n" +
            "0.29 0.34 0.71 rg 0 25 m 275 222 l 415 107 l 541 209 l 600 152 l 600 0 l 0 0 l f\n" +
            "0.44 0.75 0.77 rg 0 5 m 94 129 l 262 33 l 350 94 l 479 32 l 600 145 l 600 0 l 0 0 l f\n" +
            "1 1 1 rg BT /F1 11 Tf 40 323 Td (FIELD NOTES    /    01) Tj ET\n" +
            "BT /F1 35 Tf 38 269 Td (Alpine light) Tj ET\n";
        const string detail = "0.96 0.94 0.88 rg 0 0 375 600 re f\n" +
            "0.12 0.19 0.28 rg BT /F1 11 Tf 38 548 Td (FIELD NOTES    /    02) Tj ET\n" +
            "BT /F1 33 Tf 36 487 Td (Tidal charts) Tj ET\n" +
            "0.1 0.23 0.32 rg 38 62 299 390 re f\n" +
            "0.25 0.73 0.71 RG 5 w 38 312 m 122 202 228 390 337 270 c S\n" +
            "0.58 0.77 0.97 RG 38 251 m 122 141 228 329 337 209 c S\n" +
            "0.98 0.73 0.42 RG 38 190 m 122 80 228 268 337 148 c S\n";
        string Page(int width, int height, int contents) =>
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /Font << /F1 7 0 R >> >> /Contents {contents} 0 R >>";
        string Stream(string data) => $"<< /Length {data.Length} >>\nstream\n{data}endstream";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>",
            Page(600, 375, 5), Page(375, 600, 6), Stream(cover), Stream(detail),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"
        ];
        var doc = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (string obj in objects)
        {
            offsets.Add(doc.Length);
            doc.Append($"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }
        int start = doc.Length;
        doc.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) doc.Append($"{offset:0000000000} 00000 n \n");
        doc.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(doc.ToString());
    }

    private static void CheckPdfRendering()
    {
        var bytes = SamplePdf();
        PdfFrame Render(byte[] data, int page, CancellationToken token = default) =>
            PdfRenderer.Render(data, page, token).GetAwaiter().GetResult();
        Fails<InvalidDataException>(() => Render([1, 2, 3], 0), "reject invalid document signature");
        Fails<InvalidDataException>(() => Render(new byte[PdfRenderer.Limit + 1], 0), "preview document size limit");
        Fails<OperationCanceledException>(() => Render(bytes, 0, new CancellationToken(true)), "cancel before launch");
        foreach (uint dpi in new uint[] { 96, 120, 144, 168, 192, 216, 288, 384, 480 })
        {
            var (width, height) = PdfRenderer.Destination(600, 375, dpi);
            Check(width * dpi <= 1600 * 96 && Math.Abs(width * 0.625 - height) <= 0.5,
                "device-pixel cap at " + dpi + " DPI");
        }
        var first = Render(bytes, 0);
        Check(first.Page == 0 && first.Pages == 2 && first.Picture.IsFrozen &&
            first.Picture.PixelWidth is >= 1594 and <= 1600 && first.Picture.PixelHeight is >= 994 and <= 1004,
            "landscape PDF first page");
        var second = Render(bytes, 1);
        Check(second.Page == 1 && second.Pages == 2 && second.Picture.IsFrozen &&
            second.Picture.PixelWidth == first.Picture.PixelHeight && second.Picture.PixelHeight == first.Picture.PixelWidth,
            "portrait PDF second page");
        Check(!Pictures.AsPng(first.Picture).SequenceEqual(Pictures.AsPng(second.Picture)), "rendered pages differ");
        Fails<InvalidDataException>(() => Render(bytes, 2), "do not clamp stale page number");
        Fails<InvalidDataException>(() => Render(Encoding.ASCII.GetBytes("%PDF-1.4\nbroken"), 0),
            "decoder failure returns control to the application");
    }
}
