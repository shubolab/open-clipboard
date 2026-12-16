using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

// ICO entries describe the same icon at different resolutions. Select by
// pixel count and bit depth, never by the order of the entries or system DPI.
// Pass only the selected frame to WIC. Do not follow paths or load resources.
internal readonly struct IconImage(int width, int height, int slot, int offset, int length, bool compressed)
{
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    private readonly int slot = slot, offset = offset, length = length;
    private readonly bool compressed = compressed;

    internal static IconImage Select(byte[] data)
    {
        if (Raster.Identify(data) != RasterKind.Ico) throw Invalid();
        int count = BitConverter.ToUInt16(data, 4);
        int table = 6 + 16 * count;
        if (count is 0 or > 256 || table > data.Length) throw Invalid();
        IconImage best = default;
        int score = 0;
        for (int i = 6; i < table; i += 16)
        {
            int w = data[i] == 0 ? 256 : data[i];
            int h = data[i + 1] == 0 ? 256 : data[i + 1];
            int depth = BitConverter.ToUInt16(data, i + 6);
            int n = BitConverter.ToInt32(data, i + 8), start = BitConverter.ToInt32(data, i + 12);
            if (data[i + 3] != 0 || BitConverter.ToUInt16(data, i + 4) > 1 || depth > 64 ||
                n < 32 || start < table || start > data.Length - n) throw Invalid();
            bool png = BitConverter.ToUInt64(data, start) == 0x0a1a0a0d474e5089UL;
            if (png)
            {
                if (BitConverter.ToUInt32(data, start + 12) != 0x52444849 ||
                    Big(data, start + 16) != w || Big(data, start + 20) != h) throw Invalid();
            }
            else
            {
                // The DIB height includes the transparency mask.
                int header = BitConverter.ToInt32(data, start);
                if (header is not (40 or 52 or 56 or 108 or 124) || n <= header ||
                    BitConverter.ToInt32(data, start + 4) != w || BitConverter.ToInt32(data, start + 8) != h * 2 ||
                    BitConverter.ToUInt16(data, start + 12) != 1) throw Invalid();
            }
            int rank = w * h * 128 + depth;
            if (rank <= score) continue;
            score = rank;
            best = new IconImage(w, h, i, start, n, png);
        }
        return best;
    }

    private static int Big(byte[] data, int at) =>
        data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3];

    internal BitmapSource Decode(byte[] data)
    {
        int header = compressed ? 0 : 22;
        var bytes = new byte[header + length];
        if (!compressed)
        {
            bytes[2] = bytes[4] = 1;
            Buffer.BlockCopy(data, slot, bytes, 6, 12);
            bytes[18] = 22;
        }
        Buffer.BlockCopy(data, offset, bytes, header, length);
        var image = Pictures.Decode(bytes);
        if (image.PixelWidth != Width || image.PixelHeight != Height) throw Invalid();
        return image;
    }

    private static InvalidDataException Invalid() => new(Words.InvalidIcon);
}
