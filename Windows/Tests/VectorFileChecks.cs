using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckVectorFiles(string root)
    {
        Directory.CreateDirectory(root);
        string FileOf(string name, byte[] data)
        {
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, data);
            return path;
        }
        string lake = FileOf("窗外的晚霞.SvG", VectorLake);
        string bitmap = FileOf("窗外的湖.PNG", Pixels());
        string dynamic = FileOf("动态图.svg", Encoding.UTF8.GetBytes("<svg><animate/></svg>"));
        string large = FileOf("超过上限.svg", new byte[SvgDocument.Limit + 1]);
        var p = new Preferences { SplitFiles = false };
        Entry Read(params string[] paths) => FileCapture.AddSnapshots(
            new CaptureInput("explorer", ["CF_HDROP"]) { Paths = paths }.Filter(p), p).Entries.Single();
        Check(!p.FileImages && Read(lake).Snapshots.Length == 0, "SVG retention is opt-in");
        p.FileImages = true;
        var current = FilePreview.Read(lake, default);
        Check(current.Size == VectorLake.Length && current.Description == "SVG  ·  720 × 420" &&
            current.Image?.PixelWidth == 1600 && current.Image.PixelHeight == 933, "local SVG dimension label and pixels");
        Fails<InvalidDataException>(() => FilePreview.Read(dynamic, default), "no animated SVG preview");
        try { FilePreview.Read(large, default); throw new Exception("Oversized SVG was read"); }
        catch (InvalidDataException e) { Check(e.Message.Contains("512 KiB"), "correct KiB read limit"); }
        Fails<InvalidDataException>(() => new FileSnapshot(0, "not.svg", Pixels()), "do not trust vector filename");
        Fails<InvalidDataException>(() => new FileSnapshot(0, "not.png", VectorLake), "do not sniff SVG in a bitmap");
        p.Rules = [new(ExclusionField.Format, Comparison.Exact, "image/svg+xml")];
        var filtered = Read(lake, bitmap);
        Check(filtered.Snapshots.Single().Slot.Index == 1 && filtered.Item.Paths.Length == 2, "exclude only SVG snapshot");
        p.Rules = [new(ExclusionField.Format, Comparison.Exact, "PNG")];
        Check(Read(lake, bitmap).Snapshots.Single().Format == "SVG", "exclude only PNG snapshot");
        p.Rules = [new(ExclusionField.Format, Comparison.Exact, "public.image", pasteNowKind: "pasteboardType")];
        Check(Read(lake, bitmap).Snapshots.Length == 0, "portable image rule applies to both representations");
        p.Rules = [new(ExclusionField.Format, Comparison.Exact, "public.svg-image", pasteNowKind: "pasteboardType")];
        Check(Read(lake, bitmap).Snapshots.Single().Format == "PNG", "portable SVG format rule");
        p.Rules = [p.Rules[0].Toggle()];
        var entry = Read(lake, dynamic, large, bitmap);
        Check(entry.Snapshots.Length == 2 && entry.Snapshots[0].Slot.Index == 0 && entry.Snapshots[1].Slot.Index == 3 &&
            entry.Snapshots[0].Bytes.SequenceEqual(VectorLake) && entry.Item.FileCount == 4, "unsupported vector files remain paths");
        File.Delete(lake);
        byte[] backup;
        using (var history = new History(Path.Combine(root, "history")))
        {
            var original = history.Add(entry);
            Check(history.Get(original.Id).Snapshots.Length == 0, "paths are lazy even with vector snapshots");
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            backup = stream.ToArray();
        }
        Check(backup[6] == 6 && !Encoding.UTF8.GetString(backup).Contains("<svg"), "encrypted archives signal SVG support");
        var imported = ArchiveFile.Read(new MemoryStream(backup));
        using var target = new History(Path.Combine(root, "restored"));
        target.ImportArchive(imported);
        var saved = target.GetSnapshot(target.Items.Single(), 0);
        Check(saved.Extension == ".svg" && saved.Bytes.SequenceEqual(VectorLake), "restore untouched vector source offline");
        Exports.SaveSnapshot(saved, lake, false);
        Check(File.ReadAllBytes(lake).SequenceEqual(VectorLake), "save exact retained SVG");
        Fails<InvalidDataException>(() => Exports.SaveSnapshot(saved, lake + ".html", false), "do not restore under HTML extension");
        backup[6] = 5;
        Fails<InvalidDataException>(() => ArchiveFile.Read(new MemoryStream(backup)), "version is authenticated");
    }

    private static void CheckVectorPanel(string root, SerialWorker worker, bool screenshots)
    {
        Directory.CreateDirectory(root);
        CheckNativeVectorPanel(worker, screenshots);
        var scene = Path.Combine(root, "湖畔晚风.svg");
        File.WriteAllBytes(scene, VectorLake);
        using var history = History.Demo([new Entry(Clip.FromFiles([scene], "explorer"),
            snapshots: [new FileSnapshot(0, scene, VectorLake)])]);
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -22200, Top = -22200,
            ShowActivated = false, ShowInTaskbar = false, Width = 500, Height = 592
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1, "vector file in history");
        panel.Detail((Row)panel.List.Items[0], false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        var pane = detail.Local!;
        Check(!pane.EnabledForGroup && pane.Stored.IsVisible && pane.Picture.Source == null, "no implicit loads");
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 1600 }, "explicit F4 SVG preview");
        Check(pane.Shown == null && pane.Summary.Text.StartsWith("原图  ·  SVG"), "live image first");
        File.Delete(scene);
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Shown != null && pane.Picture.Source is BitmapSource { PixelWidth: 1600 }, "SVG fallback");
        Check(pane.Summary.Text.Contains("原图缺失") && pane.Shown!.Format == "SVG" && pane.Stored.Content.ToString() == "另存快照",
            "identify SVG fallback and enable lossless save");
        detail.Body.Text = @"D:\旅行手记\湖畔晚风.svg";
        RenderExample(panel, "svg-snapshot", screenshots);
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
