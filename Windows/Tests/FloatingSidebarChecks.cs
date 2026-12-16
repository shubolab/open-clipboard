using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFloatingSidebar(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var prefs = store.Settings.Clone();
        prefs.HideExtraGroups = false; // Exercise overflow even on short displays.
        store.Save(prefs);
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21000, Top = -21000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 736
        };
        void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            worker.Run(() => true).Wait();
            Pump();
        }
        Button Tab(string key) => panel.SideTabs.Children.Cast<Button>().Single(b => (string)b.Tag == key);
        TextBlock Count(Button b) => (TextBlock)((DockPanel)b.Content).Children[1];
        panel.Show();
        WaitFor(() => panel.SidebarButton.IsVisible && panel.TabBar.IsVisible && panel.List.Items.Count == 8,
            "floating defaults to tabs with a discoverable sidebar toggle");
        panel.Search.Text = "湖畔";
        Pump();
        var source = panel.List.ItemsSource;
        Click(panel.SidebarButton);
        var all = Tab(Filter.All);
        WaitFor(() => Count(all).Text == "8", "floating counts reflect whole groups");
        Check(panel.List.Items.Count == 1 && panel.Search.Text == "湖畔" && panel.List.ItemsSource == source &&
            panel.Sidebar.IsVisible && !panel.TabBar.IsVisible && store.Layout.FloatingSidebar && !store.Layout.HideSidebar,
            "showing sidebar preserves same live query and collection");
        Check(!Count(all).IsVisible && ((string)all.ToolTip).Contains("8 条") && AutomationProperties.GetItemStatus(all) == "8 条" &&
            !panel.CreateLabel.IsVisible && panel.SideCreate.IsVisible && panel.SideDatabase.IsVisible &&
            panel.FindGroupButton.IsVisible, "compact navigation exposes counts and management commands");
        panel.Search.Clear();
        Pump();
        RenderExample(panel, "floating-sidebar", screenshots);
        panel.MoveSelection(1, true);
        var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
        source = panel.List.ItemsSource;
        panel.Width = 563;
        Pump();
        Check(!Count(all).IsVisible && panel.Sidebar.Width == 70, "compact just below breakpoint");
        panel.Width = 564;
        Pump();
        Check(all == Tab(Filter.All) && Count(all).IsVisible && Count(all).Text == "8" && panel.CreateLabel.IsVisible &&
            panel.Sidebar.Width == 182 && panel.List.ItemsSource == source && ids.Length == 2 &&
            ids.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)), "resize in place preserves multi-selection");
        RenderExample(panel, "floating-expanded", screenshots);
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        Check(!panel.SidebarButton.IsVisible && panel.List.Narrow && panel.SideScroll.ScrollableHeight > 0 &&
            !panel.RecordStatus.IsVisible && panel.RecordButton.IsVisible && !panel.SearchHint.IsVisible &&
            panel.Search.ActualWidth > 145 && panel.Count.ActualWidth > 30, "minimum width preserves search and selection controls");
        RenderExample(panel, "floating-narrow", screenshots);
        panel.Search.Text = "missing-test";
        Pump();
        Check(panel.Empty.IsVisible && panel.EmptyButton.IsVisible && panel.ClearSearch.IsVisible, "no results command stays visible");
        RenderExample(panel, "floating-empty", screenshots);
        panel.Search.Clear();
        panel.List.Focus();
        Pump();
        KeyDown(panel, Key.Left);
        KeyDown(panel, Key.End);
        Pump();
        Check(panel.SideScroll.VerticalOffset > 0 && panel.SideTabs.IsKeyboardFocusWithin, "reveal offscreen group in compact mode");
        KeyDown(panel, Key.Home);
        KeyDown(panel, Key.Right);
        Pump();
        Check(panel.List.Items.Count == 8 && panel.List.IsKeyboardFocusWithin && !panel.SearchHint.IsVisible, "return to list");
        panel.SwitchView(ViewMode.Grid);
        Pump();
        panel.NumberVisibleRows();
        RenderExample(panel, "floating-grid", screenshots);
        var grid = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
        var stamp = (TextBlock)grid.Template.FindName("GridTime", grid);
        Check(!stamp.IsVisible && ((Border)grid.Template.FindName("Shortcut", grid)).IsVisible,
            "modifier numbers never overlap narrow timestamps");
        panel.List.Tag = null;
        Pump();
        Check(stamp.IsVisible, "restore grid timestamps on release");
        panel.SwitchView(ViewMode.Compact);
        Click(Tab("Image"));
        Check(panel.List.Items.Count == 1 && store.Layout.LastGroup == "Image", "filter in compact mode");
        Click(all);
        RenderExample(panel, "floating-compact", screenshots);
        panel.Width = 764;
        panel.Height = 736;
        Pump();
        Check(panel.RecordStatus.IsVisible && panel.SearchHint.IsVisible && !panel.List.Narrow, "restore full-width affordances");
        Click(panel.WindowMode);
        Click(panel.SidebarButton);
        Check(store.Layout.HideSidebar && store.Layout.FloatingSidebar && !panel.Sidebar.IsVisible,
            "standalone preference independent of floating");
        Click(panel.WindowMode);
        Check(panel.Sidebar.IsVisible && panel.ModeIcon.Kind == "Expand", "restore floating choice");
        Click(panel.SidebarButton);
        Check(!store.Layout.FloatingSidebar && store.Layout.HideSidebar && panel.TabBar.IsVisible && panel.Search.IsKeyboardFocused,
            "switch floating panel back to top tabs");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
