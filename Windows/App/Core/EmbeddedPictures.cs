using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

// Only consider self-contained pictures in the selected fragment. Collect
// bytes and format names first. Decode pixels after exclusions, off the UI
// thread and outside the system clipboard lock. Never follow a URI.
internal sealed class EmbeddedPictures
{
    private readonly List<(RasterKind Kind, byte[] Bytes, string Alt, int Offset)> images = [];
    internal int Offset(int index) => images[index].Offset;
    internal string Alt(int index) => images[index].Alt;
    internal int Count => images.Count;
    private static readonly string[] PngNames = ["PNG", "image/png"];
    private static readonly string[] JpegNames = ["JPEG", "image/jpeg", "image/jpg", "JFIF"];
    internal IEnumerable<string> FormatNames => images.Select(p => p.Kind).Distinct()
        .SelectMany(k => k == RasterKind.Png ? PngNames : JpegNames);

    // Check both rich alternatives, even if only one will be displayed.
    // A picture can also occur outside the selected fragment or behind a
    // malformed/unsupported element. No base64 or pixel decoder runs here.
    internal static (bool HasImages, string[] Formats) Indicators(byte[]? html, byte[]? rtf)
    {
        bool any = false, png = false, jpeg = false;
        if (html != null)
        {
            for (int i = 0; i < html.Length; ++i)
            {
                if ((html[i] | 32) != 'd' || !At(html, i, "data:image/")) continue;
                any = true;
                int start = i + 11;
                png |= At(html, start, "png;");
                jpeg |= At(html, start, "jpeg;") || At(html, start, "jpg;");
                if (png && jpeg) break;
            }
        }
        if (rtf != null && !(png && jpeg))
        {
            for (int i = 0; i < rtf.Length; ++i)
            {
                if (rtf[i] != '\\') continue;
                any |= At(rtf, i + 1, "pict");
                png |= At(rtf, i + 1, "pngblip");
                jpeg |= At(rtf, i + 1, "jpegblip");
                if (png && jpeg) break;
            }
        }
        return (any || png || jpeg, png && jpeg ? [.. PngNames, .. JpegNames] :
            png ? PngNames : jpeg ? JpegNames : []);

        static bool At(byte[] bytes, int position, string value)
        {
            if (position + value.Length > bytes.Length) return false;
            for (int i = 0; i < value.Length; ++i)
            {
                int b = bytes[position + i];
                if (b is >= 'A' and <= 'Z') b += 32;
                if (b != value[i]) return false;
            }
            return true;
        }
    }

    internal void Image(IEnumerable<(string Key, string Value)> attributes, int offset)
    {
        string? source = null, alt = null;
        foreach (var (key, value) in attributes)
        {
            if (key == "srcset" || key == "src" && source != null) throw ImageGroup.Invalid();
            if (key == "src") source = value.Trim();
            if (key == "alt")
            {
                if (alt != null) throw ImageGroup.Invalid();
                alt = WebUtility.HtmlDecode(value).Trim();
            }
        }
        if (source == null) throw ImageGroup.Invalid();
        int comma = source.IndexOf(',');
        if (comma is < 1 or > 32) throw ImageGroup.Invalid();
        var kind = source.Substring(0, comma).ToLowerInvariant() switch
        {
            "data:image/png;base64" => RasterKind.Png,
            "data:image/jpeg;base64" or "data:image/jpg;base64" => RasterKind.Jpeg,
            _ => throw ImageGroup.Invalid()
        };
        Add(kind, Convert.FromBase64String(source.Substring(comma + 1)), alt ?? "", offset);
    }

    // Chromium supplies the selected images' alt values as CF_UNICODETEXT.
    // Require a complete match. Unrelated text, even one extra character,
    // must remain a text clip. Separators may be whitespace or absent.
    internal bool MatchesLabels(string text)
    {
        int current = 0;
        foreach (var (_, _, alt, _) in images)
        {
            while (current < text.Length && char.IsWhiteSpace(text[current])) ++current;
            if (alt.Length > text.Length - current || string.CompareOrdinal(text, current, alt, 0, alt.Length) != 0)
                return false;
            current += alt.Length;
        }
        while (current < text.Length && char.IsWhiteSpace(text[current])) ++current;
        return current == text.Length;
    }

    internal static bool HasImageTag(byte[] html)
    {
        for (int i = 0; i + 4 < html.Length; ++i)
            if (html[i] == '<' && (html[i + 1] | 32) == 'i' && (html[i + 2] | 32) == 'm' &&
                (html[i + 3] | 32) == 'g' && html[i + 4] is 9 or 10 or 12 or 13 or 32) return true;
        return false;
    }

    internal static bool HasPict(byte[] rtf)
    {
        for (int i = 0; i + 5 < rtf.Length; ++i)
            if (rtf[i] == '{' && rtf[i + 1] == '\\' && rtf[i + 2] == 'p' && rtf[i + 3] == 'i' &&
                rtf[i + 4] == 'c' && rtf[i + 5] == 't') return true;
        return false;
    }

