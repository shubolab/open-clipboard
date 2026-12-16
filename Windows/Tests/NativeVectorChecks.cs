using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckNativeVectors(string root)
    {
        Directory.CreateDirectory(root);
        var entry = VectorImage.Capture([.. VectorLake, 0, 0], "ink", "SVG");
        var clip = entry.Item;
        var png = entry.Image!;
        Check(ClipGroup.Defaults().Single(g => g.Key == "Image").Matches(clip, DateTime.Today) &&
            !new SmartRule(RuleField.Kind, "文件").Matches(clip, DateTime.Today), "SVG matches image rules independently of its caption");
        Check(clip.Vector && clip.Kind == Kind.Image && clip.KindName == "SVG 图片" && clip.Text == "SVG" &&
            clip.VectorSize == VectorLake.Length && clip.Width == 1600 && clip.Height == 933, "vector record and PNG dimensions");
        Check(clip.Cost == png.Length && clip.HistoryBytes == entry.Attachment!.Length &&
            new Capacity([clip]).Images == png.Length + VectorLake.Length + 4, "vector byte accounting");
        Check(entry.Vector!.Original.SequenceEqual(VectorLake) && Raster.Identify(png) == RasterKind.Png && clip.MatchesImage(png) &&
            !Encoding.UTF8.GetString(png).Contains("<svg"), "independent verified PNG and original SVG");
        var copy = Clip.Deserialize(clip.Serialize(), 1, DateTime.UtcNow.Ticks, false);
        Check(copy.Vector && copy.Digest == clip.Digest && copy.Cost == png.Length && copy.Thumbnail != null &&
            new Entry(copy, entry.Attachment).Vector!.Original.SequenceEqual(VectorLake), "identify encrypted rows lazily");
        var tampered = entry.Attachment!.ToArray();
        tampered[tampered.Length - 2] ^= 1;
        Fails<InvalidDataException>(() => _ = new Entry(clip, tampered).Vector, "modified PNG must not release SVG");
        tampered = entry.Attachment!.ToArray();
        int start = Encoding.UTF8.GetString(VectorLake).IndexOf("720", StringComparison.Ordinal);
        tampered[start + 4] = (byte)'6';
        Fails<InvalidDataException>(() => _ = new Entry(clip, tampered).Image, "modified SVG must not release PNG");
        Fails<InvalidDataException>(() => VectorImage.Decode([255, 255, 255, 255, .. png]), "invalid original length");
        var rule = RuleSuggestion.For(clip).Single(r => r.Id == "Vectors");
        var oldPreset = new Exclusion(ExclusionField.Format, Comparison.Regex,
            @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|CF_TIFF|JFIF|JPEG|GIF|TIFF|image/(?:png|jpe?g|bmp|gif|tiff))\z", "图片格式");
        Check(rule.Preselect && SvgDocument.Formats.All(type =>
        {
            var input = new CaptureInput("ink", [type]);
            return rule.Rule.Matches(input, []) && RuleSuggestion.Images().Matches(input, []) &&
                RuleSuggestion.UpgradeImages(oldPreset).Matches(input, []);
        }) && !rule.Rule.Matches(new CaptureInput("ink", ["PNG"]), []), "narrow and all-image exclusion shortcuts");
        var stored = new StoredFormats(entry);
        Check(stored.Formats.Select(f => f.Name).SequenceEqual(new[] { "SVG", "PNG" }) &&
            stored.SizeOf(stored.Formats[0]) == VectorLake.Length && stored.SizeOf(stored.Formats[1]) == png.Length,
            "inspect the two saved formats without adding aliases");
        using var raw = new MemoryStream();
        stored.Export(raw);
        string encoded = Encoding.UTF8.GetString(raw.ToArray()).Replace("\\/", "/");
        Check(encoded.Contains(Convert.ToBase64String(VectorLake)) && encoded.Contains(Convert.ToBase64String(png)),
            "raw export independently preserves both representations");
        string file = Path.Combine(root, "湖");
        Exports.Save(entry, file + ".svg", false);
        Exports.Save(entry, file + ".png", false);
        Check(Exports.Name(clip).EndsWith(".svg") && File.ReadAllBytes(file + ".svg").SequenceEqual(VectorLake) &&
            File.ReadAllBytes(file + ".png").SequenceEqual(png), "lossless original and bitmap choice");
        Fails<InvalidOperationException>(() => Exports.Save(entry, file + ".xml", false), "no alternate extension");
        string db = Path.Combine(root, "cache");
        byte[] backup;
        using (var h = new History(db))
        {
            var id = h.Add(entry).Id;
            h.Pin(id);
            h.Rename(id, "夕阳");
            using var stream = new MemoryStream();
            h.WriteArchive(stream);
            backup = stream.ToArray();
        }
        Check(backup[6] == 7 && !Encoding.UTF8.GetString(backup).Contains("<svg"), "authenticated vector archive version");
        var archive = ArchiveFile.Read(new MemoryStream(backup));
        using var restored = new History(Path.Combine(root, "restored"));
        restored.ImportArchive(archive);
        var saved = restored.GetFull(restored.Items.Single());
        Check(saved.Item.Pinned && saved.Item.Title == "夕阳" && saved.Item.Digest == clip.Digest &&
            saved.Vector!.Original.SequenceEqual(VectorLake) && saved.Image!.SequenceEqual(png), "restore both assets and metadata");
        backup[6] = 6;
        Fails<InvalidDataException>(() => ArchiveFile.Read(new MemoryStream(backup)), "do not downgrade archive");
        var bitmap = restored.Add(new Entry(Clip.FromImage(Pixels(), "Paint"), Pixels()));
        string set = ImageSetExport.Save(root, [saved.Item, bitmap], c => restored.Get(c.Id), () => true, default);
        Check(File.ReadAllBytes(Path.Combine(set, "001.svg")).SequenceEqual(VectorLake) &&
            File.ReadAllBytes(Path.Combine(set, "002.png")).SequenceEqual(Pixels()), "mixed set uses original file types");
        using var history = new History(db);
        var old = history.Items.Single();
        Check(old.Vector && history.Get(old.Id).Vector!.Original.SequenceEqual(VectorLake), "reopen protected vector");
        using var buffer = new MemoryStream();
        PasteNow.Export(history.Groups, history.Items, null, c => history.Get(c.Id)).Write(buffer);
        buffer.Position = 0;
        var portable = PasteNow.Read(buffer).Entries.Single();
        Check(portable.Item.Digest == clip.Digest && portable.Item.Pinned && portable.Item.Title == "夕阳" &&
            portable.Vector!.Original.SequenceEqual(VectorLake), "PasteNow vector round trip");
        string mac = MacExample().Replace("\"public.png\",\"data\":\"" + Convert.ToBase64String(Pixels()),
            "\"public.svg-image\",\"data\":\"" + Convert.ToBase64String(VectorLake));
        Entry FromMac(string json) => PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json))).Entries.Single(e => e.Item.Kind == Kind.Image);
        Check(FromMac(mac).Vector!.Original.SequenceEqual(VectorLake), "read SVG-only Mac representation");
        string unsupported = MacExample().Replace("{\"type\":\"public.png\"",
            "{\"type\":\"public.svg-image\",\"data\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg><animate/></svg>")) +
            "\"},{\"type\":\"public.png\"");
        Check(FromMac(unsupported).Image!.SequenceEqual(Pixels()), "unsupported SVG can fall back to provided PNG");
        var edited = history.EditImage(old.Id, old.Digest, Pixels());
        Check(!edited.Vector && edited.Pinned && edited.Title == old.Title && history.Get(old.Id).Vector == null &&
            history.Get(old.Id).Image!.SequenceEqual(Pixels()), "editing replaces both old representations with new PNG");
    }

    private static void CheckNativeVectorPanel(SerialWorker worker, bool screenshots)
    {
        using var history = History.Demo([VectorImage.Capture(VectorLake, "ink", SvgDocument.Mime)]);
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22200, Top = -22200,
            ShowActivated = false, ShowInTaskbar = false, Width = 500, Height = 592
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1, "vector in history");
        var row = (Row)panel.List.Items[0];
        var view = panel.GetInspector();
        view.ShowActivated = view.ShowInTaskbar = false;
        view.Left = view.Top = -24000;
        view.Show();
        view.HistorySource(row.Clip);
        WaitFor(() => view.Formats.Items.Count == 2 && view.Read.IsVisible, "two image formats");
        Check(view.Picture.Source == null && view.FormatName.Text == SvgDocument.Mime, "first native SVG is lazy");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Picture.Source is BitmapSource { PixelWidth: 1600 }, "read SVG from history");
        if (screenshots)
        {
            view.UpdateLayout();
            var surface = (FrameworkElement)view.Content;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/inspector-svg.png", Pictures.AsPng(bitmap));
        }
        KeyDown(view, Key.Down);
        Check(view.Picture.Source == null && view.FormatName.Text == "PNG", "release SVG before PNG read");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Picture.Source is BitmapSource { PixelHeight: 933 }, "read separate PNG");
        view.Hide();
        var editor = panel.CreateMarkup(row);
        editor.WindowStartupLocation = WindowStartupLocation.Manual;
        editor.Left = editor.Top = -24000;
        editor.ShowActivated = editor.ShowInTaskbar = false;
        editor.Show();
        WaitFor(() => editor.Page != null, "markup canvas reads PNG");
        Check(editor.Save.Content.ToString() == "替换为 PNG" && !editor.Save.IsEnabled, "disclose conversion before editing");
        editor.Close();
        Check(history.Items.Single().Vector, "cancel keeps SVG untouched");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
