using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal enum RasterKind { Unknown, Png, Jpeg, Gif, Bmp, Tiff, Dib, Ico }

// Clipboard, drag-and-drop, inspector and migration agree on the formats
// we can decode. The owner-supplied type is not proof of the byte format.
internal static class Raster
{
    internal const string IconType = "com.microsoft.ico";
    internal const string ImageType = "public.image";
    internal static readonly string[] IconNames = ["image/vnd.microsoft.icon", "image/x-icon", "ICO", IconType];

    internal static readonly (string Name, RasterKind Kind)[] Registered =
    [
        ("PNG", RasterKind.Png), ("image/png", RasterKind.Png),
        ("JFIF", RasterKind.Jpeg), ("JPEG", RasterKind.Jpeg), ("image/jpeg", RasterKind.Jpeg),
        ("image/jpg", RasterKind.Jpeg), ("GIF", RasterKind.Gif), ("image/gif", RasterKind.Gif),
        ("image/bmp", RasterKind.Bmp), ("TIFF", RasterKind.Tiff), ("image/tiff", RasterKind.Tiff),
        .. Array.ConvertAll(IconNames, name => (name, RasterKind.Ico)),
        ("public.png", RasterKind.Png), ("public.tiff", RasterKind.Tiff), ("public.jpeg", RasterKind.Jpeg),
        ("com.compuserve.gif", RasterKind.Gif), ("com.microsoft.bmp", RasterKind.Bmp)
    ];

    internal static RasterKind Named(string name)
    {
        foreach (var entry in Registered)
            if (name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)) return entry.Kind;
        return RasterKind.Unknown;
    }

    internal static RasterKind Identify(byte[] data)
    {
        if (data.Length < 8) return RasterKind.Unknown;
        if (BitConverter.ToUInt32(data, 0) == 0x00010000) return RasterKind.Ico;
        if (data[0] == 137 && data[1] == 80 && data[2] == 78 && data[3] == 71 &&
            data[4] == 13 && data[5] == 10 && data[6] == 26 && data[7] == 10) return RasterKind.Png;
        if (data[0] == 255 && data[1] == 216 && data[2] == 255) return RasterKind.Jpeg;
        if (data[0] == 'B' && data[1] == 'M') return RasterKind.Bmp;
        if (data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8' &&
            data[4] is 55 or 57 && data[5] == 'a') return RasterKind.Gif;
        if (data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0 ||
            data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42) return RasterKind.Tiff;
        return RasterKind.Unknown;
    }

    internal static (int Width, int Height) Dimensions(byte[] bytes)
    {
        var kind = Identify(bytes);
        if (kind == RasterKind.Tiff) TiffPages.Count(bytes);
        if (kind != RasterKind.Ico) return Pictures.Dimensions(bytes);
        var icon = IconImage.Select(bytes);
        return (icon.Width, icon.Height);
    }

    internal static byte[] ToPng(byte[] data, RasterKind kind)
    {
        if (kind == RasterKind.Dib) return Pictures.DibToPng(data);
        if (kind == RasterKind.Unknown || Identify(data) != kind)
            throw new InvalidDataException(Words.PictureMismatch);
        if (kind != RasterKind.Png) return Pictures.AsPng(Decode(data, kind));

        // A PNG ends in IEND with a nonzero CRC. Ignore a small allocation
        // tail only when that exact marker precedes the trailing zeroes.
        int n = data.Length;
        while (n > 0 && data[n - 1] == 0 && data.Length - n < 64) --n;
        if (n != data.Length && n >= 12 && BitConverter.ToUInt32(data, n - 8) == 0x444e4549 &&
            BitConverter.ToUInt32(data, n - 4) == 0x826042ae) Array.Resize(ref data, n);
        return data;
    }

    internal static BitmapSource Decode(byte[] bytes, RasterKind kind, int edge = 0)
    {
        if (kind == RasterKind.Tiff) TiffPages.Count(bytes);
        if (kind == RasterKind.Ico) return IconImage.Select(bytes).Decode(bytes);
        var image = Pictures.Decode(bytes, edge);
        if (kind is not (RasterKind.Jpeg or RasterKind.Tiff)) return image;
        // WPF does not orient pixels according to camera EXIF metadata.
        int orientation = Orientation(bytes, kind);
        if (orientation is < 2 or > 8) return image;
        var transform = new TransformGroup();
        if (orientation is 2 or 4 or 5 or 7) transform.Children.Add(new ScaleTransform(-1, 1));
        int angle = orientation switch { 3 or 4 => 180, 5 or 8 => 270, 6 or 7 => 90, _ => 0 };
        if (angle != 0) transform.Children.Add(new RotateTransform(angle));
        var result = new TransformedBitmap(image, transform);
        result.Freeze();
        return result;
    }

    private static int Orientation(byte[] bytes, RasterKind kind)
    {
        try
        {
            using var stream = new MemoryStream(bytes, false);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation |
                BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var metadata = frame.Metadata as BitmapMetadata;
            string key = kind == RasterKind.Jpeg ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
            return metadata?.GetQuery(key) is ushort value ? value : 1;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or
            FileFormatException or COMException or OverflowException) { return 1; }
    }
}
