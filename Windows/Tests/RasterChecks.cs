using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static byte[] EncodedRaster(RasterKind kind, int orientation = 1)
    {
        BitmapEncoder encoder = kind switch
        {
            RasterKind.Tiff => new TiffBitmapEncoder(), RasterKind.Jpeg => new JpegBitmapEncoder(),
            RasterKind.Png => new PngBitmapEncoder(), RasterKind.Bmp => new BmpBitmapEncoder(),
            RasterKind.Gif => new GifBitmapEncoder(), _ => throw new ArgumentException()
        };
        var image = Pictures.Decode(Pixels());
        BitmapMetadata? metadata = null;
        if (orientation != 1)
        {
            metadata = new BitmapMetadata(kind == RasterKind.Jpeg ? "jpg" : "tiff");
            string query = kind == RasterKind.Jpeg ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
            metadata.SetQuery(query, (ushort)orientation);
        }
        encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
        if (kind is RasterKind.Tiff or RasterKind.Gif && orientation == 1)
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(image, new ScaleTransform(3, 3))));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static void CheckRasters()
    {
        var png = Pixels();
        Check(Raster.ToPng([.. png, 0, 0, 0, 0], RasterKind.Png).SequenceEqual(png), "trim HGLOBAL tail after IEND");
        Check(Raster.ToPng([.. png, 123, 0], RasterKind.Png).Length == png.Length + 2, "do not guess arbitrary trailers");
        Fails<InvalidDataException>(() => Raster.ToPng(png, RasterKind.Jpeg), "declared MIME type disagrees with data");
        foreach (var (name, kind) in Raster.Registered)
        {
            var bytes = EncodedRaster(kind);
            Check(Raster.Identify(bytes) == kind && Raster.Named(name.ToUpperInvariant()) == kind, "signature " + name);
            var source = new System.Windows.DataObject();
            source.SetData(name, new MemoryStream(bytes), false);
            var com = (ComData)source;
            Check(SystemClipboard.CanImportDrop(com), "drop offers " + name);
            var drop = SystemClipboard.ImportDrop(com, "reader", new());
            var entry = drop.Filter(new()).Entries.Single();
            Check(entry.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(entry.Image!) == RasterKind.Png && !entry.Item.SuggestedFormats.Contains(name),
                "normalize first frame after drop " + name);
            var inspect = SystemClipboard.InspectDrop(com);
            var offered = inspect.Formats.First(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            Check(offered.Image && inspect.Read(offered).Picture?.PixelWidth == 2, "inspect drop " + name);
            var rule = RuleSuggestion.Images();
            Check(drop.Filter(new() { Rules = [rule] }).Match == rule.Id, "exclude image family " + name);
        }
        foreach (var (name, kind) in new[] { ("public.tiff", RasterKind.Tiff), ("com.compuserve.gif", RasterKind.Gif),
            ("com.microsoft.bmp", RasterKind.Bmp), ("public.jpeg", RasterKind.Jpeg) })
        {
            string json = $$"""
                {"lists":[],"applications":[],"excludeRules":[],"items":[{"checksum":"picture","baseUniformType":"{{name}}","timestamp":123,"text":"caption",
                "pasteItemDataStructArray":[{"type":"{{name}}","data":"{{Convert.ToBase64String(EncodedRaster(kind))}}"}]}]}
                """;
            using var portable = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var entry = PasteNow.Read(portable).Entries.Single();
            Check(entry.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(entry.Image!) == RasterKind.Png, "portable migration " + name);
        }
        foreach (var kind in new[] { RasterKind.Tiff, RasterKind.Jpeg })
        {
            for (int i = 2; i <= 8; ++i)
            {
                var bytes = EncodedRaster(kind, i);
                var page = Pictures.Decode(Raster.ToPng(bytes, kind));
                Check(page.PixelWidth == (i < 5 ? 2 : 1) && page.PixelHeight == (i < 5 ? 1 : 2),
                    "camera orientation " + kind + " " + i);
                var preview = FormatPreview.Create(new(0xc001, kind.ToString().ToUpperInvariant()), bytes);
                Check(preview.Picture?.PixelWidth == page.PixelWidth && preview.Picture.PixelHeight == page.PixelHeight,
                    "orientation in inspector " + kind + " " + i);
            }
        }
    }

    private static void CheckRasterClipboard(IntPtr owner)
    {
        foreach (var (name, kind) in Raster.Registered.Concat(new[] { ("CF_TIFF", RasterKind.Tiff) }))
        {
            uint id = name == "CF_TIFF" ? 6 : SystemClipboard.RegisterClipboardFormat(name);
            var payload = EncodedRaster(kind);
            uint seq = SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [id] = payload }, SystemClipboard.Sequence);
            var image = SystemClipboard.Read(seq, new(), IntPtr.Zero).Entries.Single();
            Check(image.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(image.Image!) == RasterKind.Png, "native capture " + name);
            Check(SystemClipboard.Read(seq, new() { Images = false }, IntPtr.Zero).Entries.Length == 0, "disabled " + name);
            var exclusion = RuleSuggestion.Images();
            Check(SystemClipboard.Read(seq, new() { Rules = [exclusion] }, IntPtr.Zero).Match == exclusion.Id,
                "image family in native clipboard " + name);
            var index = SystemClipboard.Inspect(new());
            var format = index.Formats.Single(f => f.Id == id);
            Check(format.Image && SystemClipboard.InspectFormat(new(), index, format).Picture?.PixelWidth == 2,
                "native inspect " + name);
        }
        uint alias = SystemClipboard.RegisterClipboardFormat("image/png");
        uint canonical = SystemClipboard.RegisterClipboardFormat("PNG");
        var formats = new Dictionary<uint, byte[]> { [canonical] = [1, 2, 3], [alias] = Pixels() };
        var sequence = SystemClipboard.WriteFormats(owner, formats, SystemClipboard.Sequence);
        Check(SystemClipboard.Read(sequence, new(), IntPtr.Zero).Entries.Single().Image!.SequenceEqual(Pixels()),
            "bad synthetic PNG ignored in favor of valid alternative");
        formats[13] = Encoding.Unicode.GetBytes("preferred text\0");
        sequence = SystemClipboard.WriteFormats(owner, formats, SystemClipboard.Sequence);
        Check(SystemClipboard.Read(sequence, new(), IntPtr.Zero).Entries.Single().Item.Text == "preferred text",
            "text still wins over MIME picture");
    }
}
