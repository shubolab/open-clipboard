using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

// A self-contained Windows paste. Edited clips go through the considerably
// smaller TextFormats storage limit. No references to temporary files.
internal sealed class PictureDocument(string text, byte[] html, byte[] rtf)
{
    internal string Text { get; } = text;
    internal byte[] Html { get; } = html;
    internal byte[] Rtf { get; } = rtf;

    internal const int MaxImages = 64, MaxBytes = 24 * 1024 * 1024;
    internal const int MaxPixels = 96_000_000;

    internal static bool Supports(Clip[] rows) => (rows.Length > 1 || rows.Length == 1 && rows[0].IsImageGroup) &&
        rows.Any(c => c.Kind == Kind.Image) &&
        rows.All(c => c.Kind == Kind.Image || c.Editable);

    internal static PictureDocument Create(Clip[] rows, Func<Clip, Entry> load, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(rows)) throw new InvalidOperationException(Words.IllustratedOnly);
        var images = rows.Where(c => c.Kind == Kind.Image).ToArray();
        if (images.Sum(c => c.ImageCount) > MaxImages || images.Sum(c => (long)c.PngBytes) > MaxBytes ||
            images.Sum(c => (long)c.Width * c.Height) > MaxPixels)
            throw new InvalidOperationException(Words.EmbeddedImageLimit);
        if (rows.Length * 2L + rows.Sum(c => c.Editable ? (long)c.Text.Length : 0) > Clip.MaxText + 2)
            throw new InvalidOperationException(Words.EmbeddedTextLimit);

        var text = new StringBuilder();
        var blocks = new List<StyledText?>();
        var pictures = new List<Figure>();
        int runs = 0;
        long pixels = 0;
        foreach (var clip in rows)
        {
            token.ThrowIfCancellationRequested();
            var entry = load(clip);
            if (blocks.Count > 0) text.Append("\r\n");
            if (clip.Kind == Kind.Image)
            {
                if (entry.Item.Digest != clip.Digest) throw new InvalidDataException(Words.SelectImageAgain);
                for (int page = 0; page < clip.ImageCount; ++page)
                {
                    token.ThrowIfCancellationRequested();
                    var png = entry.PictureBytes(page);
                    if (Raster.Identify(png) != RasterKind.Png) throw new InvalidDataException(Words.SelectImageAgain);
                    var (width, height) = Pictures.Dimensions(png);
                    if (page == 0 && (width != clip.Width || height != clip.Height))
                        throw new InvalidDataException(Words.SelectImageAgain);
                    if ((pixels += (long)width * height) > MaxPixels) throw new InvalidOperationException(Words.EmbeddedImageLimit);
                    string label = string.Format(System.Globalization.CultureInfo.InvariantCulture, Words.ImageMarker, width, height);
                    if (page > 0) text.Append("\r\n");
                    text.Append(label);
                    blocks.Add(null);
                    pictures.Add(new Figure(width, height, label, png));
                }
            }
            else
            {
                var block = StyledText.Read(entry);
                text.Append(block.Text);
                blocks.Add(block);
                runs += block.Pieces.Count;
            }
            if (text.Length > Clip.MaxText) throw new InvalidOperationException(Words.EmbeddedTextLimit);
            if (runs + blocks.Count - 1 > StyledText.MaxPieces)
                throw new InvalidDataException(Words.StyleCount);
        }

