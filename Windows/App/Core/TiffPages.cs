using System;
using System.Collections.Generic;
using System.IO;

namespace OpenClipboard.Core;

// A classic TIFF points to one directory per page. Walk only the directory
// links here. Do not deserialize any user-supplied tags or visit sub-IFDs.
internal sealed class TiffPages
{
    internal byte[] Bytes { get; }
    internal int Length { get; }

    private TiffPages(byte[] bytes, int length) { Bytes = bytes; Length = length; }

    internal static TiffPages? Multiple(byte[] bytes)
    {
        int pages = Count(bytes);
        return pages > 1 ? new TiffPages(bytes, pages) : null;
    }

    internal const int MaxPages = 256;
    internal static int Count(byte[] data) => Walk(data, -1, out _, out _);

    private static int Walk(byte[] data, int page, out int link, out int next)
    {
        if (data.Length > FormatPreview.ImageLimit || Raster.Identify(data) != RasterKind.Tiff) throw Invalid();
        bool little = data[0] == 'I';
        int Tags(int at) => little ? BitConverter.ToUInt16(data, at) : data[at] << 8 | data[at + 1];
        int Offset(int at) => little ? BitConverter.ToInt32(data, at) :
            data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3];
        link = next = -1;
        var seen = new HashSet<int>();
        int index = 4;
        for (int start = Offset(index); start != 0; start = Offset(index))
        {
            if (start < 8 || start > data.Length - 6 || !seen.Add(start)) throw Invalid();
            if (seen.Count > MaxPages) throw new InvalidDataException(Words.TiffLimit);
            int count = Tags(start);
            if (count is < 1 or > 4096) throw Invalid();
            int end = start + 2 + count * 12;
            if (end > data.Length - 4) throw Invalid();
            if (seen.Count == page + 1) { link = index; next = end; }
            index = end;
        }
        if (seen.Count == 0) throw Invalid();
        return seen.Count;
    }

    // Only called in the isolated preview process. Replace the first link
    // and end this page's chain, keeping every pixel/metadata offset intact.
    internal static int SelectInWorker(byte[] data, int page)
    {
        if (page < 0 || page >= MaxPages) throw Invalid();
        int count = Walk(data, page, out int link, out int next);
        if (page >= count) throw Invalid();
        Buffer.BlockCopy(data, link, data, 4, 4);
        Array.Clear(data, next, 4);
        return count;
    }

    // The worker owns this byte array exclusively. Redirect the first
    // directory in place, restore it before reading the next page and never
    // allocate a second full TIFF for each successive frame.
    internal static IEnumerable<byte[]> AllInWorker(byte[] bytes)
    {
        int count = Count(bytes);
        if (count is < 2 or > ImageGroup.Limit || bytes.Length > Clip.MaxImage) throw ImageGroup.TooLarge();
        long pixels = 0;
        var saved = new byte[8];
        for (int i = 0; i < count; ++i)
        {
            Walk(bytes, i, out int link, out int next);
            Buffer.BlockCopy(bytes, 4, saved, 0, 4);
            Buffer.BlockCopy(bytes, next, saved, 4, 4);
            Buffer.BlockCopy(bytes, link, bytes, 4, 4);
            Array.Clear(bytes, next, 4);
            byte[] png;
            try
            {
                var (width, height) = Pictures.Dimensions(bytes);
                pixels += (long)width * height;
                if (pixels > PictureDocument.MaxPixels) throw ImageGroup.TooLarge();
                png = Pictures.AsPng(Raster.Decode(bytes, RasterKind.Tiff));
            }
            finally
            {
                Buffer.BlockCopy(saved, 0, bytes, 4, 4);
                Buffer.BlockCopy(saved, 4, bytes, next, 4);
            }
            yield return png;
        }
    }

    private static InvalidDataException Invalid() => new(Words.UnknownTiff);
}
