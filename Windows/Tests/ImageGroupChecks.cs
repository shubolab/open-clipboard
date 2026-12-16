using System;
using System.IO;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckImageGroups(string root)
    {
        byte[] first = Pixels(), second = Pictures.AsPng(SampleBitmap());
        Entry Sample() => ImageGroup.Create([first, second, first], "camera");
        var example = Sample();
        var payload = example.Attachment!;
        var item = example.Item;
        Check(item is { IsImageGroup: true, ImageCount: 3, Width: 2, Height: 1, Kind: Kind.Image } &&
            example.Image!.SequenceEqual(first) && example.Frame(2).Image!.SequenceEqual(first) &&
            example.Frame(1).Item.Width == SampleBitmap().PixelWidth, "group has one cover, distinct sizes and repetitions");
        Check(!item.MatchesImage(first) && item.MatchesGroup(payload) && item.TotalBytes == payload.Length &&
            item.Digest != ImageGroup.Create([first, first, second], "camera").Item.Digest &&
            item.Digest != Clip.FromImage(first, "camera").Digest, "identity includes all bytes in order");
        var index = Clip.Deserialize(item.Serialize(), 93, DateTime.UtcNow.Ticks, true);
        Check(index.IsImageGroup && index.ImageCount == 3 && index.Digest == item.Digest &&
            index.Thumbnail!.SequenceEqual(item.Thumbnail!) && index.Cost == payload.Length, "summary without loading group");
        Check(Clip.FromImage(first, "camera").ImageCount == 1 && Text("text").Item.ImageCount == 0,
            "no count for unrelated clips");
        Fails<InvalidDataException>(() => example.Frame(3), "past last group frame");
        Fails<InvalidDataException>(() => example.PictureBytes(-1), "negative group frame");
        Fails<InvalidDataException>(() => ImageGroup.Create([first], "camera"), "no singleton bundle");
        Fails<InvalidDataException>(() => ImageGroup.Create([first, EncodedRaster(RasterKind.Jpeg)], "camera"), "reject non-PNG");
        Fails<InvalidDataException>(() => ImageGroup.Create(Enumerable.Repeat(first, 65), "camera"), "reject excess images");
        Fails<InvalidDataException>(() => ImageGroup.Create([first, new byte[Clip.MaxImage]], "camera"), "reject oversized group");
        Fails<OperationCanceledException>(() => ImageGroup.Create([first, second], "camera", new CancellationToken(true)), "cancel group");
        byte[] bad = payload.ToArray();
        bad[bad.Length / 2] ^= 1;
        Fails<InvalidDataException>(() => new Entry(item, bad).Frame(0), "changed later bytes invalidate the cover");
        foreach (int pos in new[] { 0, 4, 8, 12, 12 + first.Length })
        {
            bad = payload.ToArray();
            BitConverter.GetBytes(int.MaxValue).CopyTo(bad, pos);
            Fails<InvalidDataException>(() => Clip.FromGroup(bad, "camera"), "corrupt frame descriptor");
        }
        Fails<InvalidDataException>(() => Clip.FromGroup([.. payload, 0], "camera"), "reject trailing bytes");
        Fails<InvalidDataException>(() => Clip.FromGroup(payload.Take(payload.Length - 1).ToArray(), "camera"), "reject truncated last frame");
        var group = new ClipGroup("参考图");
        string folder = Path.Combine(root, "history");
        long id;
        using (var history = new History(folder))
        {
            history.SaveGroup(group);
            id = history.Add(example, group.Key).Id;
            history.Rename(id, "街角的风景");
            history.SetMembership([id], "Pinned");
            Check(history.Add(Sample()).Id == id && history.Items.Length == 1, "group copied again keeps identity");
            Check(history.OpenImage(id, item.Digest, 1).PixelWidth == SampleBitmap().PixelWidth, "original resolution by page");
            Fails<InvalidOperationException>(() => history.OpenImage(id, item.Digest, 3), "page index checked");
            var edited = history.EditImage(id, item.Digest, second, 2);
            Check(edited.Id == id && edited.IsImageGroup && edited.Digest != item.Digest && edited.Pinned &&
                edited.Title == "街角的风景" && edited.Groups.Contains(group.Key) && edited.Thumbnail!.SequenceEqual(item.Thumbnail!),
                "edit one image without changing cover, group membership, title or id");
            var changed = history.Get(id);
            Check(changed.PictureBytes(0).SequenceEqual(first) && changed.PictureBytes(1).SequenceEqual(second) &&
                changed.PictureBytes(2).SequenceEqual(second), "only chosen frame changes");
            Fails<InvalidOperationException>(() => history.EditImage(id, item.Digest, second, 0), "stale group edit rejected across pages");
            var duplicate = history.Add(ImageGroup.Create([second, second, second], "camera"));
            Fails<InvalidOperationException>(() => history.EditImage(id, edited.Digest, second, 0), "conflict with another entire group");
            history.Delete(duplicate.Id);
            var next = history.EditImage(id, edited.Digest, second, 0);
            Check(next.Width == SampleBitmap().PixelWidth && next.Thumbnail!.SequenceEqual(Clip.FromImage(second, "camera").Thumbnail!),
                "changing first page refreshes cover metadata");
            var removed = history.Delete(id);
            history.Restore(removed);
            Check(history.Get(id).Item.Digest == next.Digest, "group undo");
        }
        using var reopened = new History(folder);
        var saved = reopened.Get(id);
        Check(saved.Item is { Pinned: true, ImageCount: 3, Title: "街角的风景" } &&
            Enumerable.Range(0, 3).All(i => saved.PictureBytes(i).SequenceEqual(second)), "encrypted group reload");
        using var stream = new MemoryStream();
        reopened.WriteArchive(stream);
        Check(stream.ToArray()[6] == 9, "new minimum reader only for image groups");
        stream.Position = 0;
        using var restored = new History(Path.Combine(root, "target"));
        restored.ImportArchive(ArchiveFile.Read(stream));
        var copy = restored.Items.Single();
        Check(copy.IsImageGroup && copy.Digest == saved.Item.Digest && copy.Title == saved.Item.Title && copy.Pinned &&
            restored.Get(copy.Id).Attachment!.SequenceEqual(saved.Attachment!), "full group and annotations survive archive import");
    }
}
