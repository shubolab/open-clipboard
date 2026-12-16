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
            !entry.Item.IsImageGroup && (entry.Image == null || !expected.MatchesImage(entry.Image)))
            throw new InvalidDataException(Words.SelectImageAgain);
        if (entry.Item.IsImageGroup) _ = entry.Group;
        return entry;
    }

    private Clip EditableImage(long id, string expected, int index)
    {
        var current = Find(items, id);
        if (current.Kind != Kind.Image || current.Digest != expected ||
            index < 0 || index >= current.ImageCount)
            throw new InvalidOperationException(Words.ReopenImage);
        if (index == 0) MarkupPage.Validate(current.Width, current.Height);
        return current;
    }

    internal BitmapSource OpenImage(long id, string digest, int index = 0)
    {
        EditableImage(id, digest, index);
        var bytes = Get(id).PictureBytes(index);
        var (width, height) = Pictures.Dimensions(bytes);
        MarkupPage.Validate(width, height);
        return Pictures.Decode(bytes);
    }

    internal Clip EditImage(long id, string digest, byte[] bytes, int index = 0)
    {
        var old = EditableImage(id, digest, index);
        if (Settings.ItemMiB > 0 && bytes.Length > Settings.ItemMiB * 1024L * 1024L)
            throw new InvalidDataException(Words.EditedImageLimit);
        if (bytes.Length > Clip.MaxImage) throw new InvalidDataException(Words.ImageTooBig);
        var (width, height) = Pictures.Dimensions(bytes);
        MarkupPage.Validate(width, height);
        var replacement = old.IsImageGroup ? Get(id).Group!.Replace(index, bytes, old.Source) :
            new Entry(Clip.FromImage(bytes, old.Source), bytes);
        if (Settings.ItemMiB > 0 && replacement.Item.Cost > Settings.ItemMiB * 1024L * 1024L)
            throw new InvalidDataException(Words.EditedImageLimit);
        var edited = replacement.Item.With(id, old.CopiedUtc, old.Pinned,
            sample: false, title: old.Title, groups: old.Groups, hidden: old.Hidden);
        if (edited.Digest == old.Digest) return old;
        if (items.Any(c => c.Id != id && c.Digest == edited.Digest))
            throw new InvalidOperationException(Words.DuplicateImage);
        Change(list =>
        {
            Replace(list, old, edited);
            if (OverBudget(list)) throw new InvalidOperationException(Words.ImageStorageFull);
            db.Execute("UPDATE history SET image=? WHERE id=?", Protect(replacement.Attachment!), id);
        });
        return edited;
    }
}
