using System;
using System.Collections.Generic;
using System.IO;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    // Registered formats, then native HGLOBAL formats. Never dereference
    // CF_BITMAP, a palette, or any other GDI handle as an array of bytes.
    private static readonly ClipFormat[] ImageFormats = ImageTypes();
    private static readonly ClipFormat[] VectorFormats = Array.ConvertAll(SvgDocument.Formats,
        name => new ClipFormat(RegisterClipboardFormat(name), name));
    private static ClipFormat[] ImageTypes()
    {
        var formats = new List<ClipFormat>();
        foreach (var entry in Raster.Registered)
        {
            uint id = RegisterClipboardFormat(entry.Name);
            if (id != 0) formats.Add(new ClipFormat(id, entry.Name));
        }
        formats.Add(new ClipFormat(6, "CF_TIFF"));
        formats.Add(new ClipFormat(17, "CF_DIBV5"));
        formats.Add(new ClipFormat(8, "CF_DIB"));
        return formats.ToArray();
    }

    // Several applications advertise an unavailable synthetic format. Try
    // the next real representation if the provider cannot supply the bytes.
    // Only one buffer escapes this method. Decoding happens after filtering,
    // with the system clipboard closed and the OLE provider released.
    private static void ReadImageBytes(CaptureInput input, Func<uint, bool> offers, Func<uint, int, byte[]?> read)
    {
        foreach (var format in ImageFormats)
        {
            if (!offers(format.Id)) continue;
            var kind = format.RasterType;
            int limit = kind == RasterKind.Dib ? 96 * 1024 * 1024 : Clip.MaxImage;
            var bytes = read(format.Id, limit);
            if (bytes == null) continue;
            if (kind != RasterKind.Dib && Raster.Identify(bytes) != kind) continue;
            input.Bitmap = bytes;
            input.RasterType = kind;
            return;
        }
        throw new InvalidDataException("图片损坏、过大或与声明格式不符。");
    }
}
