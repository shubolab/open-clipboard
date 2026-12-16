using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.Platform;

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
        Check(index.FrameSize(0) == first.Length && index.FrameSize(1) == second.Length &&
            Exports.FileBytes(index) == 2 * first.Length + second.Length, "frame lengths survive indexing");
        var original = new StoredFormats(example);
        Check(original.Formats.Length == 3 && original.Formats.All(f => f.Image && f.Name == "PNG") &&
            original.SizeOf(original.Formats[1]) == second.Length &&
            original.Read(original.Formats[1]).Picture?.PixelWidth == SampleBitmap().PixelWidth,
            "inspect original PNGs independently");
        using var json = new MemoryStream();
        original.Export(json);
        string text = Encoding.UTF8.GetString(json.ToArray()).Replace("\\/", "/");
        Check(text.StartsWith("[[{") && text.EndsWith("}]]") && text.Split([Convert.ToBase64String(first)],
            StringSplitOptions.None).Length == 3 && text.Contains(Convert.ToBase64String(second)),
            "Mac-compatible array per original item");
        using var display = History.Demo([]);
        var groupClip = display.Add(Sample());
        var note = display.Add(Text("山色"));
        var single = display.Add(new Entry(Clip.FromImage(second, "editor"), second));
        var output = display.PrepareOutput([groupClip.Id], false, false, default);
        var rendered = Encoding.UTF8.GetString(output.Document!.Html);
        Check(output.Value == null && rendered.Split(["<img "], StringSplitOptions.None).Length == 4 &&
            rendered.IndexOf(Convert.ToBase64String(first), StringComparison.Ordinal) <
            rendered.IndexOf(Convert.ToBase64String(second), StringComparison.Ordinal) &&
            Encoding.ASCII.GetString(output.Document.Rtf).Split(["\\pngblip"], StringSplitOptions.None).Length == 4,
            "single group emits three ordered pictures in both HTML and RTF");
        var mixed = display.PrepareOutput([note.Id, groupClip.Id, single.Id], true, false, default);
        Check(mixed.Document!.Text.StartsWith("山色\r\n") && mixed.Document.Text.Split('\n').Length == 5,
            "plain mode keeps embedded images and per-image captions");
        var target = ImageSetExport.Save(root, [groupClip, single], c => display.Get(c.Id), () => true, default);
        var result = Directory.GetFiles(target).OrderBy(f => f).Select(File.ReadAllBytes).ToArray();
        Check(result.Length == 4 && result.Select((p, i) => p.SequenceEqual(i % 2 == 0 ? first : second)).All(ok => ok),
            "folder export flattens groups and preserves duplicates");
        Fails<InvalidOperationException>(() => Exports.Save(example, Path.Combine(root, "unwanted.png"), false),
            "single-image export cannot drop other pages");
        var pages = EncodedRaster(RasterKind.Tiff);
        var before = pages.ToArray();
        var extracted = TiffPages.AllInWorker(pages).ToArray();
        Check(extracted.Length == 2 && Pictures.Dimensions(extracted[1]) == (6, 3) &&
            before.SequenceEqual(pages), "full TIFF conversion restores directory links");
        var imported = ArtworkProcess.ReadTiffGroup(pages, "reader", default);
        Check(imported.Item.ImageCount == 2 && imported.Frame(1).Item.Width == 6 &&
            imported.PictureBytes(0).SequenceEqual(extracted[0]), "bounded TIFF process preserves original sizes");
        Fails<OperationCanceledException>(() => ArtworkProcess.ReadTiffGroup(pages, "reader", new CancellationToken(true)),
            "cancel TIFF capture before conversion");
        using var transfer = History.Demo([]);
        var album = transfer.Add(imported);
        transfer.Rename(album.Id, "摄影手册");
        var data = PasteNow.Export(transfer.Groups, transfer.Items, null, c => transfer.Get(c.Id));
        Check(data.Count == 1 && data.ImageGroups == 1 && data.GroupPictures == 2 && data.Rows == 2,
            "one clip to two PNG rows for PasteNow");
        using var portable = new MemoryStream();
        data.Write(portable);
        portable.Position = 0;
        var entries = PasteNow.Read(portable).Entries.OrderByDescending(e => e.Item.Id).ToArray();
        Check(entries.Length == 2 && entries[0].Image!.SequenceEqual(extracted[0]) &&
            entries[1].Image!.SequenceEqual(extracted[1]) && entries.All(e => e.Item.Title == "摄影手册"),
            "split group preserves PNGs, sequence and title in PasteNow");
    }
}
