using System;
using System.IO;
using System.Text;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFileUi(MainWindow panel, string path, Action<string> render)
    {
        var root = Directory.CreateDirectory(Path.Combine(path, "本机文件")).FullName;
        string lake = Path.Combine(root, "湖光山色.png"), notes = Path.Combine(root, "湖畔手记.md");
        var image = Examples.Create(DateTime.Now)[2].Image!;
        File.WriteAllBytes(lake, image);
        const string content = "# 湖畔手记\r\n\r\n清晨的风吹开薄雾。🍃\r\n\r\n- 08:15 湖边步道\r\n- 11:30 山下咖啡馆";
        File.WriteAllText(notes, content, Encoding.UTF8);
        var clip = Clip.FromFiles([notes, lake, @"\\server\folder\cloud.png"], "explorer");
        var row = new Row(clip, ["湖光"], DateTime.Now);
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        var pane = detail.Local!;
        Check(detail.CurrentTarget == lake && !pane.EnabledForGroup && pane.Picture.Source == null &&
            pane.Summary.Text.Contains("未读取"), "file browsing does not open documents on entry");
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 1280 }, "file image preview");
        Check(pane.Summary.Text.Contains("1280") && detail.Body.Text == lake && detail.Length.Text == "整组复制", "show dimensions and preserve original");
        // Avoid publishing a machine-specific temp directory in the gallery.
        detail.Body.Text = @"D:\旅行笔记\湖光山色.png";
        detail.Body.Select(8, 2);
        render("local-image");
        detail.Body.Text = lake;
        var popped = new PinnedPreview(panel, row, detail) { Left = -24000, Top = -24000, ShowInTaskbar = false,
            ShowActivated = false, Width = 366, Height = 350 };
        popped.Show();
        WaitFor(() => popped.Detail.Local?.Picture.Source != null, "detached file with content mode");
        Check(popped.Detail.CurrentTarget == lake && popped.Detail.Local!.Toggle.ActualWidth > 50, "detached selected page and access to toggle");
        Pump();
        Check(popped.Detail.Local!.Picture.ActualHeight > 36 && popped.Detail.Local.Picture.IsVisible, "image remains visible at minimum size");
        KeyDown(popped, Key.Left);
        WaitFor(() => popped.Detail.Local!.Document.Text == content, "detached file order");
        Check(detail.CurrentTarget == lake, "separate file positions");
        popped.Close();
        KeyDown(panel, Key.Left);
        WaitFor(() => pane.Document.Text == content, "group navigation loads text");
        Check(pane.Picture.Source == null && detail.Body.Text == notes && pane.Document.IsReadOnly, "file text and path remain separate");
        Theme.Apply("Dark");
        detail.Body.Text = @"D:\旅行笔记\湖畔手记.md";
        render("local-text");
        detail.Body.Text = notes;
        Theme.Apply("Light");
        File.WriteAllText(notes, "新手记");
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Document.Text == "新手记", "manual refresh does not use stale data");
        KeyDown(panel, Key.Right);
        KeyDown(panel, Key.Right);
        Check(pane.Picture.Source == null && pane.Document.Text == "" && pane.Detail.Text.Contains("本机"),
            "remote path cancels previous content and cannot be loaded");
        KeyDown(panel, Key.Left);
        KeyDown(panel, Key.Left);
        WaitFor(() => pane.Document.Text == "新手记" && pane.Picture.Source == null, "late response cannot overwrite page");
        File.Delete(notes);
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Detail.Text.Contains("未找到"), "deleted file keeps path");
        Check(pane.Document.Text == "" && detail.Body.Text == notes && detail.CurrentTarget == notes,
            "manual refresh does not leak last text");
        KeyDown(panel, Key.F4);
        KeyDown(panel, Key.Right);
        Check(!pane.EnabledForGroup && pane.Picture.Source == null && pane.Summary.Text.Contains("未读取"),
            "explicit stop applies to next item in group");
        KeyDown(panel, Key.F4);
        panel.ShowHistory();
        Pump();
        Check(!detail.IsLoaded && pane.Picture.Source == null, "switching away disposes content in flight");
    }
}
