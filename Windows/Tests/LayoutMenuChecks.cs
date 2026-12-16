using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLayoutMenu(SerialWorker worker)
    {
        using var store = History.Demo(Enumerable.Range(0, 40).Select(i => Text("清单  " + i)));
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21000, Top = -22000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 542
        };
        panel.Show();
        Pump();
        var scroll = (ScrollViewer)panel.List.Template.FindName("ListScroll", panel.List);
        MenuItem Pick(string gesture, bool more = true) => panel.LayoutMenu(more).Items.OfType<MenuItem>()
            .Single(i => i.InputGestureText == gesture);
        void Click(MenuItem item)
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            worker.Run(() => true).Wait();
            Pump();
        }
        Check(panel.LayoutMenu(true).PlacementTarget == panel.SettingsButton &&
            panel.LayoutMenu(false).PlacementTarget == panel.LayoutButton, "menus use their own visible anchor");
        var placement = panel.LayoutMenu(true).CustomPopupPlacementCallback;
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var menu = new Size(231 * scale, 392 * scale);
            var button = new Size(31 * scale, 31 * scale);
            var positions = placement(menu, button, new Point());
            Check(positions.Length == 2 && positions.All(p => p.Point.X + menu.Width == button.Width) &&
                positions[0].Point.Y == button.Height && positions[1].Point.Y == -menu.Height,
                "menu aligns inward above or below its button at scale " + scale);
        }
        panel.Search.Text = "清单";
        panel.MoveSelection(1, true);
        scroll.ScrollToVerticalOffset(810);
        Pump();
        var y = scroll.VerticalOffset;
        var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
        var height = panel.List.ActualHeight;
        Click(Pick("Ctrl+/", false));
        Check(!panel.Footer.IsVisible && panel.List.ActualHeight >= height + 42 && panel.Toast.IsVisible &&
            panel.ToastText.Text.Contains("右键齿轮") && store.Settings.HideFooter, "hide from footer and show recovery hint");
        Check(y > 700 && Math.Abs(scroll.VerticalOffset - y) < 1 && panel.Search.Text == "清单" &&
            ids.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)), "toolbar toggle preserves viewport, selection, query");
        Check(AutomationProperties.GetItemStatus(Pick("Ctrl+1")) == "当前布局" &&
            AutomationProperties.GetName(Pick("Ctrl+3")) == "网格视图", "layout choices expose name and state");
        Click(Pick("Ctrl+1"));
        Check(Math.Abs(scroll.VerticalOffset - y) < 1 && panel.List.SelectedItems.Count == 2, "same layout retains position");
        Click(Pick("Ctrl+3"));
        Check(panel.CurrentView == ViewMode.Grid && panel.List.SelectedIndex == 0 && panel.Search.Text == "清单" &&
            !panel.Footer.IsVisible, "layout remains available when footer hidden");
        Click(Pick("Ctrl+B"));
        Check(panel.Sidebar.IsVisible, "toggle sidebar from gear");
        Click(Pick("Ctrl+/"));
        Check(panel.Footer.IsVisible && !store.Settings.HideFooter, "restore footer from gear");
        panel.Activate();
        panel.SettingsButton.Focus();
        Pump();
        Check(Keyboard.FocusedElement == panel.SettingsButton, "keyboard reaches the gear");
        KeyDown(panel, Key.Apps);
        Pump();
        ContextMenu? Menu(DependencyObject? node)
        {
            if (node is ContextMenu popup) return popup;
            if (node != null)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (Menu(VisualTreeHelper.GetChild(node, i)) is ContextMenu result) return result;
            return null;
        }
        // A private non-interactive station has no system input capture.
        // Verify the actual popup and the focused item in its own focus scope.
        var open = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(s => Menu(s.RootVisual))
            .Single(m => m is { IsOpen: true } && m.PlacementTarget == panel.SettingsButton)!;
        Check(open.IsVisible && FocusManager.GetFocusedElement(open) is MenuItem item &&
            AutomationProperties.GetItemStatus(item) == "当前布局", "keyboard menu targets current layout");
        open.IsOpen = false;
        Pump();
        Click(Pick("Ctrl+,"));
        Check(panel.Page.Content is SettingsPage, "gear menu and left click reach settings");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
