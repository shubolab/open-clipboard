using System;
using System.IO;

namespace OpenClipboard.Core;

// A record keeps only this sparse index in memory. The bytes stay in
// separately protected rows until a particular file is requested.
internal readonly struct FileSlot(int index, int size)
{
    public int Index { get; } = index;
    public int Size { get; } = size;
}

internal sealed class FileSnapshot
{
    public const int MaxImage = 4 * 1024 * 1024, MaxBatch = 8 * 1024 * 1024;
    public FileSlot Slot { get; }
    public byte[] Bytes { get; }
    public string Format { get; }
    public string Extension => Format == "JPEG" ? ".jpg" : "." + Format.ToLowerInvariant();

    public FileSnapshot(int index, string path, byte[] bytes)
    {
        if (index is < 0 or >= Clip.MaxFiles || bytes.Length is 0 or > MaxImage) throw Invalid();
        if (Vector(path))
        {
            SvgDocument.Parse(bytes);
            Format = "SVG";
        }
        else
        {
            Format = Identify(bytes);
            if (!Matches(path)) throw Invalid();
            Raster.Dimensions(bytes);
        }
        Slot = new FileSlot(index, bytes.Length);
        Bytes = bytes;
    }

    internal static bool Vector(string path) => path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    internal static bool Extended(string path) =>
        path.EndsWith(".tiff", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tif", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase);

    internal bool Matches(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ||
        Format == "JPEG" && path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        Format == "TIFF" && path.EndsWith(".tif", StringComparison.OrdinalIgnoreCase);

    public static string Identify(byte[] data) => Raster.Identify(data) switch
    {
        RasterKind.Png => "PNG", RasterKind.Jpeg => "JPEG", RasterKind.Bmp => "BMP", RasterKind.Gif => "GIF",
        RasterKind.Tiff => "TIFF", RasterKind.Ico => "ICO",
        _ => throw new InvalidDataException(Words.UnknownPicture)
    };

    internal static InvalidDataException Invalid() => new(Words.SnapshotUnsupported);

    internal static FileSlot[] Index(Clip item, FileSnapshot[] images)
    {
        var paths = item.Paths;
        int previous = -1, total = 0;
        var slots = new FileSlot[images.Length];
        for (int i = 0; i < images.Length; ++i)
        {
            var slot = slots[i] = images[i].Slot;
            total += slot.Size;
            if (slot.Index <= previous || slot.Index >= paths.Length || total > MaxBatch ||
                !images[i].Matches(paths[slot.Index])) throw Invalid();
            previous = slot.Index;
        }
        return slots;
    }
}