        return Render(text.ToString(), blocks, pictures, true, token);
    }

    internal static PictureDocument FromInline(InlineDocument value, CancellationToken token, bool retainAlt = false)
    {
        var blocks = new List<StyledText?>();
        var pictures = new List<Figure>();
        var plain = new StringBuilder();
        int next = 0;
        long total = 0, pixels = 0;
        void TextUntil(int end)
        {
            if (end <= next) return;
            var slice = value.Value.Slice(next, end - next);
            blocks.Add(slice);
            plain.Append(slice.Text);
        }
        foreach (var image in value.Images)
        {
            token.ThrowIfCancellationRequested();
            if (pictures.Count >= MaxImages || (total += image.Png.Length) > MaxBytes ||
                (pixels += (long)image.Width * image.Height) > MaxPixels)
                throw new InvalidOperationException(Words.EmbeddedImageLimit);
            TextUntil(image.Start);
            string label = retainAlt && image.Alt.Length != 0 && image.Alt.IndexOfAny(['\r', '\n', '\0', '\uFFFC']) < 0
                ? image.Alt : string.Format(System.Globalization.CultureInfo.InvariantCulture, Words.ImageMarker, image.Width, image.Height);
            pictures.Add(new Figure(image.Width, image.Height, label, image.Png));
            blocks.Add(null);
            plain.Append(label);
            next = image.Start + image.Length;
        }
        TextUntil(value.Value.Text.Length);
        if (plain.Length > Clip.MaxText) throw new InvalidOperationException(Words.EmbeddedTextLimit);
        return Render(plain.ToString(), blocks, pictures, false, token);
    }

    private static PictureDocument Render(string text, List<StyledText?> blocks, List<Figure> pictures, bool separate,
        CancellationToken token)
    {
        var htmlPositions = new List<int>();
        var rtfPositions = new List<int>();
        var (html, rtf) = StyledText.RenderDocument(blocks, htmlPositions, rtfPositions, separate);
        token.ThrowIfCancellationRequested();
        byte[] body = TextFormats.WriteHtml(Encoding.UTF8.GetByteCount(html) + pictures.Sum(p => p.HtmlLength),
            (bytes, start) => Fill(html, htmlPositions, pictures, bytes, start, true, token), 36 * 1024 * 1024)
            ?? throw new InvalidDataException(Words.DocumentLimit);
        var rich = new byte[rtf.Length + pictures.Sum(p => p.RtfLength)];
        Fill(rtf, rtfPositions, pictures, rich, 0, false, token);
        return new PictureDocument(text, body, rich);
    }

    private static void Fill(string source, List<int> positions, List<Figure> images, byte[] buffer,
        int offset, bool html, CancellationToken token)
    {
        if (positions.Count != images.Count) throw new InvalidDataException(Words.MergeImagesError);
        int start = 0;
        for (int i = 0; i < images.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            offset += Encoding.UTF8.GetBytes(source, start, positions[i] - start, buffer, offset);
            start = positions[i];
            offset = images[i].Write(buffer, offset, html, token);
        }
        Encoding.UTF8.GetBytes(source, start, source.Length - start, buffer, offset);
    }

    private sealed class Figure(int width, int height, string label, byte[] png)
    {
        // Use intrinsic dimensions. A host may constrain just one axis, e.g.
        // max-height on all images. Two fixed dimensions distort such pastes.
        private readonly byte[] tag = Encoding.UTF8.GetBytes(
            $"<img alt=\"{System.Net.WebUtility.HtmlEncode(label)}\" style=\"max-width:100%;width:auto;height:auto\" src=\"data:image/png;base64,");
        private readonly byte[] pict = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $@"{{\pict\pngblip\picw{width}\pich{height}\picwgoal{width * 15}\pichgoal{height * 15} "));
        internal int HtmlLength => tag.Length + 4 * ((png.Length + 2) / 3) + 2;
        internal int RtfLength => pict.Length + png.Length * 2 + 1;

        // The chunk size is divisible by three. Only the last Base64 chunk
        // can need padding. Avoid large intermediate strings in either format.
        internal int Write(byte[] bytes, int offset, bool html, CancellationToken token)
        {
            const int chunk = 24 * 1024;
            const string hex = "0123456789abcdef";
            byte[] header = html ? tag : pict;
            header.CopyTo(bytes, offset);
            offset += header.Length;
            for (int i = 0; i < png.Length; i += chunk)
            {
                token.ThrowIfCancellationRequested();
                int take = Math.Min(chunk, png.Length - i);
                if (html)
                {
                    string data = Convert.ToBase64String(png, i, take);
                    offset += Encoding.ASCII.GetBytes(data, 0, data.Length, bytes, offset);
                }
                else for (int j = i; j < i + take; ++j)
                {
                    bytes[offset++] = (byte)hex[png[j] >> 4];
                    bytes[offset++] = (byte)hex[png[j] & 15];
                }
            }
            if (html) bytes[offset++] = (byte)'"';
            bytes[offset++] = (byte)(html ? '>' : '}');
            return offset;
        }
    }
}
