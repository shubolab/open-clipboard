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
        uint generic = RegisterClipboardFormat(Raster.ImageType);
        if (generic != 0) formats.Add(new ClipFormat(generic, Raster.ImageType));
        return formats.ToArray();
    }

    private static bool OffersImage(Func<uint, bool> offers) =>
        Array.Exists(ImageFormats, f => offers(f.Id)) || Array.Exists(VectorFormats, f => f.Id != 0 && offers(f.Id));

    internal static IEnumerable<uint> VectorOutputFormats(Clip item, bool aliases)
    {
        var original = Array.Find(VectorFormats, type => type.Id != 0 && type.Name == item.Text);
        if (!item.Vector || original == null) throw VectorImage.Invalid();
        yield return original.Id;
        if (aliases && original.Name != SvgDocument.Mime && VectorFormats[0].Id != 0)
            yield return VectorFormats[0].Id;
    }

    // Preserve a vector even if the provider also offers a bitmap. Hold at
    // most one small SVG and one raster fallback. Decode only after filtering,
    // with the system clipboard closed and the OLE provider released.
    private static void ReadImageBytes(CaptureInput input, Func<uint, bool> offers, Func<uint, int, byte[]?> read)
    {
        foreach (var format in VectorFormats)
        {
            if (format.Id == 0 || !offers(format.Id)) continue;
            byte[]? svg;
            try { svg = read(format.Id, format.Limit); }
            catch (InvalidDataException) { continue; }
            if (svg == null) continue;
            input.Vector = (format.Name, svg);
            break;
        }
        foreach (var format in ImageFormats)
        {
            if (!offers(format.Id)) continue;
            int limit = format.RasterType == RasterKind.Dib ? 96 * 1024 * 1024 : Clip.MaxImage;
            byte[]? bytes;
            try { bytes = read(format.Id, limit); }
            catch (InvalidDataException) when (input.Vector != null) { continue; }
            if (bytes == null) continue;
            var kind = format.ResolveRaster(bytes);
            if (kind == RasterKind.Unknown) continue;
            input.Bitmap = bytes;
            input.RasterType = kind;
            return;
        }
        if (input.Vector != null) return;
        throw new InvalidDataException(Words.InvalidImage);
    }
}
