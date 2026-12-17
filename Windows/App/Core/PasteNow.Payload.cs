using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class PasteNow
{
    private static readonly UnicodeEncoding LittleEndian = new(false, false, true);
    private static readonly UnicodeEncoding BigEndian = new(true, false, true);
    private static readonly string[] TextTypes = [PlainType, "public.text", "public.utf16-plain-text",
        "public.utf16-external-plain-text", "public.plain-text"];
    internal static string? ReadPlain(Dictionary<string, byte[]> formats) => ReadText(formats, TextTypes);
    internal static bool IsImageType(string type) => type is "public.image" or "public.png" or "public.jpeg" or
        "public.tiff" or "com.compuserve.gif" or "com.microsoft.bmp" or Raster.IconType or "public.heic" or
        "public.heif" or PdfData.Apple or SvgDocument.Apple;

    internal static string? ReadText(Dictionary<string, byte[]> formats, params string[] order)
    {
        foreach (string type in order)
        {
            if (!formats.TryGetValue(type, out var bytes)) continue;
            try
            {
                bool wide = type is "public.utf16-plain-text" or "public.utf16-external-plain-text" ||
                    type is BrowserLinks.Title or "public.plain-text" or "public.text" && bytes.Length >= 2 &&
                    (bytes[0] == 0xff && bytes[1] == 0xfe || bytes[0] == 0xfe && bytes[1] == 0xff);
                bool big = wide && bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff;
                Encoding encoding = wide ? big ? BigEndian : LittleEndian : Utf8;
                var value = encoding.GetString(bytes).TrimStart('\uFEFF').TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(value) && value.IndexOf('\0') < 0) return value;
            }
            catch (DecoderFallbackException) { }
        }
        return null;
    }

    private static bool AcceptType(string? type) => !string.IsNullOrEmpty(type) && type!.Length <= 512 &&
        !type.Any(char.IsControl) && Utf8.GetByteCount(type) <= 512;

    private static Dictionary<string, byte[]> Representations(Item input)
    {
        if (string.IsNullOrWhiteSpace(input.checksum) || !AcceptType(input.baseUniformType) ||
            input.pasteItemDataStructArray == null || input.pasteItemDataStructArray.Length > 128) throw Bad();
        int total = 0;
        var formats = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var rep in input.pasteItemDataStructArray)
        {
            if (rep == null || !AcceptType(rep.type) || rep.data == null) throw Bad();
            var bytes = Convert.FromBase64String(rep.data);
            total += bytes.Length;
            if (total > MaxPayload) throw new InvalidDataException(Words.PortableSize);
            if (!formats.ContainsKey(rep.type)) formats.Add(rep.type, bytes);
        }
        if (formats.Count == 0 && input.baseUniformType == "public.url" && input.urlData != null)
            formats.Add("public.url", Convert.FromBase64String(input.urlData));
        return formats;
    }

    // Extra list memberships often repeat the same payload. A batch may
    // spend only a bounded number of renderer launches, including failures.
    internal sealed class ImageBudget
    {
        private readonly Dictionary<string, VectorImage?> vectors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (Entry? Value, long Pixels)> tiff = new(StringComparer.Ordinal);
        private long pixels;

        internal void Count(long additional)
        {
            pixels += additional;
            if (pixels > 160000000) throw new InvalidOperationException(Words.PixelBudget);
        }

        internal Entry? TiffGroup(byte[] bytes, string source, CancellationToken token)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            string key = Convert.ToBase64String(sha.ComputeHash(bytes)) + ":" + source;
            if (!tiff.TryGetValue(key, out var result))
            {
                if (tiff.Count >= 128) throw new InvalidOperationException(Words.TiffBatchLimit);
                try
                {
                    var group = ArtworkProcess.ReadTiffGroup(bytes, source, token);
                    long total = 0;
                    for (int i = 0; i < group.Item.ImageCount; i++)
                    {
                        var (width, height) = Pictures.Dimensions(group.PictureBytes(i));
                        total += (long)width * height;
                    }
                    result = (group, total);
                }
                catch (InvalidDataException) { result = (null, 0); }
                tiff.Add(key, result);
            }
            Count(result.Pixels);
            return result.Value;
        }

        internal Entry? Vector(byte[] bytes, string source, CancellationToken token)
        {
            if (bytes.Length is 0 or > SvgDocument.Limit) return null;
            using var sha = System.Security.Cryptography.SHA256.Create();
            string key = Convert.ToBase64String(sha.ComputeHash(bytes));
            if (!vectors.TryGetValue(key, out var image))
            {
                if (vectors.Count >= 128) throw new InvalidOperationException(Words.VectorBudget);
                try
                {
                    var entry = VectorImage.Capture(bytes, source, SvgDocument.Mime, token);
                    vectors.Add(key, entry.Vector);
                    Count((long)entry.Item.Width * entry.Item.Height);
                    return entry;
                }
                catch (InvalidDataException) { vectors.Add(key, null); return null; }
            }
            if (image == null) return null;
            var duplicate = image.AsEntry(source, SvgDocument.Mime);
            Count((long)duplicate.Item.Width * duplicate.Item.Height);
            return duplicate;
        }
    }

    private static Entry? ReadImage(Dictionary<string, byte[]> formats, string source, ImageBudget budget, CancellationToken token)
    {
        if (formats.TryGetValue(SvgDocument.Apple, out var svg) && budget.Vector(svg, source, token) is { } vector)
            return vector;
        foreach (string type in new[] { "public.png", "public.tiff", "public.jpeg", "com.compuserve.gif", "com.microsoft.bmp", Raster.IconType, "public.image" })
        {
            if (!formats.TryGetValue(type, out var bytes) || bytes.Length < 8 || bytes.Length > Clip.MaxImage) continue;
            var kind = Raster.Identify(bytes);
            if (kind == RasterKind.Unknown) continue;
            try
            {
                if (kind == RasterKind.Tiff && TiffPages.Count(bytes) > 1)
                    return budget.TiffGroup(bytes, source, token);
                var size = Raster.Dimensions(bytes);
                // Bound expansion of compressed inputs before decoding, including
                // duplicates, so even a small archive cannot inflate indefinitely.
                budget.Count((long)size.Width * size.Height);
                bytes = Raster.ToPng(bytes, kind);
                return new Entry(Clip.FromImage(bytes, source), bytes);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or
                FileFormatException or ArgumentException or COMException) { }
        }
        return null;
    }

    private static Entry? ConvertItem(Item input, string source, ImageBudget budget, CancellationToken token, out bool downgraded)
    {
        var formats = Representations(input);
        downgraded = false;
        if (PrivacyMarkers.BlocksImport(input.baseUniformType) || PrivacyMarkers.BlocksImport(input.secondaryUniformType) ||
            formats.Keys.Any(PrivacyMarkers.BlocksImport)) return null;
        return ConvertFormats(formats, input.baseUniformType, input.text, source, budget, token, out downgraded);
    }

    internal static Entry? ConvertFormats(Dictionary<string, byte[]> formats, string primary, string? fallback,
        string source, ImageBudget budget, CancellationToken token, out bool downgraded, bool preferText = false)
    {
        downgraded = false;
        bool file = primary == "public.file-url" || formats.ContainsKey("public.file-url") ||
            formats.ContainsKey(PropertyList.FileNames);
        if (!formats.ContainsKey("public.file-url") && formats.TryGetValue(PropertyList.FileNames, out var legacy))
        {
            // A fallback string may be a title or only the first path.
            if (PropertyList.FileListText(legacy, token) is not { } paths) return null;
            downgraded = true;
            return new Entry(Clip.FromPlainText(paths, source));
        }
        bool link = primary == "public.url";
        if (!file && (formats.TryGetValue(PropertyList.Links, out var list) || formats.TryGetValue(PropertyList.WebKit, out list)))
        {
            var members = PropertyList.ReadLinks(list, token);
            if (members.Length == 0) return null;
            if (formats.ContainsKey("public.url") && ReadText(formats, "public.url") != members[0].Address) return null;
            return NativeLinks(members);
        }
        if (!file && link && formats.TryGetValue(BrowserLinks.Title, out var name) && name.Length <= 8192 &&
            ReadText(formats, "public.url") is string address && ReadText(formats, BrowserLinks.Title) is string title &&
            BrowserLinks.TryLink(address, title) is Bookmark single && single.Title.Length > 0 &&
            NativeLinks([single]) is Entry named) return named;

        Entry? NativeLinks(Bookmark[] members)
        {
            var raw = ReadPlain(formats);
            formats.TryGetValue("public.html", out var page);
            formats.TryGetValue("public.rtf", out var formatted);
            return BrowserLinks.Imported(members, source, raw, page, formatted);
        }
        if (!file && !link && formats.TryGetValue(PdfData.Apple, out var pdf) &&
            (primary is PdfData.Apple or "public.image" || formats.Count == 1))
        {
            if (!PdfData.Complete(pdf)) return null;
            return Entry.FromPdf(pdf, source, PdfData.Apple);
        }
        // colorHex defaults to zero even for items without a color. Require
        // a real representation and never replace the user's explicit text.
        if (!file && !link && (formats.ContainsKey(NativeColor.Apple) || formats.ContainsKey(NativeColor.Gtk)) &&
            !TextTypes.Any(formats.ContainsKey) && !formats.Keys.Any(t => t is "public.url" or "public.rtf" or "public.html"))
        {
            foreach (string type in new[] { NativeColor.Apple, NativeColor.Gtk })
            {
                if (!formats.TryGetValue(type, out var bytes) || NativeColor.Read(type, bytes, token) is not ColorValue color) continue;
                downgraded = true;
                return new Entry(Clip.FromText(color.Hex, source));
            }
        }
        bool image = IsImageType(primary);
        if (!file && !link && !preferText && (image || formats.Keys.Any(IsImageType)))
        {
            var picture = ReadImage(formats, source, budget, token);
            if (picture != null) return picture;
            if (image) return null; // An excerpt/filename is not a substitute for a picture.
        }
        string? text = file ? ReadText(formats, "public.file-url") : link ? ReadText(formats, "public.url") : null;
        text ??= ReadPlain(formats) ?? ReadText(formats, "public.url");
        if (text == null && (file || link || TextTypes.Contains(primary) || primary is "public.rtf" or "public.html" or NativeColor.Apple
            or "public.color" || formats.ContainsKey("public.rtf") || formats.ContainsKey("public.html")))
            text = fallback;
        if (!file && !link && string.IsNullOrWhiteSpace(text) && !TextTypes.Any(formats.ContainsKey))
        {
            formats.TryGetValue("public.html", out var fragment);
            formats.TryGetValue("public.rtf", out var rich);
            var markup = TextFormats.Html(fragment);
            if (StyledText.Recover(markup, rich) is { } recovered)
                return Entry.FromText(recovered.Text, source, recovered.Html, recovered.Rtf);
            if (StyledText.PicturesOnly(markup, rich) is { } pictures)
                return pictures.ToEntry(source, budget.Count, token);
        }
        if (string.IsNullOrWhiteSpace(text) || text!.Length > Clip.MaxCapturedText || text.IndexOf('\0') >= 0) return null;
        Utf8.GetByteCount(text);
        if (file)
        {
            // Never create a shell file-drop object from another machine or
            // probe a path in a database. Keep references usable as text.
            downgraded = true;
            return new Entry(Clip.FromPlainText(text, source));
        }
        formats.TryGetValue("public.html", out var html);
        formats.TryGetValue("public.rtf", out var rtf);
        var entry = text.Length > Clip.MaxText ? new Entry(Clip.FromPlainText(text, source)) :
            Entry.FromText(text, source, TextFormats.Html(html), rtf);
        downgraded = !entry.Item.HasFormatting && (html != null || rtf != null || primary is "public.rtf" or "public.html");
        return entry;
    }
}
