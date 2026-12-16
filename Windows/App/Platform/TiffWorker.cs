using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class TiffWorker
{
    internal static int Run(bool all = false)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try
        {
            using var reader = new BinaryReader(Console.OpenStandardInput());
            int page = reader.ReadInt32(), size = reader.ReadInt32();
            if (page is < 0 or >= TiffPages.MaxPages || size is < 8 or > FormatPreview.ImageLimit) return 2;
            var bytes = reader.ReadBytes(size);
            if (bytes.Length != size) return 2;
            using var output = new BinaryWriter(Console.OpenStandardOutput());
            if (all)
            {
                if (page != 0 || size > Clip.MaxImage) return 2;
                var group = ImageGroup.Create(TiffPages.AllInWorker(bytes), "");
                output.Write(group.Item.ImageCount);
                output.Write(group.Attachment!.Length);
                output.Write(group.Attachment);
                return 0;
            }
            int pages = TiffPages.SelectInWorker(bytes, page);
            var (width, height) = Pictures.Dimensions(bytes);
            if ((long)width * height > 16000000) return 2;
            var image = Raster.Decode(bytes, RasterKind.Tiff, ArtworkProcess.Edge);
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var png = Pictures.AsPng(converted);
            if (png.Length is < 8 or > ArtworkProcess.MaxFrame) return 2;
            output.Write(pages);
            output.Write(png.Length);
            output.Write(png);
            return 0;
        }
        catch (Exception) { return 3; }
    }
}
