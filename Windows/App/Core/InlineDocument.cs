using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

// A placement covers the browser's optional alt text in the authoritative
// UTF-16 string. Pictures with no plain counterpart are zero-width anchors.
// Offsets, including CRLF and surrogate pairs, always refer to Value.Text.
internal sealed class InlinePicture(int start, int length, string alt, byte[] png, int width, int height)
{
    internal int Start { get; } = start;
    internal int Length { get; } = length;
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal string Alt { get; } = alt;
    internal bool UsableAlt => Alt.Length != 0 && Alt.IndexOfAny(['\r', '\n', '\0', '\uFFFC']) < 0;
    internal byte[] Png { get; } = png;
    internal InlinePicture Shift(int delta) => new(Start + delta, Length, Alt, Png, Width, Height);
    internal InlinePicture AtSymbol(int position) => new(position, 1, Alt, Png, Width, Height);
}

internal sealed class InlineDocument(StyledText value, InlinePicture[] pictures, bool omittedImages = false)
{
    internal StyledText Value { get; } = value;
    internal InlinePicture[] Images { get; } = pictures;
    internal bool OmittedImages { get; } = omittedImages;
    internal int Count => Images.Length;
    internal InlineDocument Slice(int start, int length, Func<InlinePicture, bool> selected)
    {
        var images = Images.Where(selected).ToArray();
        int end = start + length;
        if (images.Any(p => p.Start < start || p.Start + p.Length > end)) throw new InvalidDataException(Words.ReopenClip);
        return new InlineDocument(Value.Slice(start, length), images.Select(p => p.Shift(-start)).ToArray());
    }

    internal bool OnlyPictures => Value.Text.Length == Images.Sum(i => i.Length);

    internal static InlineDocument FromPictures(Entry entry, CancellationToken token)
    {
        if (entry.Item.Kind != Kind.Image) throw new InvalidDataException(Words.InvalidImage);
        var text = new StyledText.Builder();
        var images = new InlinePicture[entry.Item.ImageCount];
        for (int i = 0; i < images.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            if (i != 0) text.Add("\r\n");
            byte[] png = entry.PictureBytes(i);
            if (Raster.Identify(png) != RasterKind.Png) throw new InvalidDataException(Words.SelectImageAgain);
            var (width, height) = Pictures.Dimensions(png);
            images[i] = new InlinePicture(text.Length, 1, "", png, width, height);
            text.Add("\uFFFC");
        }
        return new InlineDocument(text.Build(), images);
    }

    // The editor uses one object symbol per image. Offsets, not symbol
    // values, distinguish real images from a literal U+FFFC typed by a user.
    internal InlineDocument Symbols()
    {
        if (Count == 0) return this;
        var output = new StyledText.Builder();
        int start = 0;
        var images = new InlinePicture[Count];
        for (int i = 0; i < Count; ++i)
        {
            var picture = Images[i];
            if (picture.Start > start) output.Add(Value.Slice(start, picture.Start - start));
            images[i] = picture.AtSymbol(output.Length);
            output.Add("\uFFFC");
            start = picture.Start + picture.Length;
        }
        if (start < Value.Text.Length) output.Add(Value.Slice(start, Value.Text.Length - start));
        return new InlineDocument(output.Build(), images);
    }

    internal bool SameAs(InlineDocument other) => Value.SameAs(other.Value) && Count == other.Count &&
        Images.Zip(other.Images, (a, b) => a.Start == b.Start && a.Length == b.Length &&
            a.Alt == b.Alt && (ReferenceEquals(a.Png, b.Png) || a.Png.SequenceEqual(b.Png))).All(match => match);

