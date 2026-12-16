using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static int checks;

    [STAThread]
    private static int Main(string[] args)
    {
        var temp = Path.Combine(Path.GetTempPath(), "OpenClipboard.Tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            if (args.Length == 3 && args[0] == "--drag-peer")
            {
                ReadFromProvider(Guid.ParseExact(args[1], "N"), args[2]);
                return 0;
            }
            if (args.Contains("--clipboard"))
            {
                CheckClipboard();
                return 0;
            }
            CheckHistory(temp);
            CheckCapture(Path.Combine(temp, "capture"));
            CheckRichHistory(Path.Combine(temp, "formatted"));
            CheckStyledText(Path.Combine(temp, "styles"));
            CheckBatch(Path.Combine(temp, "batch"));
            CheckGroups(Path.Combine(temp, "groups"));
            CheckWindowLayout(Path.Combine(temp, "layout"));
            CheckImages(Path.Combine(temp, "images"));
            CheckVisibility(Path.Combine(temp, "visibility"));
            CheckTextImports(Path.Combine(temp, "lines"));
            CheckArchive(Path.Combine(temp, "archives"));
            CheckPasteNow(Path.Combine(temp, "pastenow"));
            CheckDatabaseSearch();
            CheckStorage(Path.Combine(temp, "storage"));
            CheckOutputs();
            CheckFormatPreview();
            CheckImportDrop(Path.Combine(temp, "drops"));
            CheckExportDrop(Path.Combine(temp, "outgoing"));
            CheckExports(temp);
            CheckShortcuts(Path.Combine(temp, "keys"));
            CheckDelivery();
            RunIsolated();
            CheckUi(Path.Combine(temp, "panel"), args.Contains("--screenshots"));
            Console.WriteLine($"PASS ({checks} assertions)");
            return 0;
        }
        catch (Exception e)
        {
            for (Exception? error = e; error != null; error = error.InnerException)
            {
                Console.Error.WriteLine(error.GetType().FullName);
                Console.Error.WriteLine(error.Message);
                Console.Error.WriteLine(error.StackTrace);
            }
            return 1;
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAILED: " + name);
        ++checks;
    }

    private static void Fails<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { ++checks; return; }
        throw new Exception("Expected " + typeof(T).Name + ": " + name);
    }

    private static Entry Text(string value) => new(Clip.FromText(value, "记事本"));

    private static byte[] Pixels() => Pictures.AsPng(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr24, null,
        new byte[] { 0, 0, 255, 255, 0, 0 }, 6));

    private static void CheckHistory(string temp)
    {
        const string secret = "我在 Windows 写的第一条记录 🐿\r\nline two!";
        var entry = Text(secret);
        var png = Pixels();
        var image = Clip.FromImage(png, "画图");
        var paths = new[] { @"C:\资料\一张图.png", @"E:\file 2.txt" };
        var files = Clip.FromFiles(paths, "资源管理器");
        Check(Text("https://example.com/查?q=hello").Item.Kind == Kind.Link, "link");
        Check(Text("file:///C:/").Item.Kind == Kind.Text, "file URI");
        Check(Text("#aBFcef").Item.Kind == Kind.Color && Text("#abcd").Item.Kind == Kind.Text, "colors");
        Check(files.Paths.SequenceEqual(paths), "paths");
        Check(image.Width == 2 && image.Height == 1 && image.Thumbnail != null, "thumbnail");
        var bmp = Pictures.DibToPng(Pictures.AsDib(png));
        Check(Pictures.Dimensions(bmp) == (2, 1), "DIB conversion");
        Fails<InvalidDataException>(() => Pictures.DibToPng([1, 2]), "invalid DIB");
        Fails<InvalidDataException>(() => Text(" \r\n"), "blank");
        Fails<InvalidDataException>(() => Text(new string('a', Clip.MaxText + 1)), "long");
        Fails<InvalidDataException>(() => Clip.FromFiles([], "app"), "empty files");
        var settings = new Preferences { Paused = true, Limit = 100 };
        Check(settings.IsExcluded("keepassxc") && settings.IsExcluded("") && !settings.IsExcluded("notepad"), "exclusions");

        long id, pictureId;
        using (var history = new History(temp))
        {
            Check(history.Items.Length == 0, "first run");
            id = history.Add(entry).Id;
            history.Pin(id);
            pictureId = history.Add(new Entry(image, png)).Id;
            history.Add(new Entry(files));
            var repeated = history.Add(Text(secret));
            Check(repeated.Id == id && repeated.Pinned && history.Items.Length == 3, "deduplicate");
            Check(history.Items.First().Id == id, "move to top");
            history.Save(settings);
        }
        var raw = File.ReadAllBytes(Path.Combine(temp, "history.sqlite"));
        Check(!Encoding.UTF8.GetString(raw).Contains(secret) && !Encoding.Unicode.GetString(raw).Contains(secret)
            && !Encoding.UTF8.GetString(raw).Contains("KeePassXC"), "encrypted at rest");
        using (var history = new History(temp))
        {
            Check(history.Items.Length == 3 && history.Settings.Paused && history.Settings.Limit == 100, "reload");
            Check(history.Get(id).Item.Text == secret && history.Get(id).Item.Pinned, "Unicode and pin");
            Check(history.Get(pictureId).Image!.SequenceEqual(png), "image round trip");
            var deleted = history.Delete(pictureId);
            Check(history.Items.Length == 2, "delete");
            history.Restore(deleted);
            Check(history.Items.Length == 3, "undo");
            history.Add(Text("copy"));
            Fails<InvalidOperationException>(() => history.Edit(id, "copy"), "duplicate edit");
            Check(history.Edit(id, "#abc").Pinned && history.Get(id).Item.Kind == Kind.Color, "edit and reclassify");
            history.Clear();
            Check(history.Items.Single().Id == id, "clear except pinned");
            Entry Sample(string text) => new(Text(text).Item.With(sample: true));
            Check(history.AddSamples([Sample("1"), Sample("2"), Sample("#abc")]) == 2, "samples skip existing");
            history.Used(history.Items.First().Id);
            history.RemoveSamples();
            Check(history.Items.Length == 2, "keep used examples");
            Fails<InvalidOperationException>(() => history.AddSamples(Enumerable.Range(0, 101).Select(i => Sample($"s{i}"))),
                "oversized batch");
            Check(history.Items.Length == 2, "rollback");
            history.AddSamples(Enumerable.Range(1, 99).Select(i => Sample($"n{i}")));
            history.Add(Text("latest"));
            Check(history.Items.Length == 101 && history.Items.Any(c => c.Id == id), "retain pins outside quota");
            history.Pin(id);
            Check(history.Items.Length == 100 && history.Items.Any(c => c.Id == id), "unpin at quota");
        }
        using var reloaded = new History(temp);
        Check(reloaded.Items.Length == 100, "database matches memory");
    }
}