    // Parse the narrow, hex-encoded PNG/JPEG pict subset. A pict is its
    // own destination. Return with the closing brace still on the input,
    // so the ordinary RTF reader restores the surrounding text state.
    internal void Pict(byte[] data, ref int index, int end, int offset)
    {
        int i = index, fields = 0;
        RasterKind kind = RasterKind.Unknown;
        while (i < end)
        {
            if (Space(data[i])) { ++i; continue; }
            if (data[i] != '\\') break;
            if (++fields > 48) throw ImageGroup.Invalid();
            int from = ++i;
            while (i < end && data[i] is >= 97 and <= 122) ++i;
            if (i == from || i - from > 24) throw ImageGroup.Invalid();
            string word = Encoding.ASCII.GetString(data, from, i - from);
            if (word is "pngblip" or "jpegblip")
            {
                if (kind != RasterKind.Unknown) throw ImageGroup.Invalid();
                kind = word == "pngblip" ? RasterKind.Png : RasterKind.Jpeg;
                continue;
            }
            if (word is not ("picw" or "pich" or "picwgoal" or "pichgoal" or "picscalex" or "picscaley" or
                "piccropl" or "piccropr" or "piccropt" or "piccropb" or "bliptag" or "blipupi")) throw ImageGroup.Invalid();
            if (i < end && data[i] == '-') ++i;
            int digits = i;
            while (i < end && data[i] is >= 48 and <= 57) ++i;
            if (digits == i || i - digits > 10) throw ImageGroup.Invalid();
        }
        if (kind == RasterKind.Unknown) throw ImageGroup.Invalid();
        using var buffer = new MemoryStream();
        int high = -1;
        for (; i < end && data[i] != '}'; ++i)
        {
            byte b = data[i];
            if (Space(b)) continue;
            int value = b switch
            {
                >= 48 and <= 57 => b - 48,
                >= 65 and <= 70 => b - 55,
                >= 97 and <= 102 => b - 87,
                _ => throw ImageGroup.Invalid()
            };
            if (high == -1) high = value;
            else { buffer.WriteByte((byte)((high << 4) | value)); high = -1; }
        }
        if (i == end || high != -1) throw ImageGroup.Invalid();
        Add(kind, buffer.ToArray(), "", offset);
        index = i;

        static bool Space(byte b) => b is 9 or 10 or 13 or 32;
    }

    private void Add(RasterKind kind, byte[] bytes, string alt, int offset)
    {
        if (Count == ImageGroup.Limit) throw ImageGroup.TooLarge();
        if (Raster.Identify(bytes) != kind || (kind == RasterKind.Png
                ? bytes.Length < 45 || BitConverter.ToUInt32(bytes, bytes.Length - 8) != 0x444E4549 ||
                    BitConverter.ToUInt32(bytes, bytes.Length - 4) != 0x826042AE
                : bytes[bytes.Length - 2] != 0xFF || bytes[bytes.Length - 1] != 0xD9))
            throw ImageGroup.Invalid();
        images.Add((kind, bytes, alt, offset));
    }

    internal Entry? ToEntry(string source, Action<long>? budget = null, CancellationToken token = default)
    {
        try
        {
            long total = 0;
            foreach (var (_, bytes, _, _) in images)
            {
                token.ThrowIfCancellationRequested();
                var (width, height) = Pictures.Dimensions(bytes);
                long pixels = (long)width * height;
                budget?.Invoke(pixels);
                if ((total += pixels) > PictureDocument.MaxPixels) return null;
            }
            IEnumerable<byte[]> Frames()
            {
                foreach (var (kind, bytes, _, _) in images)
                {
                    token.ThrowIfCancellationRequested();
                    yield return Raster.ToPng(bytes, kind);
                }
            }
            if (Count > 1) return ImageGroup.Create(Frames(), source, token);
            byte[] png = Frames().Single();
            return new Entry(Clip.FromImage(png, source), png);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or
            FileFormatException or NotSupportedException or COMException or OverflowException) { return null; }
    }
}

internal sealed partial class StyledText
{
    internal static EmbeddedPictures? PicturesOnly(byte[]? html, byte[]? rtf)
    {
        var images = new EmbeddedPictures();
        try
        {
            if (TextFormats.Fragment(TextFormats.NormalizeHtml(html)) is { } fragment)
            {
                var markup = new UTF8Encoding(false, true).GetString(fragment);
                var body = ParseHtml(markup, recover: true, pictures: images).Text;
                if (!string.IsNullOrWhiteSpace(body)) return null;
                if (images.Count != 0) return images;
            }
            if (TextFormats.NormalizeRtf(rtf) is { } document)
            {
                var body = ParseRtf(document, strict: true, pictures: images).Text;
                if (!string.IsNullOrWhiteSpace(body)) return null;
                if (images.Count != 0) return images;
            }
            return null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or OverflowException or FormatException)
        { return null; }
    }
}
