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
        if (kind == RasterKind.Ico) return IconBytes(Pixels());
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

    private static byte[] AlphaSample() => Pictures.AsPng(BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null,
        new byte[] { 0,0,0,0, 255,0,0,128, 0,0,255,255, 0,255,0,255, 0,0,0,0, 255,255,255,64 }, 12));

    private static bool AlphaMatches(BitmapSource image)
    {
        if (image.PixelWidth != 3 || image.PixelHeight != 2) return false;
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[24];
        pixels.CopyPixels(bytes, 12, 0);
        return bytes[3] == 0 && bytes[7] == 128 && bytes[11] == 255 && bytes[15] == 255 &&
            bytes[19] == 0 && bytes[23] == 64 && bytes[4] == 255 && bytes[10] == 255 && bytes[13] == 255;
    }

    private static IEnumerable<(string Name, RasterKind Kind)> ClipboardRasters() =>
        Raster.Registered.Concat(Raster.Registered.Select(f => f.Kind).Distinct().Select(k => (Raster.ImageType, k)));

    private static void CheckRasters()
    {
        const string legacy = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|JFIF|JPEG|image/(?:png|jpeg|bmp))\z";
        const string icon = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|CF_TIFF|JFIF|JPEG|GIF|TIFF|SVG|public\.svg-image|ICO|com\.microsoft\.ico|image/(?:png|jpe?g|bmp|gif|tiff|svg(?:\+xml)?|x-icon|vnd\.microsoft\.icon))\z";
        foreach (string language in new[] { "图片格式", "Image format" })
        {
            var saved = new Exclusion(ExclusionField.Format, Comparison.Regex, icon, language);
            var upgraded = RuleSuggestion.UpgradeImages(saved);
            Check(upgraded.Id == saved.Id && upgraded.Name == language && upgraded.Pattern == RuleSuggestion.Images().Pattern &&
                upgraded.Matches(new CaptureInput("app", ["PUBLIC.PNG"]), []), "upgrade previous image rules " + language);
            var custom = new Exclusion(ExclusionField.Format, Comparison.Regex, icon + "|Photos", language);
            Check(RuleSuggestion.UpgradeImages(custom) == custom, "unchanged customized image rule " + language);
        }
        var old = new Exclusion(ExclusionField.Format, Comparison.Regex, legacy, "图片格式", enabled: false);
        var manual = new Exclusion(ExclusionField.Format, Comparison.Regex, legacy, "我的格式");
        var settings = new Preferences { Rules = [old, manual] };
        settings.Validate();
        Check(!settings.Rules[0].Enabled && settings.Rules[0].Id == old.Id &&
            settings.Rules[0].Toggle().Matches(new CaptureInput("app", ["image/tiff"]), []) &&
            settings.Rules[1] == manual, "only upgrade unchanged built-in bitmap exclusion, preserving id and enabled state");
        var alpha = AlphaSample();
        var picture = Pictures.Decode(alpha);
        Check(Pictures.HasAlpha(picture) && AlphaMatches(picture), "test alpha PNG");
        var v5 = Pictures.AsDibV5(picture);
        Check(BitConverter.ToInt32(v5, 0) == 124 && BitConverter.ToInt32(v5, 8) == -2 &&
            BitConverter.ToUInt32(v5, 52) == 0xff000000, "top-down V5 masks");
        Check(AlphaMatches(Pictures.Decode(Pictures.DibToPng(v5))), "V5 retains alpha, color and row order");
        Fails<InvalidDataException>(() => Pictures.DibToPng(v5.Take(v5.Length - 1).ToArray()), "incomplete last row");
        var previewV5 = FormatPreview.Create(new(17, "CF_DIBV5"), v5);
        Check(previewV5.Picture != null && AlphaMatches(previewV5.Picture), "V5 inspection alpha");
        var entryAlpha = new Entry(Clip.FromImage(alpha, "paint"), alpha);
        var original = new StoredFormats(entryAlpha);
        Check(original.Formats.Length == 1 && original.Formats[0].Name == "PNG", "saved original omits synthetic aliases");
        var png = Pixels();
        Check(Raster.ToPng([.. png, 0, 0, 0, 0], RasterKind.Png).SequenceEqual(png), "trim HGLOBAL tail after IEND");
        Check(Raster.ToPng([.. png, 123, 0], RasterKind.Png).Length == png.Length + 2, "do not guess arbitrary trailers");
        Fails<InvalidDataException>(() => Raster.ToPng(png, RasterKind.Jpeg), "declared MIME type disagrees with data");
        var untyped = new ClipFormat(0xc001, Raster.ImageType);
        Check(untyped.Image && untyped.ResolveRaster(v5) == RasterKind.Unknown &&
            untyped.ResolveRaster([1, 2, 3]) == RasterKind.Unknown &&
            !new ClipFormat(3, Raster.ImageType).Image, "generic image requires a registered format and encoded signature");
        Check(new ClipFormat(0xc001, "public.jpeg").ResolveRaster(png) == RasterKind.Unknown &&
            FormatPreview.Create(new(0xc001, "public.jpeg"), png).Picture == null, "reject mislabeled image bytes");
        foreach (var (name, kind) in ClipboardRasters())
        {
            var bytes = EncodedRaster(kind);
            Check(Raster.Identify(bytes) == kind && new ClipFormat(0xc001, name.ToUpperInvariant()).ResolveRaster(bytes) == kind,
                "signature " + name);
            var source = new System.Windows.DataObject();
            var registered = System.Windows.DataFormats.GetDataFormat((int)SystemClipboard.RegisterClipboardFormat(name)).Name;
            source.SetData(registered, new MemoryStream(bytes), false);
            var com = (ComData)source;
            Check(SystemClipboard.CanImportDrop(com), "drop offers " + name);
            var drop = SystemClipboard.ImportDrop(com, "reader", new());
            var entry = drop.Filter(new()).Entries.Single();
            Check(entry.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(entry.Image!) == RasterKind.Png && !entry.Item.SuggestedFormats.Contains(name, StringComparer.OrdinalIgnoreCase),
                "normalize first frame after drop " + name);
            if (kind == RasterKind.Tiff)
                Check(entry.Item.ImageCount == 2 && entry.Frame(1).Item.Width == 6, "drop keeps later TIFF frames " + name);
            var inspect = SystemClipboard.InspectDrop(com);
            var offered = inspect.Formats.First(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var preview = inspect.Read(offered);
            Check(offered.Image && (kind == RasterKind.Tiff ? preview.Tiff?.Length == 2 :
                preview.Picture?.PixelWidth == 2), "inspect drop " + name);
            var rule = RuleSuggestion.Images();
            Check(drop.Filter(new() { Rules = [rule] }).Match == rule.Id, "exclude image family " + name);
            var family = PortableRule("pasteboardType", Raster.ImageType);
            Check(drop.Filter(new() { Rules = [family] }).Match == family.Id, "portable image rule " + name);
            if (name.StartsWith("com.", StringComparison.Ordinal) || name.StartsWith("public.", StringComparison.Ordinal))
            {
                var exact = PortableRule("pasteboardType", name);
                Check(drop.Filter(new() { Rules = [exact] }).Match == exact.Id, "portable typed rule " + name);
            }
        }
        foreach (var (name, kind) in new[] { ("public.tiff", RasterKind.Tiff), ("com.compuserve.gif", RasterKind.Gif),
            (Raster.IconType, RasterKind.Ico), ("com.microsoft.bmp", RasterKind.Bmp), ("public.jpeg", RasterKind.Jpeg) })
        {
            string json = $$"""
                {"lists":[],"applications":[],"excludeRules":[],"items":[{"checksum":"picture","baseUniformType":"{{name}}","timestamp":123,"text":"caption",
                "pasteItemDataStructArray":[{"type":"{{name}}","data":"{{Convert.ToBase64String(EncodedRaster(kind))}}"}]}]}
                """;
            using var portable = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var entry = PasteNow.Read(portable).Entries.Single();
            Check(entry.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(entry.Image!) == RasterKind.Png, "portable migration " + name);
            if (kind == RasterKind.Tiff)
                Check(entry.Item.ImageCount == 2 && entry.Frame(1).Item.Width == 6, "portable migration keeps every TIFF frame");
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
        var alpha = AlphaSample();
        var entry = new Entry(Clip.FromImage(alpha, "paint"), alpha);
        SystemClipboard.Write(owner, entry, SystemClipboard.Sequence);
        var active = SystemClipboard.Inspect(new());
        foreach (var name in new[] { "CF_DIBV5", "PNG", "image/png" })
        {
            var format = active.Formats.Single(f => f.Name == name);
            var preview = SystemClipboard.InspectFormat(new(), active, format);
            Check(preview.Picture != null && AlphaMatches(preview.Picture), "alpha via " + name);
        }
        Check(active.Formats.Any(f => f.Name == "CF_DIB") && System.Windows.Clipboard.GetImage()?.PixelWidth == 3,
            "legacy bitmap consumer");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [17] = Pictures.AsDibV5(Pictures.Decode(alpha)) },
            SystemClipboard.Sequence);
        var reread = SystemClipboard.Read(SystemClipboard.Sequence, new(), IntPtr.Zero).Entries.Single();
        Check(AlphaMatches(Pictures.Decode(reread.Image!)), "V5-only source retains alpha in history");
        foreach (var (name, kind) in ClipboardRasters().Concat(new[] { ("CF_TIFF", RasterKind.Tiff) }))
        {
            uint id = name == "CF_TIFF" ? 6 : SystemClipboard.RegisterClipboardFormat(name);
            var payload = EncodedRaster(kind);
            uint seq = SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [id] = payload }, SystemClipboard.Sequence);
            var image = SystemClipboard.Read(seq, new(), IntPtr.Zero).Entries.Single();
            Check(image.Item is { Kind: Kind.Image, Width: 2, Height: 1 } &&
                Raster.Identify(image.Image!) == RasterKind.Png, "native capture " + name);
            if (kind == RasterKind.Tiff)
                Check(image.Item.ImageCount == 2 && image.Frame(1).Item.Width == 6, "Win32 keeps all TIFF pages " + name);
            Check(SystemClipboard.Read(seq, new() { Images = false }, IntPtr.Zero).Entries.Length == 0, "disabled " + name);
            var exclusion = RuleSuggestion.Images();
            Check(SystemClipboard.Read(seq, new() { Rules = [exclusion] }, IntPtr.Zero).Match == exclusion.Id,
                "image family in native clipboard " + name);
            var index = SystemClipboard.Inspect(new());
            var format = index.Formats.Single(f => f.Id == id);
            var preview = SystemClipboard.InspectFormat(new(), index, format);
            Check(format.Image && (kind == RasterKind.Tiff ? preview.Tiff?.Length == 2 :
                preview.Picture?.PixelWidth == 2), "native inspect " + name);
            if (name == Raster.ImageType || name.StartsWith("public.", StringComparison.Ordinal))
            {
                var editor = SystemClipboard.ReadInsertion(seq, true, default);
                Check(editor.Count == image.Item.ImageCount &&
                    editor.Value.Text == string.Join("\r\n", Enumerable.Repeat("\uFFFC", editor.Count)) &&
                    editor.Images.Select(p => p.Width).SequenceEqual(kind == RasterKind.Tiff ? new[] { 2, 6 } : new[] { 2 }),
                    "editor keeps image order and separates TIFF pages " + name);
            }
        }
        foreach (string name in new[] { "public.png", Raster.ImageType })
        {
            uint id = SystemClipboard.RegisterClipboardFormat(name);
            uint seq = SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [id] = alpha }, SystemClipboard.Sequence);
            var selection = SystemClipboard.Read(seq, new(), IntPtr.Zero).Entries.Single();
            Check(AlphaMatches(Pictures.Decode(selection.Image!)) && selection.Image!.SequenceEqual(alpha),
                "Mac transparency and original PNG " + name);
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
