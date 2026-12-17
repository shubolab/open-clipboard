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
        // Keep existing fixtures deterministic on English and Chinese hosts.
        Words.Configure(args.Contains("--english") ? UiLanguage.English : UiLanguage.Chinese);
        var temp = Path.Combine(Path.GetTempPath(), "OpenClipboard.Tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            if (args.Length == 1 && args[0] == "--review-recovery") return ReviewRecovery(temp);
            if (args.Length == 2 && args[0] == "--link-peer")
                return SendLinkFromPeer(Guid.ParseExact(args[1], "N"));
            if (args.Length == 3 && args[0] == "--test-sign-in")
                return InspectTestStartup(Guid.ParseExact(args[1], "N"), args[2]);
            if (args.Length == 2 && args[0] == "--control-peer")
                return (int)Platform.CaptureControl.Send(Platform.CaptureCommand.Pause, false,
                    Guid.ParseExact(args[1], "N")).GetAwaiter().GetResult();
            if (args.Contains("--controls"))
            {
                CheckCommands();
                Console.WriteLine($"PASS capture commands ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--keyboard") && !args.Contains("--panel"))
            {
                CheckPanelKeys(Path.Combine(temp, "panel-keys"));
                CheckShortcuts(Path.Combine(temp, "keys"));
                CheckDelivery();
                Console.WriteLine($"PASS keyboard and delivery ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--recovery") && !args.Contains("--panel"))
            {
                CheckRecovery(Path.Combine(temp, "recovery"));
                Console.WriteLine($"PASS history recovery ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--long") && !args.Contains("--panel"))
            {
                CheckLongCaptures(Path.Combine(temp, "long"));
                CheckTextImports(Path.Combine(temp, "lines"));
                CheckPasteNow(Path.Combine(temp, "portable"));
                Console.WriteLine($"PASS long text ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--languages"))
            {
                CheckLanguages(Path.Combine(temp, "languages"));
                Console.WriteLine($"PASS language and persistence ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--images") && !args.Contains("--panel"))
            {
                CheckImageGroups(Path.Combine(temp, "image-groups"));
                CheckExportDrop(Path.Combine(temp, "drag-images"));
                CheckRasters();
                CheckShare(Path.Combine(temp, "group-share"));
                Console.WriteLine($"PASS image groups ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--colors") && !args.Contains("--panel"))
            {
                CheckColorModes(Path.Combine(temp, "hex-display"));
                CheckAlphaCodes(Path.Combine(temp, "alpha"));
                Console.WriteLine($"PASS color formats ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--svg") && !args.Contains("--panel"))
            {
                CheckVectorRendering(args.Contains("--screenshots"));
                CheckVectorFiles(Path.Combine(temp, "vector"));
                CheckNativeVectors(Path.Combine(temp, "vector-images"));
                CheckSnapshots(Path.Combine(temp, "snapshots"));
                Console.WriteLine($"PASS static SVG ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--portable"))
            {
                CheckPasteNow(Path.Combine(temp, "pastenow"));
                CheckPortableConditions(Path.Combine(temp, "portable-conditions"));
                CheckPortableRules(Path.Combine(temp, "portable-rules"));
                Console.WriteLine($"PASS portable migration ({checks} assertions)");
                return 0;
            }
            if (args.Length == 3 && args[0] == "--drag-peer")
            {
                ReadFromProvider(Guid.ParseExact(args[1], "N"), args[2]);
                return 0;
            }
            if (args.Contains("--clipboard"))
            {
                OnTestDesktop(CheckPrivateDesktop);
                return 0;
            }
            if (args.Length == 2 && args[0] is "--mixed-in" or "--mixed-out")
            {
                string path = Path.GetFullPath(args[1]);
                CheckMacSelections(temp, args[0] == "--mixed-out" ? path : null, args[0] == "--mixed-in" ? path : null);
                Console.WriteLine($"PASS Swift selections ({checks} assertions)");
                return 0;
            }
            if (args.Length == 2 && args[0] == "--swift-in")
            {
                CheckMacRoundTrip(Path.GetFullPath(args[1]));
                Console.WriteLine($"PASS Swift round trip ({checks} assertions)");
                return 0;
            }
            if (args.Length == 2 && args[0] is "--views-out" or "--views-in")
            {
                CheckViewArchive(Path.GetFullPath(args[1]), args[0] == "--views-out");
                Console.WriteLine($"PASS Swift default groups ({checks} assertions)");
                return 0;
            }
            if (args.Length == 2 && args[0] == "--swift-out")
            {
                CheckMacExport(Path.Combine(temp, "mac-out"), Path.GetFullPath(args[1]));
                Console.WriteLine($"PASS Swift fixture ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--defaults") && !args.Contains("--panel"))
            {
                CheckDefaultViews(Path.Combine(temp, "views"));
                CheckGroups(Path.Combine(temp, "groups"));
                CheckArchive(Path.Combine(temp, "archive"));
                CheckFormatHints(Path.Combine(temp, "format-hints"));
                CheckSnapshots(Path.Combine(temp, "snapshots"));
                CheckPdfHistory(Path.Combine(temp, "documents"), false);
                Console.WriteLine($"PASS default views and legacy archives ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--mac") && !args.Contains("--panel"))
            {
                CheckMacArchive(Path.Combine(temp, "mac"));
                CheckMacExport(Path.Combine(temp, "mac-out"));
                Console.WriteLine($"PASS Mac archive ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--plist") && !args.Contains("--panel"))
            {
                CheckPropertyLists();
                Console.WriteLine($"PASS property lists ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--recover-text"))
            {
                CheckTextRecovery();
                Console.WriteLine($"PASS alternative text ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--panel"))
            {
                OnTestDesktop((worker, _) => CheckUi(Path.Combine(temp, "panel"), worker, args));
                Console.WriteLine($"PASS isolated WPF ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--scale"))
            {
                CheckScale(temp);
                Console.WriteLine($"PASS large history ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--bookmarks"))
            {
                CheckBookmarks(Path.Combine(temp, "bookmarks"));
                Console.WriteLine($"PASS bookmark output and migration ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--share"))
            {
                CheckShare(Path.Combine(temp, "share"));
                Console.WriteLine($"PASS native share packages ({checks} assertions)");
                return 0;
            }
            if (args.Contains("--title-tls"))
            {
                LocalTitleTls().GetAwaiter().GetResult();
                return 0;
            }
            CheckRestart(Path.Combine(temp, "recovery"));
            if (args.Contains("--restart"))
            {
                Console.WriteLine($"PASS native restart ({checks} assertions)");
                return 0;
            }
            CheckWatch(Path.Combine(temp, "monitor"));
            CheckSounds(Path.Combine(temp, "feedback"));
            if (args.Contains("--monitor"))
            {
                CheckDiagnostics(temp);
                Console.WriteLine($"PASS monitor ({checks} assertions)");
                return 0;
            }
            CheckWebAddresses();
            if (args.Contains("--web"))
            {
                CheckWebRuntime(temp);
                Console.WriteLine($"PASS WebView2 loopback ({checks} assertions)");
                return 0;
            }
            CheckTitleRequests();
            CheckTitleStorage(Path.Combine(temp, "titles"));
            if (args.Contains("--titles"))
            {
                Console.WriteLine($"PASS offline link titles ({checks} assertions)");
                return 0;
            }
            if (!args.Contains("--raster"))
            {
                CheckPdfRendering();
                CheckPdfHistory(Path.Combine(temp, "documents"), args.Contains("--screenshots"));
                if (args.Contains("--pdf"))
                {
                    Console.WriteLine($"PASS native PDF ({checks} assertions)");
                    return 0;
                }
            }
            CheckRasters();
            CheckIcons();
            CheckTiffFiles(Path.Combine(temp, "tiff-files"));
            if (args.Contains("--raster"))
            {
                Console.WriteLine($"PASS native images ({checks} assertions)");
                return 0;
            }
            CheckHistory(temp);
            CheckIntroduction(Path.Combine(temp, "introduction"));
            CheckProcessNames(Path.Combine(temp, "app-preferences"));
            CheckSampleBatch(Path.Combine(temp, "samples"));
            CheckCapture(Path.Combine(temp, "capture"));
            CheckRichHistory(Path.Combine(temp, "formatted"));
            CheckTextRecovery();
            CheckStyledText(Path.Combine(temp, "styles"));
            CheckBatch(Path.Combine(temp, "batch"));
            CheckLargeFiles(Path.Combine(temp, "large-files"));
            CheckGroups(Path.Combine(temp, "groups"));
            CheckDefaultViews(Path.Combine(temp, "views"));
            CheckPinRemoval(Path.Combine(temp, "pin-tab"));
            CheckColorModes(Path.Combine(temp, "hex-display"));
            CheckAlphaCodes(Path.Combine(temp, "alpha"));
            CheckWindowLayout(Path.Combine(temp, "layout"));
            CheckImages(Path.Combine(temp, "images"));
            CheckVisibility(Path.Combine(temp, "visibility"));
            CheckCapacity(Path.Combine(temp, "capacity"));
            CheckTextImports(Path.Combine(temp, "lines"));
            CheckArchive(Path.Combine(temp, "archives"));
            CheckLongCaptures(Path.Combine(temp, "long"));
            CheckPasteNow(Path.Combine(temp, "pastenow"));
            CheckPortableConditions(Path.Combine(temp, "portable-conditions"));
            CheckPortableRules(Path.Combine(temp, "portable-rules"));
            CheckDatabaseSearch();
            CheckStorage(Path.Combine(temp, "storage"));
            CheckRecovery(Path.Combine(temp, "recovery"));
            CheckShare(Path.Combine(temp, "share"));
            CheckOutputs();
            CheckBookmarks(Path.Combine(temp, "bookmarks"));
            CheckClipLinks(Path.Combine(temp, "links"));
            CheckLinkChannel();
            CheckCommands();
            CheckFormatPreview();
            CheckPropertyLists();
            CheckMacArchive(Path.Combine(temp, "mac"));
            CheckMacExport(Path.Combine(temp, "mac-out"));
            CheckFilePreviews(Path.Combine(temp, "preview"));
            CheckVectorRendering(args.Contains("--screenshots"));
            CheckSnapshots(Path.Combine(temp, "snapshots"));
            CheckVectorFiles(Path.Combine(temp, "vector"));
            CheckNativeVectors(Path.Combine(temp, "vector-images"));
            CheckFormatHints(Path.Combine(temp, "format-hints"));
            CheckImportDrop(Path.Combine(temp, "drops"));
            CheckExportDrop(Path.Combine(temp, "outgoing"));
            CheckExports(temp);
            CheckImageSet(Path.Combine(temp, "多图导出"));
            CheckImageGroups(Path.Combine(temp, "image-groups"));
            CheckShortcuts(Path.Combine(temp, "keys"));
            CheckPanelKeys(Path.Combine(temp, "panel-keys"));
            CheckDelivery();
            CheckDiagnostics(temp);
            RunIsolated("--languages", 40);
            RunIsolated(args.Contains("--screenshots") ? "--panel --english --screenshots" : "--panel --english", 100);
            RunIsolated("--clipboard", 80);
            RunIsolated(args.Contains("--screenshots") ? "--panel --screenshots" : "--panel", 180);
            Console.WriteLine($"PASS core and integration ({checks} assertions)");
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

    private static void CheckSampleBatch(string path)
    {
        using (var history = new History(path))
        {
            Entry Sample(string note) => new(Text(note).Item.With(sample: true));
            history.AddSamples([Sample("older")]);
            var added = history.InsertSamples(new[] { "older", "pin", "copy", "rename", "save", "edit", "unchanged" }.Select(Sample));
            Check(added.Length == 6, "batch contains only newly inserted examples");
            history.Pin(added[0].Id);
            history.Add(Text("copy"));
            history.Rename(added[2].Id, "my title");
            var group = new ClipGroup("我的示例");
            history.SaveGroup(group, [added[3].Id]);
            history.Edit(added[4].Id, "edited");
            Check(history.UndoSamples(added) == 1 && history.UndoSamples(added) == 0, "undo skips modified entries and earlier batches");
            Check(history.Items.Single(c => c.Sample).Text == "older" && history.Items.Any(c => c.Title == "my title") &&
                history.Items.Any(c => c.Groups.Contains(group.Key)), "retain old and promoted examples");
        }
        using var again = new History(path);
        Check(again.Items.Length == 6 && again.Items.All(c => c.Text != "unchanged"), "batch undo persists");
    }

    private static void CheckIntroduction(string path)
    {
        using (var initial = new History(path))
            Check(initial.Settings.WelcomePending, "fresh installation offers a tour");
        using (var background = new History(path))
        {
            Check(background.Settings.WelcomePending, "background-only launch keeps welcome invitation");
            var settings = background.Settings.Clone();
            settings.WelcomePending = false;
            background.Save(settings);
        }
        using (var returning = new History(path))
            Check(!returning.Settings.WelcomePending, "welcome not repeated on upgrade");
        using var demo = History.Demo([]);
        Check(!demo.Settings.WelcomePending && !new Preferences().WelcomePending, "no interruption in demo or legacy profile");
        var notes = ReleaseNotes.All;
        Check(notes.Count >= 17 && notes.First().Number.ToString() == ReleaseNotes.Current &&
            notes.All(n => n.Changes.Length > 0), "bundle current Windows release notes");
        Check(notes.Select(n => n.Number).SequenceEqual(notes.Select(n => n.Number).Distinct().OrderByDescending(v => v)),
            "numeric Windows release order");
        Check(ReleaseNotes.PublicUrl.EndsWith("/windows-" + ReleaseNotes.Current + "-preview") &&
            notes.SelectMany(n => n.Changes).All(s => !s.Contains("](")), "explicit Windows-only release link and offline text");
    }

    private static void CheckProcessNames(string path)
    {
        var legacy = "KeePassXC.exe，weixin; code\r\nnotepad";
        var preferences = new Preferences { Exclusions = legacy };
        Check(ProcessNames.Read(legacy).Length == 4 && preferences.IsExcluded("KEEPASSXC") &&
            preferences.IsExcluded("") && !new Preferences { Exclusions = "" }.IsExcluded(""), "legacy exclusions and unknown sources");
        var programs = ProcessNames.FromFiles(["One.exe", "one.EXE", "我的工具.beta.exe", "My Tool.EXE"]);
        Check(programs.SequenceEqual(new[] { "One", "我的工具.beta", "My Tool" }), "file picker only keeps stems");
        var updated = ProcessNames.Add(legacy, [.. programs, "Code.EXE", "keepassxc"]);
        var clone = preferences.Clone();
        clone.Exclusions = updated;
        Check(ProcessNames.Read(updated).Length == 7 && clone.IsExcluded("我的工具.beta") && !preferences.IsExcluded("我的工具.beta"),
            "add without case or extension duplicates");
        Check(ProcessNames.Read(ProcessNames.Remove(updated, ["ONE", "notepad"])).Length == 5, "bulk removal");
        Fails<InvalidDataException>(() => ProcessNames.FromFiles(["bad,name.exe"]), "separators in executable names");
        Fails<InvalidDataException>(() => ProcessNames.Add("", ["good", @"C:\tools\bad.exe"]), "no paths");
        Fails<InvalidDataException>(() => ProcessNames.Add("", ["A*.exe"]), "no wildcard programs");
        Fails<InvalidDataException>(() => ProcessNames.Add("", Enumerable.Range(0, 1025).Select(i => "app" + i).ToArray()), "bounded exclusion list");
        using (var store = new History(path)) store.Save(clone);
        using var reloaded = new History(path);
        Check(reloaded.Settings.Exclusions == updated && reloaded.Settings.IsExcluded("My Tool") &&
            reloaded.Settings.IsExcluded("KeePassXC"), "persist and re-index process exclusions after restart");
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
