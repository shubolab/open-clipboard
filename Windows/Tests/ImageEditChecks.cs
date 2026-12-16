using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static BitmapSource SampleBitmap()
    {
        var data = new byte[120 * 80 * 4];
        for (int i = 0; i < data.Length; i += 4)
        {
            data[i] = (byte)(i / 4 % 120);
            data[i + 1] = (byte)(i / 4 / 120);
            data[i + 2] = 200;
            data[i + 3] = (byte)(i == 0 ? 0 : 255);
        }
        var image = BitmapSource.Create(120, 80, 150, 150, PixelFormats.Bgra32, null, data, 480);
        image.Freeze();
        return image;
    }

    private static Color Pixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4];
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        bgra.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void CheckImages(string folder)
    {
        var source = SampleBitmap();
        var original = Pictures.AsPng(source);
        var changes = new ImageEdits(source);
        var page = changes.Page;
        Check(page.Scene.IsFrozen && MarkupPage.SamePixels(source, page.Raster()), "image preserves pixels despite source DPI");
        Check(changes.Encode() == null && !changes.CanUndo && !changes.CanRedo, "unchanged image has no output");
        Fails<InvalidDataException>(() => MarkupPage.Validate(8193, 1), "editor edge limit");
        Fails<InvalidDataException>(() => MarkupPage.Validate(4096, 2049), "editor pixel limit");
        var clockwise = page.Rotate();
        changes.Apply(clockwise);
        var rotated = Pictures.Decode(changes.Encode()!);
        Check(rotated.PixelWidth == 80 && rotated.PixelHeight == 120 && Pixel(rotated, 79, 0).A == 0 &&
            Pixel(rotated, 0, 1) == Pixel(source, 1, 79), "clockwise rotation in source coordinates");
        changes.Apply(clockwise.Rotate(false));
        Check(changes.Encode() == null, "lossless two-way rotation is a no-op");
        changes.Undo();
        Check(changes.Page == clockwise && changes.CanRedo, "undo once");
        changes.Redo();
        Check(changes.Encode() == null, "redo returns to the original pixels");
        changes.Reset();
        Check(!changes.CanUndo && !changes.CanRedo && changes.Page == page, "reset discards edit history");
        var cover = page.Mark(MarkTool.Cover, [new Point(20.3, 30.4), new Point(40.1, 50.9)], Colors.Red, 4);
        var covered = page.Add(cover);
        changes.Apply(covered);
        var output = changes.Encode()!;
        var png = Pictures.Decode(output);
        Check(Pixel(png, 20, 30) == Colors.Black && Pixel(png, 40, 50) == Colors.Black &&
            Pixel(png, 31, 42) == Colors.Black && Pixel(png, 19, 30) == Pixel(source, 19, 30) &&
            Pixel(png, 41, 51) == Pixel(source, 41, 51) && Pixel(png, 0, 0).A == 0, "solid cover at exact inclusive pixel edges");
        Check(covered.Crop(new Point(-1, -1), new Point(121, 80)) == covered &&
            covered.Crop(new Point(4, 3), new Point(4, 30)) == covered, "ignore empty and full-image crops");
        changes.Apply(covered.Crop(new Point(80, 60), new Point(10, 20)));
        var cropped = Pictures.Decode(changes.Encode()!);
        Check(cropped.PixelWidth == 70 && cropped.PixelHeight == 40 && Pixel(cropped, 0, 0) == Pixel(source, 10, 20)
            && Pixel(cropped, 10, 10) == Colors.Black, "crop transforms prior marks with the original");
        changes.Undo();
        changes.Apply(covered.Rotate());
        Check(!changes.CanRedo && Pixel(changes.Page.Raster(), 39, 30) == Colors.Black, "new edit replaces redo branch");
        foreach (var tool in new[] { MarkTool.Pen, MarkTool.Arrow, MarkTool.Frame, MarkTool.Ellipse, MarkTool.Label })
        {
            var mark = page.Mark(tool, [new Point(5, 4), new Point(44, 17), new Point(80, 60)], Colors.Red, 3, "示例");
            Check(mark?.IsFrozen == true && !MarkupPage.SamePixels(page.Add(mark).Raster(), source), "rasterized " + tool);
        }
        Check(page.Mark(MarkTool.Label, [new Point(3, 2)], Colors.Blue, 4) == null, "ignore empty label");
        long id;
        var group = new ClipGroup("图片资料");
        using (var history = new History(folder))
        {
            history.SaveGroup(group);
            var item = history.Add(new Entry(Clip.FromImage(original, "snip"), original), group.Key);
            id = item.Id;
            Check(MarkupPage.SamePixels(history.OpenImage(id, item.Digest), source), "load full resolution for editing");
            history.Rename(id, "演示截图");
            history.SetMembership([id], "Pinned");
            var result = history.EditImage(id, item.Digest, output);
            Check(result.Id == id && result.Title == "演示截图" && result.Pinned && result.Groups.Contains(group.Key) &&
                result.Source == item.Source && result.CopiedUtc == item.CopiedUtc && !result.Sample && history.Items.Length == 1,
                "preserve current metadata across edit");
            Check(history.EditImage(id, result.Digest, output) == result, "identical content is a no-op");
            Fails<InvalidOperationException>(() => history.EditImage(id, item.Digest, original), "reject stale image write");
            Fails<InvalidOperationException>(() => history.OpenImage(id, item.Digest), "reject stale open");
            var other = history.Add(new Entry(Clip.FromImage(original, "other"), original));
            Fails<InvalidOperationException>(() => history.EditImage(id, result.Digest, original), "duplicate edit rejected");
            history.Delete(other.Id);
            Fails<InvalidOperationException>(() => history.EditImage(other.Id, other.Digest, output), "deleted record cannot be replaced");
            var prefs = history.Settings.Clone();
            prefs.ItemMiB = 1;
            history.Save(prefs);
            Fails<InvalidDataException>(() => history.EditImage(id, result.Digest, new byte[1024 * 1024 + 1]), "edited item size limit");
        }
        using var check = new History(folder);
        var saved = check.Get(id);
        Check(saved.Image!.SequenceEqual(output) && saved.Item.Width == 120 && saved.Item.Height == 80 && saved.Item.Title == "演示截图" &&
            check.Items.Length == 1 && saved.Item.Pinned && saved.Item.Groups.Contains(group.Key), "persistent metadata and image agree");
    }
}
