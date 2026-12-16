using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    internal bool ImagesUnchanged(Clip[] expected)
    {
        var current = Resolve(expected.Select(c => c.Id).ToArray());
        return current.All(c => c.Kind == Kind.Image) &&
            current.Select(c => c.Digest).SequenceEqual(expected.Select(c => c.Digest));
    }

    internal Entry PictureForPaste(Clip expected)
    {
        var entry = Get(expected.Id);
        if (entry.Item.Kind != Kind.Image || entry.Item.Digest != expected.Digest ||
            entry.Image == null || !expected.MatchesImage(entry.Image))
            throw new InvalidDataException(Words.SelectImageAgain);
        return entry;
    }

    private Clip EditableImage(long id, string expected)
    {
        var current = Find(items, id);
        if (current.Kind != Kind.Image || current.Digest != expected)
            throw new InvalidOperationException(Words.ReopenImage);
        MarkupPage.Validate(current.Width, current.Height);
        return current;
    }

    internal BitmapSource OpenImage(long id, string digest)
    {
        EditableImage(id, digest);
        var bytes = Get(id).Image!;
        var (width, height) = Pictures.Dimensions(bytes);
        MarkupPage.Validate(width, height);
        return Pictures.Decode(bytes);
    }

    internal Clip EditImage(long id, string digest, byte[] bytes)
    {
        var old = EditableImage(id, digest);
        if (Settings.ItemMiB > 0 && bytes.Length > Settings.ItemMiB * 1024L * 1024L)
            throw new InvalidDataException(Words.EditedImageLimit);
        if (bytes.Length > Clip.MaxImage) throw new InvalidDataException(Words.ImageTooBig);
        var (width, height) = Pictures.Dimensions(bytes);
        MarkupPage.Validate(width, height);
        var edited = Clip.FromImage(bytes, old.Source).With(id, old.CopiedUtc, old.Pinned,
            sample: false, title: old.Title, groups: old.Groups, hidden: old.Hidden);
        if (edited.Digest == old.Digest) return old;
        if (items.Any(c => c.Id != id && c.Digest == edited.Digest))
            throw new InvalidOperationException(Words.DuplicateImage);
        Change(list =>
        {
            Replace(list, old, edited);
            if (OverBudget(list)) throw new InvalidOperationException(Words.ImageStorageFull);
            db.Execute("UPDATE history SET image=? WHERE id=?", Protect(bytes), id);
        });
        return edited;
    }
}
