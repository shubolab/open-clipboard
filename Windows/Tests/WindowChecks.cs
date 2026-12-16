using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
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
        var sized = layout.Resized(first, true, 720, 679).Resized(first, false, 426, 603)
            .Resized(other, true, 968.5, 739).Resized(first, true, 769, 542).With("Image", true);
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
