using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class PageFrame(int page, int pages, BitmapSource picture)
{
    public int Page { get; } = page;
    public int Pages { get; } = pages;
    public BitmapSource Picture { get; } = picture;
}

// Decode just one page in a short-lived copy of this executable. No PDF
// filenames, paths or content are passed in arguments or written to disk.
// A hung decoder cannot block history, paste, or the next selected page.
internal static class PdfRenderer
{
    internal const int Edge = ArtworkProcess.Edge;

    // PdfPageRenderOptions takes DIPs, but the bitmap and the clipboard
    // limits are physical pixels. Round the longest side down first.
    internal static (uint Width, uint Height) Destination(double width, double height, uint dpi)
    {
        if (!(width > 0 && height > 0) || double.IsInfinity(width) || double.IsInfinity(height))
            throw new InvalidDataException(Words.InvalidPdfSize);
        double span = Math.Max(1, Math.Floor(Edge * 96d / Math.Max(96u, dpi)));
        uint Dimension(double side) => (uint)Math.Max(1, Math.Round(side / Math.Max(width, height) * span));
        return (Dimension(width), Dimension(height));
    }

    internal static async Task<PageFrame> Render(byte[] bytes, int page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > PdfData.Limit) throw new InvalidDataException(Words.PdfPreviewLimit);
        if (page < 0 || !PdfData.Header(bytes)) throw new InvalidDataException(Words.UnknownPdf);
        var (pages, picture) = await ArtworkProcess.ReadPage(bytes, page, token).ConfigureAwait(false);
        return new PageFrame(page, pages, picture);
    }
}
