using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal static class Pictures
{
    public static (int Width, int Height) Dimensions(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, false);
        var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None);
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 || (long)width * height > 24000000)
            throw new InvalidDataException(Words.ImageTooWide);
        return (width, height);
    }

    public static BitmapSource Decode(byte[] bytes, int maxEdge = 0)
    {
        var (width, height) = Dimensions(bytes);
        using var stream = new MemoryStream(bytes, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (maxEdge > 0 && Math.Max(width, height) > maxEdge)
        {
            if (width > height) image.DecodePixelWidth = maxEdge;
            else image.DecodePixelHeight = maxEdge;
        }
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static byte[] AsPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // The clipboard uses a packed DIB without a BMP file header.
    public static byte[] AsDib(byte[] png) => AsDib(Decode(png));

    internal static byte[] AsDib(BitmapSource source)
    {
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var dib = new byte[stream.Length - 14];
        Buffer.BlockCopy(stream.GetBuffer(), 14, dib, 0, dib.Length);
        return dib;
    }

    internal static bool HasAlpha(BitmapSource image) => image.Format == PixelFormats.Bgra32 ||
        image.Format == PixelFormats.Pbgra32 || image.Format == PixelFormats.Rgba64 ||
        image.Format == PixelFormats.Prgba64 || image.Format == PixelFormats.Rgba128Float ||
        image.Format == PixelFormats.Prgba128Float || image.Palette?.Colors.Any(c => c.A != 255) == true;

    // BITMAPV5HEADER with explicit masks. A conventional 24-bit DIB has no
    // alpha channel. Keep the original PNG and publish straight (not
    // premultiplied) BGRA for Windows consumers that ask for CF_DIBV5.
    internal static byte[] AsDibV5(BitmapSource source)
    {
        int width = source.PixelWidth, height = source.PixelHeight;
        const int header = 124;
        int stride = checked(width * 4), size = checked(stride * height);
        var bytes = new byte[checked(header + size)];
        void Set(int at, int value) => BitConverter.GetBytes(value).CopyTo(bytes, at);
        Set(0, header);
        Set(4, width);
        Set(8, -height); // top-down
        Set(12, 1 | (32 << 16)); // planes and bit depth
        Set(16, 3); // BI_BITFIELDS
        Set(20, size);
        Set(24, 3780);
        Set(28, 3780);
        Set(40, 0x00ff0000);
        Set(44, 0x0000ff00);
        Set(48, 0x000000ff);
        Set(52, unchecked((int)0xff000000));
        Set(56, 0x73524742); // LCS_sRGB
        Set(108, 4); // LCS_GM_IMAGES
        var pixels = source.Format == PixelFormats.Bgra32 ? source :
            new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        pixels.CopyPixels(bytes, stride, header);
        return bytes;
    }

    public static byte[] DibToPng(byte[] dib)
    {
        if (dib.Length < 40) throw new InvalidDataException();
        int header = BitConverter.ToInt32(dib, 0);
        int bpp = BitConverter.ToUInt16(dib, 14);
        int compression = BitConverter.ToInt32(dib, 16);
        uint colors = BitConverter.ToUInt32(dib, 32);
        if (header is not (40 or 52 or 56 or 108 or 124) || bpp is not (1 or 4 or 8 or 16 or 24 or 32) ||
            compression is not (0 or 3) || colors > 65536)
            throw new InvalidDataException();
        if (colors == 0 && bpp <= 8) colors = 1u << bpp;
        int offset = header + (int)colors * 4 + (header == 40 && compression == 3 ? 12 : 0);
        int width = BitConverter.ToInt32(dib, 4);
        long height = Math.Abs((long)BitConverter.ToInt32(dib, 8));
        if (width is <= 0 or > 32768 || height is <= 0 or > 32768 || width * height > 24000000 ||
            BitConverter.ToUInt16(dib, 12) != 1 || offset + ((width * bpp + 31) / 32 * 4) * height > dib.Length)
            throw new InvalidDataException();
        var bmp = new byte[dib.Length + 14];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes(offset + 14).CopyTo(bmp, 10);
        dib.CopyTo(bmp, 14);
        return AsPng(Decode(bmp));
    }
}
