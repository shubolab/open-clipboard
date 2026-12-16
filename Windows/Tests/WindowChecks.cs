using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPreviews(MainWindow panel, History history, bool screenshots)
    {
        PinnedPreview Offscreen(Row row)
        {
            var view = panel.GetPreview(row);
            view.Left = view.Top = -24000;
            view.ShowActivated = view.ShowInTaskbar = false;
            view.Show();
            Pump();
            return view;
        }

        var imageRow = panel.List.Items.Cast<Row>().Single(r => r.Clip.Kind == Kind.Image);
        var colorRow = panel.List.Items.Cast<Row>().Single(r => r.Clip.Kind == Kind.Color);
        var image = Offscreen(imageRow);
        var color = Offscreen(colorRow);
        WaitFor(() => image.Detail.Picture.Source is BitmapSource { PixelWidth: 1280 }, "detached preview renders the original image");
        Check(image.IsVisible && color.IsVisible && color.Detail.HexCode.Text == "#7164E8" && image.Detail.Edit.IsVisible,
            "separate interactive windows for pictures and color samples");
        if (screenshots)
        {
            var bitmap = new RenderTargetBitmap((int)image.Surface.ActualWidth, (int)image.Surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(image.Surface);
            File.WriteAllBytes(".build/previews/detached.png", Pictures.AsPng(bitmap));
        }
        color.Stay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!color.Topmost && image.Topmost, "toggle always-on-top on just one preview");
        CheckImageEditor(panel, history, imageRow, image, screenshots);
        KeyDown(image, Key.Escape);
        Check(!image.IsVisible && image.Detail.Picture.Source == null && color.IsVisible, "closing a preview releases its image only");
        var clip = colorRow.Clip;
        var change = panel.ModifyLibrary(store => { store.Rename(clip.Id, "品牌紫"); return true; });
        WaitFor(() => change.IsCompleted && change.Result && color.Detail.Info.Text.StartsWith("品牌紫"), "sync metadata in detached preview");
        change = panel.ModifyLibrary(store => { store.Edit(clip.Id, "#BBDDFF"); return true; });
        WaitFor(() => change.IsCompleted && change.Result && !color.IsVisible, "changing content invalidates stale preview");
        change = panel.ModifyLibrary(store => { store.Edit(clip.Id, clip.Text); store.Rename(clip.Id, clip.Title); return true; });
        WaitFor(() => change.IsCompleted && change.Result && history.Get(clip.Id).Item.Digest == clip.Digest, "restore preview fixture");
    }

    private static void CheckSidebar(MainWindow panel, History history, SerialWorker worker, Action<string> render)
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string Count(string key)
        {
            var tab = panel.SideTabs.Children.Cast<Button>().Single(b => (string)b.Tag == key);
            return ((TextBlock)((DockPanel)tab.Content).Children[1]).Text;
        }
        panel.Width = 806;
        Pump();
        Check(panel.TabBar.IsVisible && !panel.Sidebar.IsVisible, "wide shortcut panel remains compact");
        panel.Open();
        WaitFor(() => panel.Sidebar.IsVisible && Count("All") == "8" && Count("Pinned") == "1",
            "standalone sidebar and unfiltered group counts");
        Check(!panel.TabBar.IsVisible && panel.SideTabs.Children.Count == panel.Tabs.Children.Count,
            "one set of groups in both layouts");
        render("standalone");
        panel.ChangeFilter(Filter.All);
        panel.List.Focus();
        Pump();
        KeyDown(panel, Key.Left);
        Check(panel.SideTabs.IsKeyboardFocusWithin, "list enters sidebar via left");
        KeyDown(panel, Key.Down);
        Pump();
        Check(panel.SideTabs.Children[1].IsKeyboardFocused && panel.List.Items.Count == 1,
            "sidebar down retains focus and switches to pinned");
        KeyDown(panel, Key.Home);
        Pump();
        KeyDown(panel, Key.Right);
        Check(panel.List.IsKeyboardFocusWithin && panel.List.Items.Count == 8, "return to candidate list");
        Click(panel.SideTabs.Children.Cast<Button>().Single(b => (string)b.Tag == "Image"));
        worker.Run(() => true).Wait();
        Pump();
        Check(history.Layout.LastGroup == "Image" && panel.List.Items.Count == 1, "sidebar switches and remembers group");
        panel.Search.Text = "__no_match__";
        Pump();
        Check(panel.List.Items.Count == 0 && Count("Image") == "1", "sidebar count ignores live search");
        panel.Search.Clear();
        panel.ChangeFilter(Filter.All);
        panel.MoveSelection(1, true);
        var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
        Click(panel.SidebarButton);
        worker.Run(() => true).Wait();
        Pump();
        Check(panel.TabBar.IsVisible && history.Layout.HideSidebar, "collapse sidebar without changing width");
        Click(panel.SidebarButton);
        panel.Width = 599;
        Pump();
        Check(panel.TabBar.IsVisible && !panel.SidebarButton.IsVisible, "narrow window temporarily falls back to tabs");
        panel.Width = 600;
        panel.Height = 418;
        Pump();
        Check(panel.Sidebar.IsVisible && panel.SideScroll.ScrollableHeight > 0 && panel.List.ActualWidth > 382,
            "reveal sidebar at threshold with scrollable groups");
        panel.ChangeFilter("Color");
        render("standalone-small");
        Check(panel.SideScroll.VerticalOffset > 0, "selecting the last sidebar group brings it into view");
        panel.Width = 806;
        panel.Height = 736;
        panel.ChangeFilter(Filter.All);
        panel.MoveSelection(1, true);
        Click(panel.WindowMode);
        Pump();
        Check(!panel.Sidebar.IsVisible && panel.TabBar.IsVisible && panel.List.SelectedItems.Count == 2 &&
            ids.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)), "mode switch preserves selection");
        panel.Width = 436;
        Click(panel.WindowMode);
        panel.Refresh();
        Pump();
        Check(panel.ModeIcon.Kind == "Collapse" && !panel.Sidebar.IsVisible && !panel.WindowCommands.IsVisible,
            "switch back to narrow standalone before opening secondary windows");
    }

    private static void CheckWindowLayout(string path)
    {
        var layout = new WindowLayout();
        const string first = "device-201-primary", other = "device-470-secondary";
        Check(layout.Desired(first, true, 1000) == (806, 800) &&
            layout.Desired(other, false, 1100) == (436, 840), "default widths and screen height cap");
        Check(layout.Resized(first, true, double.NaN, 444) == layout &&
            layout.Resized(first, true, 684, 380) == layout &&
            layout.Resized(other, false, 18000, 700) == layout, "do not save invalid or minimized sizes");
        Check(layout.InspectorBounds == null && layout.WithInspector(first, double.NaN, 40, 850, 492) == layout &&
            layout.WithInspector(first, 10, 10, 400, 300) == layout, "reject invalid inspector placement");
        var sized = layout.WithInspector(other, -3, 42, 907, 513).Resized(first, true, 720, 679).Resized(first, false, 426, 603)
            .WithPreview(459, 402).Resized(other, true, 968.5, 739).Resized(first, true, 769, 542).With("Image", true);
        Check(layout.PreviewSize == (490, 496) && layout.WithPreview(10, 10) == layout, "independent preview limits");
        var area = new System.Drawing.Rectangle(-2000, -200, 2000, 1000);
        var size = new System.Drawing.Size(490, 496);
        var parent = new System.Drawing.Rectangle(-1930, -170, 806, 830);
        var right = PanelPlacement.Beside(area, size, parent, 0);
        var cascade = PanelPlacement.Beside(area, size, parent, 1);
        Check(right.Left > parent.Right && cascade.Top > right.Top && area.Contains(cascade),
            "offset independent windows on a negative screen");
        parent.X = -825;
        Check(PanelPlacement.Beside(area, size, parent, 0).Right < parent.Left, "preview uses free space on left");
        Check(area.Contains(PanelPlacement.Beside(area, new System.Drawing.Size(3500, 2200), parent, 3)),
            "fit preview entirely within display work area");
        Check(layout.Desired(first, true, 1000).Width == 806 && !layout.HideSidebar, "immutable layout snapshots");
        using (var history = new History(path))
        {
            history.SaveLayout(sized);
            history.Add(new Entry(Clip.FromText("preserve this note", "local")));
            history.MoveGroup("Text", 0);
        }
        string file = Path.Combine(path, "history.sqlite");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(first), "monitor identifiers stay encrypted");
        using (var history = new History(path))
        {
            var restored = history.Layout;
            Check(restored.InspectorDevice == other && restored.InspectorBounds == (-3, 42, 907, 513),
                "inspector remembers position relative to display work area");
            Check(restored.PreviewSize == (459, 402), "keep preview size when browser dimensions change");
            Check(restored.Desired(first, true, 980) == (769, 542) && restored.Desired(first, false, 980) == (426, 603) &&
                restored.Desired(other, true, 980) == (968.5, 739) && restored.HideSidebar, "separate monitor and panel sizes");
            string Start(ResumeMode mode, bool copied) => restored.InitialGroup(history.Groups, mode, copied);
            Check(Start(ResumeMode.UnlessCopied, false) == "Image" && Start(ResumeMode.UnlessCopied, true) == "Text",
                "cold start reopens last collection unless a new clip arrived");
            Check(Start(ResumeMode.Always, true) == "Image" && Start(ResumeMode.Reset, false) == "Text",
                "reset uses first reordered collection");
            history.DeleteGroup("Image");
            Check(Start(ResumeMode.Always, false) == "Text", "fall back after deletion");
        }
        using (var database = new Database(file))
            database.Execute("UPDATE window_layout SET data=?", new byte[] { 0, 1, 2 });
        using var reopened = new History(path);
        Check(!reopened.Layout.HideSidebar && reopened.Items.Length == 1, "corrupt sizes cannot lock out history");
    }
}