    internal Entry Encode(string source)
    {
        if (Count == 0) return Value.Encode(source);
        if (Images.Sum(p => (long)p.Png.Length) * 4 / 3 >= TextFormats.Limit)
            throw new InvalidDataException(Words.LargeRich);
        var output = PictureDocument.FromInline(this, default, retainAlt: true);
        // TextFormats can legitimately keep only the plain representation
        // during passive capture. That would silently lose an edited image.
        if (output.Html.Length >= TextFormats.Limit) throw new InvalidDataException(Words.LargeRich);
        var entry = Entry.FromText(output.Text, source, output.Html, output.Rtf);
        var roundTrip = StyledText.ReadInline(entry).Symbols();
        if (roundTrip.Count != Count || roundTrip.Value.Text != Value.Text ||
            roundTrip.Images.Where((p, i) => p.Start != Images[i].Start || !p.Png.SequenceEqual(Images[i].Png)).Any())
            throw new InvalidDataException(Words.ImageSaveFailed);
        return entry;
    }
}

internal sealed partial class StyledText
{
    internal static InlineDocument ReadInline(Entry entry, CancellationToken token = default, Action<long>? pixelBudget = null)
    {
        bool omitted = false;
        if (entry.Item.HasFormatting && entry.Attachment != null)
        {
            var (html, rtf) = TextFormats.Unpack(entry.Attachment);
            if (html != null && EmbeddedPictures.HasImageTag(html) && TextFormats.Fragment(html) is { } fragment)
            {
                omitted = true;
                if (TryDocument(p => ParseHtml(new UTF8Encoding(false, true).GetString(fragment), pictures: p)) is { } document)
                    return document;
            }
            if (rtf != null && EmbeddedPictures.HasPict(rtf))
            {
                omitted = true;
                if (TryDocument(p => ParseRtf(rtf, strict: true, pictures: p)) is { } formatted) return formatted;
            }
        }
        return new InlineDocument(Read(entry).WindowsLines(), [], omitted);

        InlineDocument? TryDocument(Func<EmbeddedPictures, StyledText> parse)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var pictures = new EmbeddedPictures();
                var raw = parse(pictures);
                if (pictures.Count == 0) return null;
                string text = Plain(entry.Item.Text).WindowsLines().Text;
                var placements = new List<(int Start, int Length)>();
                StyledText aligned;
                try { aligned = raw.Align(text, (at, index) => Locate(at, index, false)); }
                catch (InvalidDataException)
                {
                    // Chrome inserts alt strings for selected images. Other
                    // apps may use an object replacement character instead.
                    placements.Clear();
                    aligned = raw.Align(text, (at, index) => Locate(at, index, true));
                }
                if (placements.Count != pictures.Count || aligned.Text != text) return null;

                int Locate(int at, int index, bool labels)
                {
                    while (placements.Count < pictures.Count && pictures.Offset(placements.Count) == at)
                    {
                        int width = 0;
                        if (labels && index < text.Length)
                        {
                            int start = index;
                            while (start < text.Length && char.IsWhiteSpace(text[start])) ++start;
                            string label = pictures.Alt(placements.Count);
                            if (start < text.Length && text[start] == '\uFFFC') width = 1;
                            else if (label.Length > 0 && label.Length <= text.Length - start &&
                                string.CompareOrdinal(text, start, label, 0, label.Length) == 0) width = label.Length;
                            if (width > 0) index = start;
                        }
                        // Never break the surrogate pair or place an image
                        // between the two halves of a Windows line ending.
                        if (index > 0 && index < text.Length &&
                            (char.IsSurrogatePair(text, index - 1) || text[index - 1] == '\r' && text[index] == '\n'))
                            throw new InvalidDataException();
                        placements.Add((index, width));
                        index += width;
                    }
                    return index;
                }

                var group = pictures.ToEntry(entry.Item.Source, pixelBudget, token);
                if (group == null) return null;
                var images = new InlinePicture[placements.Count];
                for (int i = 0; i < images.Length; ++i)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = group.PictureBytes(i);
                    var (width, height) = Pictures.Dimensions(bytes);
                    var (start, length) = placements[i];
                    images[i] = new InlinePicture(start, length, pictures.Alt(i), bytes, width, height);
                }
                return new InlineDocument(aligned, images);
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException or FormatException)
            { return null; }
        }
    }
}
