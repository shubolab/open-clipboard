using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckImportDrop(string path)
    {
        uint seq = SystemClipboard.Sequence;
        var settings = new Preferences { Paused = true };
        var text = new DataObject();
        const string note = "OC-DROP-634 路线 🌿";
        text.SetText(note);
        text.SetData(DataFormats.Html, new MemoryStream(FormattedHtml("<strong>" + note + "</strong>")), false);
        Check(SystemClipboard.CanImportDrop((ComData)text), "drag advertises text without a read");
        var input = SystemClipboard.ImportDrop((ComData)text, "chrome", settings);
        Check(input.Source == "chrome" && input.Text == note && input.Html != null &&
            input.Formats.Contains("CF_UNICODETEXT") && input.Formats.Contains("HTML Format"), "bounded native text drag formats");
        text.SetText("changed after drop");
        Check(input.Text == note && input.Size > note.Length * 2, "snapshot does not retain source");
        Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)text, "KeePass", settings), "exclude dragging process");
        Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)text, "", settings), "unknown process fails closed");
        foreach (string marker in new[] { "ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore",
                     "CanIncludeInClipboardHistory", "OpenClipboard.InternalMove" }.Concat(MacNoHistory))
        {
            var source = new DataObject();
            source.SetText("private");
            source.SetData(marker, new MemoryStream(new byte[4]), false);
            Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)source, "test", settings), "respect drag marker " + marker);
            if (marker != "CanIncludeInClipboardHistory")
                Check(!SystemClipboard.CanImportDrop((ComData)source), "hover rejects private format " + marker);
            Fails<InvalidOperationException>(() => SystemClipboard.InspectDrop((ComData)source), "inspection rejects " + marker);
        }

        var dropped = new DataObject();
        dropped.SetFileDropList(new System.Collections.Specialized.StringCollection { @"C:\a.txt", @"D:\隐私.doc", @"D:\照片.png" });
        var files = SystemClipboard.ImportDrop((ComData)dropped, "explorer", settings);
        Check(files.Paths.Length == 3 && files.Paths[2] == @"D:\照片.png", "preserve file order without reading the disk");
        Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)dropped, "explorer", new() { Files = false }),
            "disabled files never saved");
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(new byte[27]), "reject missing offset");
        var native = SystemClipboard.NativeFormats(new Entry(Clip.FromFiles([@"C:\test.txt"], "")))[15];
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(native.Take(native.Length - 2).ToArray()), "reject unterminated file list");
        var relative = SystemClipboard.NativeFormats(new Entry(Clip.FromFiles(["folder.txt"], "")))[15];
        Fails<InvalidDataException>(() => SystemClipboard.UnpackPaths(relative), "no ambiguous relative path");

        var image = new DataObject();
        image.SetData("PNG", new MemoryStream(Pixels()), false);
        var png = SystemClipboard.ImportDrop((ComData)image, "paint", settings);
        Check(png.Filter(new()).Entries.Single().Image != null, "PNG-only drag");
        Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)image, "paint", new() { Images = false }), "disabled images");
        using (var jpeg = new MemoryStream())
        {
            var output = new System.Windows.Media.Imaging.JpegBitmapEncoder();
            output.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Pictures.Decode(Pixels())));
            output.Save(jpeg);
            var photo = new DataObject();
            photo.SetData("JFIF", new MemoryStream(jpeg.ToArray()), false);
            var decoded = SystemClipboard.ImportDrop((ComData)photo, "paint", settings).Filter(new()).Entries.Single();
            Check(decoded.Image![0] == 137 && decoded.Image[1] == 80, "JPEG-only drag normalized to PNG");
        }
        var group = new ClipGroup("落点");
        long[] ordered;
        using (var history = new History(path))
        {
            settings.Rules = [new(ExclusionField.FileName, Comparison.Contains, "隐私")];
            history.Save(settings);
            history.SaveGroup(group);
            long b = history.Add(Text("B"), group.Key).Id, a = history.Add(Text("A"), group.Key).Id;
            var (saved, result) = history.AcceptDrop(files, new DropPoint(group.Key, [a, b], 1));
            Check(saved.Length == 2 && result.Skipped == 1 && history.Settings.Paused &&
                saved.All(c => c.Groups.Contains(group.Key)), "manual import filters split files while monitoring stays paused");
            ordered = [a, saved[0].Id, saved[1].Id, b];
            Check(history.Groups.Single(g => g.Key == group.Key).Order.SequenceEqual(ordered), "insert split files between existing members");
            var (again, _) = history.AcceptDrop(files, new DropPoint(group.Key, ordered, 1));
            Check(again.Length == 2 && history.Items.Length == 4 &&
                history.Groups.Single(g => g.Key == group.Key).Order.SequenceEqual(ordered), "duplicates can be their own neighbors");
            var rich = history.AcceptDrop(input, new DropPoint("Pinned")).Added.Single();
            Check(rich.Pinned && rich.HasFormatting && StyledText.Read(history.Get(rich.Id)).Pieces.First().Style.Bold, "drop directly into pinned");
            var added = history.AcceptDrop(png, new DropPoint(group.Key)).Added.Single();
            ordered = [added.Id, .. ordered];
            Check(history.Groups.Single(g => g.Key == group.Key).Order.SequenceEqual(ordered), "drop on manual tab prepends");
            Fails<InvalidOperationException>(() => history.AcceptDrop(input, new DropPoint("missing")), "removed groups never redirect to history");
            Fails<InvalidOperationException>(() => history.AcceptDrop(input, new DropPoint("Today")), "reject explicit smart target");
            settings.Rules = [new(ExclusionField.Format, Comparison.Exact, "HTML Format")];
            history.Save(settings);
            Check(history.AcceptDrop(input, new DropPoint(null)).Report.Skipped == 1, "format exclusion applies to drag");
            settings.SplitFiles = false;
            settings.Rules = [new(ExclusionField.Path, Comparison.Contains, "隐私")];
            history.Save(settings);
            Check(history.AcceptDrop(files, new DropPoint(null)).Added.Length == 0, "merged drop rejects the entire list on one excluded path");
        }
        using var reopened = new History(path);
        Check(reopened.Groups.Single(g => g.Key == group.Key).Order.SequenceEqual(ordered), "membership and drop order committed atomically");
        Check(SystemClipboard.Sequence == seq, "dragging does not change the clipboard");
    }
}
