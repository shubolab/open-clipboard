using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace OpenClipboard.Core;

// Assemble one document in displayed order, keeping positions relative to
// the UTF-16 string, including any captions supplied by the original apps.
internal sealed class InlineBatch
{
    private readonly StyledText.Builder text = new();
    private readonly List<InlinePicture> images = [];
    private long bytes, pixels;
    private int rows;
    internal bool HasPictures => images.Count > 0;

    internal void Append(Entry entry, bool plain, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Item.Kind == Kind.Image)
        {
            var pictures = InlineDocument.FromPictures(entry, token);
            if (pictures.Images[0].Width != entry.Item.Width || pictures.Images[0].Height != entry.Item.Height)
                throw new InvalidDataException(Words.SelectImageAgain);
            Append(pictures, plain, token);
            return;
        }

        // Preserve non-image text exactly, including original line endings.
        // Only a document containing inline pictures needs Windows offsets.
        if (entry.Item.HasFormatting && entry.Attachment is byte[] data &&
            (EmbeddedPictures.HasImageTag(data) || EmbeddedPictures.HasPict(data)))
        {
            var document = StyledText.ReadInline(entry, token);
            if (document.Count > 0)
            {
                Append(document, plain, token);
                return;
            }
        }
        if (rows++ > 0) text.Add("\r\n");
        text.Add(plain ? StyledText.Plain(TextOutput.Plain(entry.Item)) : StyledText.Read(entry));
    }

    internal void Append(InlineDocument block, bool plain, CancellationToken token)
    {
        if (rows++ > 0) text.Add("\r\n");
        foreach (var picture in block.Images)
        {
            token.ThrowIfCancellationRequested();
            if (images.Count >= PictureDocument.MaxImages ||
                (bytes += picture.Png.Length) > PictureDocument.MaxBytes ||
                (pixels += (long)picture.Width * picture.Height) > PictureDocument.MaxPixels)
                throw new InvalidOperationException(Words.EmbeddedImageLimit);
            images.Add(picture.Shift(text.Length));
        }
        text.Add(plain ? StyledText.Plain(block.Value.Text) : block.Value);
    }

    internal InlineDocument Build() => new(text.Build(), images.ToArray());
}
