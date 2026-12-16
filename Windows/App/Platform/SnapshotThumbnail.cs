using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Keep card rendering independent of the current file. Only the selected
// snapshot bytes are available here, including when the original still exists.
internal static class SnapshotThumbnail
{
    internal const int Edge = 192;

    internal static BitmapSource Render(FileSnapshot snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] data = snapshot.Bytes;
        BitmapSource image;
        if (snapshot.Format == "SVG")
            image = ArtworkProcess.ReadVector(data, token);
        else if (snapshot.Format == "TIFF" && TiffPages.Count(data) > 1)
            image = ArtworkProcess.ReadPage(data, 0, token, tiff: true).GetAwaiter().GetResult().Picture;
        else image = Raster.Decode(data, Raster.Identify(data), Edge);
        token.ThrowIfCancellationRequested();
        if (Math.Max(image.PixelWidth, image.PixelHeight) > Edge)
        {
            double scale = (double)Edge / Math.Max(image.PixelWidth, image.PixelHeight);
            image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        }
        // Copy out only the thumbnail pixels. Keeping a transformed bitmap
        // could retain its full-sized source, decoder and backing stream.
        var colors = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int w = colors.PixelWidth, h = colors.PixelHeight;
        if (w < 1 || h < 1 || w > Edge || h > Edge) throw FileSnapshot.Invalid();
        var pixels = new byte[w * h * 4];
        colors.CopyPixels(pixels, w * 4, 0);
        token.ThrowIfCancellationRequested();
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        result.Freeze();
        return result;
    }
}
