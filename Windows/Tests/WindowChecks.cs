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
        color.Refresh(colorRow.Clip.WithColors(HexRecognition.Off));
        Pump();
        Check(color.IsVisible && color.Detail.Body.Text == "#7164E8" && color.Detail.Body.IsVisible &&
            !color.Detail.ColorContainer.IsVisible, "visible detached color preview changes to text when disabled");
        color.Refresh(colorRow.Clip);
        Pump();
        Check(color.Detail.ColorContainer.IsVisible && color.Detail.HexCode.Text == "#7164E8",
            "restore the same pinned preview without duplicating it");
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
        Check(layout.Moved(first, true, double.NaN, 0) == layout && layout.Moved(first, false, -99999, 30) == layout &&
            layout.Moved("", false, 40, 30) == layout, "ignore invalid display origins");
        var sized = layout.WithInspector(other, -3, 42, 907, 513).Resized(first, true, 720, 679).Resized(first, false, 426, 603)
            .Moved(first, true, 74, 96).Moved(first, false, 26, 20).Moved(other, true, 301, 18)
            .WithQuickList(true, 342).WithPreview(459, 402).Resized(other, true, 968.5, 739)
            .Resized(first, true, 769, 542).With("Image", true, true);
        Check(layout.WithQuickList(true, double.NaN) == layout && layout.WithQuickList(false, 120) == layout,
            "reject invalid candidate pane dimensions");
        Check(!layout.FloatingSidebar && sized.With(hideSidebar: false).FloatingSidebar, "independent opt-in floating sidebar");
        Check(layout.PreviewSize == (490, 496) && layout.WithPreview(10, 10) == layout, "independent preview limits");
        var area = new System.Drawing.Rectangle(-2000, -200, 2000, 1000);
        var size = new System.Drawing.Size(490, 496);
        var bounds = new System.Drawing.Rectangle(-2000, -200, 2000, 1040);
        var cursor = new System.Drawing.Point(-45, 752);
        System.Drawing.Rectangle Place(PanelAnchor mode, (double X, double Y)? pos = null, System.Drawing.Point? icon = null) =>
            PanelPlacement.Place(bounds, area, size, cursor, mode, pos, 1.5, icon);
        Check(Place(PanelAnchor.Previous) == Place(PanelAnchor.Center, (100, 90)) &&
            Place(PanelAnchor.Center).Location == new System.Drawing.Point(-1245, 52), "center before user moves");
        Check(Place(PanelAnchor.Previous, sized.Position(first, true)).Location == new System.Drawing.Point(-1889, -56),
            "use display-relative device-independent coordinates at 150 percent");
        var clipped = Place(PanelAnchor.Previous, (10000, -12));
        Check(clipped.Right == area.Right - 12 && clipped.Top == area.Top + 12, "clamp old positions after display changes");
        var mouse = PanelPlacement.Calculate(area, size, cursor, true);
        Check(Place(PanelAnchor.Pointer, (100, 90)) == mouse && Place(PanelAnchor.Taskbar, null, cursor) == mouse,
            "pointer and tray overflow avoid the work area edges");
        var corner = Place(PanelAnchor.Taskbar);
        Check(corner.Bottom == area.Bottom - 12 && corner.Right == area.Right - 12 &&
            Place(PanelAnchor.Taskbar, null, new System.Drawing.Point(-1400, 816)).X == -1400,
            "taskbar hotkey uses corner and tray clicks use the icon");
        var left = PanelPlacement.Place(new(-2040, -200, 2040, 1000), area, size, cursor, PanelAnchor.Taskbar, null, 1, new(-2020, 35));
        var top = PanelPlacement.Place(new(-2000, -240, 2000, 1040), area, size, cursor, PanelAnchor.Taskbar, null, 1);
        Check(left.Left == area.Left + 12 && left.Y == 35 && top.Top == area.Top + 12, "left and top taskbars");
        PanelAnchor LegacyAnchor(string json)
        {
            var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Preferences));
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return ((Preferences)serializer.ReadObject(input)).Anchor;
        }
        Check(LegacyAnchor("{\"NearPointer\":true}") == PanelAnchor.Pointer &&
            LegacyAnchor("{\"NearPointer\":false}") == PanelAnchor.Previous, "upgrade both legacy placement choices");
        var parent = new System.Drawing.Rectangle(-1930, -170, 806, 830);
        var right = PanelPlacement.Beside(area, size, parent, 0);
        var cascade = PanelPlacement.Beside(area, size, parent, 1);
        Check(right.Left > parent.Right && cascade.Top > right.Top && area.Contains(cascade),
            "offset independent windows on a negative screen");
        parent.X = -825;
        Check(PanelPlacement.Beside(area, size, parent, 0).Right < parent.Left, "preview uses free space on left");
        Check(area.Contains(PanelPlacement.Beside(area, new System.Drawing.Size(3500, 2200), parent, 3)),
            "fit preview entirely within display work area");
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var original = new System.Drawing.Rectangle(area.Left + 12, area.Top + 14, (int)(436 * scale), 890);
            var wide = PanelPlacement.ReaderFrame(area, original, scale)!.Value;
            Check(wide.Left == original.Left && wide.Top == original.Top && wide.Height == original.Height &&
                wide.Width >= PanelPlacement.MinPreviewWidth * scale && area.Contains(wide), "grow to the right at " + scale);
            original.X = area.Right - original.Width - 12;
            wide = PanelPlacement.ReaderFrame(area, original, scale)!.Value;
            var anchor = new PanelPlacement.ReaderAnchor(first, original, scale);
            Check(wide.Right == original.Right && area.Contains(wide) && anchor.Fold(area, wide, first, scale) == original,
                "grow to the left and fold exactly at " + scale);
            Check(PanelPlacement.ReaderFrame(area, wide, scale) == null, "avoid growing twice at " + scale);
            anchor.Moved = true;
            wide.X = area.Left + 75;
            var folded = anchor.Fold(area, wide, first, scale);
            Check(folded.Left == wide.Left && folded.Width == original.Width, "user placement wins at " + scale);
            var moved = anchor.Fold(area, wide, other, 1);
            Check(moved.Width == 436 && area.Contains(moved), "fold across DPI change at " + scale);
        }
        var small = new System.Drawing.Rectangle(0, 0, 1024, 720);
        Check(PanelPlacement.ReaderFrame(small, new(4, 5, 654, 700), 1.5) == null &&
            PanelPlacement.ReaderFrame(small, new(-21500, -21500, 436, 500), 1) == null, "small screen and offscreen fallback");
        var limited = PanelPlacement.ReaderFrame(small, new(582, 12, 436, 600), 1.25)!.Value;
        Check(small.Contains(limited) && limited.Width == 1000 && limited.Right == 1012, "fit available work area exactly");
        var placed = PanelPlacement.DroppedPreview(area, size, new(-1200, 100), 1.5);
        Check(placed.Left == -1365 && placed.Top == 61 && placed.Size == size, "drop a scaled preview by its title bar");
        Check(PanelPlacement.DroppedPreview(area, size, new(-1, 790), 1.0).Right == -12 &&
            PanelPlacement.DroppedPreview(area, size, new(-2000, -200), 2.0).Location == new System.Drawing.Point(-1988, -188),
            "clamp dropped previews to both taskbar edges");
        Check(layout.Desired(first, true, 1000).Width == 806 && !layout.HideSidebar, "immutable layout snapshots");
        using (var history = new History(path))
        {
            Check(history.Settings.Anchor == PanelAnchor.Taskbar, "new profiles use the taskbar");
            var prefs = history.Settings.Clone();
            prefs.Anchor = PanelAnchor.Center;
            prefs.RecallStandalone = true;
            history.Save(prefs);
            history.SaveLayout(sized);
            history.Add(new Entry(Clip.FromText("preserve this note", "local")));
            history.MoveGroup("Text", 0);
        }
        string file = Path.Combine(path, "history.sqlite");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(first), "monitor identifiers stay encrypted");
        using (var history = new History(path))
        {
            var restored = history.Layout;
            Check(history.Settings.RecallStandalone, "standalone shortcut preference survives upgrade");
            Check(restored.FloatingSidebar && restored.HideSidebar, "both sidebar preferences survive encrypted restart");
            Check(history.Settings.Anchor == PanelAnchor.Center && restored.Position(first, true) == (74, 96) &&
                restored.Position(first, false) == (26, 20) && restored.Position(other, true) == (301, 18) &&
                restored.Position(other, false) == null, "independent encrypted origins survive resize, reorder and restart");
            Check(restored.InspectorDevice == other && restored.InspectorBounds == (-3, 42, 907, 513),
                "inspector remembers position relative to display work area");
            Check(restored.PreviewSize == (459, 402), "keep preview size when browser dimensions change");
            Check(restored.QuickListWidth == 342 && restored.HideQuickList, "store quick list separately from history and pinned preview");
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
