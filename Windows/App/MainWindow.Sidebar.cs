using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly Dictionary<string, TextBlock> sideCounts = [];
    private CancellationTokenSource? countWork;
    private Clip[]? countedItems;
    private DateTime countedDate;

    private bool compactSidebar;
    private bool RoomForSidebar => !standalone || ActualWidth >= 600;
    private bool ShowSidebar => standalone ? RoomForSidebar && !layout.HideSidebar : layout.FloatingSidebar;

    private void UpdateFrame()
    {
        bool home = Page.Content == null;
        bool sidebar = ShowSidebar;
        bool changed = sidebar != (Sidebar.Visibility == Visibility.Visible);
        bool lostFocus = !sidebar && Sidebar.IsKeyboardFocusWithin || sidebar && TabBar.IsKeyboardFocusWithin;
        bool compact = sidebar && ActualWidth < 564;
        if (compact != compactSidebar) FitSidebar(compact);
        Sidebar.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        TabBar.Visibility = sidebar ? Visibility.Collapsed : Visibility.Visible;
        TabRow.Height = new GridLength(sidebar ? 13 : 55);
        SidebarButton.Visibility = home && RoomForSidebar && ActualWidth >= 410 ? Visibility.Visible : Visibility.Collapsed;
        SidebarButton.ToolTip = (sidebar ? Words.Hide : Words.Show) + Words.SidebarShortcut;
        FitWindowButtons();
        ModeIcon.Kind = standalone ? "Collapse" : "Expand";
        string modeAction = !standalone ? Words.Standalone : returnTarget != null && preferences.AutoPaste ?
            Words.FloatHint : Words.Float;
        WindowMode.ToolTip = modeAction + "  Ctrl+Shift+Space";
        System.Windows.Automation.AutomationProperties.SetName(WindowMode, modeAction);
        WindowCommands.Visibility = standalone && ActualWidth >= 450 ? Visibility.Visible : Visibility.Collapsed;
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Kind = maximized ? "Restore" : "Maximize";
        Maximize.ToolTip = maximized ? Words.RestoreDown : Words.Maximize;
        if (sidebar) CountSidebar();
        else if (changed && countWork != null)
        {
            countWork.Cancel();
            countedItems = null;
        }
        if (changed && IsVisible) Dispatcher.BeginInvoke(new Action(RevealGroup));
        if (lostFocus && home && IsVisible && !switchingMode) FocusBrowser();
    }

    private void FitWindowButtons()
    {
        bool home = Page.Content == null;
        var buttons = standalone ? FloatingButtons.Both : preferences.PanelButtons;
        // A pinned popup must always offer a direct way back. While pinned,
        // the one-button window layout temporarily shows the pin instead.
        bool showWindow = buttons == FloatingButtons.Both || buttons == FloatingButtons.Window && !Topmost;
        WindowMode.Visibility = home && showWindow ? Visibility.Visible : Visibility.Collapsed;
        StayButton.Visibility = !home || buttons != FloatingButtons.Window || Topmost
            ? Visibility.Visible : Visibility.Collapsed;
        PinIcon.Kind = Topmost ? "PinOn" : "WindowPin";
    }

    private void SideScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) RevealGroup();
    }

    private void FindGroupClicked(object sender, RoutedEventArgs e) => PickGroup();
    private void CreateGroupClicked(object sender, RoutedEventArgs e) => EditGroup(null, false);
    private void DatabaseClicked(object sender, RoutedEventArgs e) => ShowDatabase(ActiveGroup.Key);
    private void SidebarClicked(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void ModeClicked(object sender, RoutedEventArgs e) => SwitchWindowMode();
    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClicked(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private Desktop.Destination? returnTarget;
    private bool floatingPinned, standalonePinned;

    private void ChangeMode()
    {
        if (standalone) standalonePinned = Topmost;
        else floatingPinned = Topmost;
        standalone = !standalone;
        Topmost = standalone ? standalonePinned : floatingPinned;
    }

    private void SwitchWindowMode()
    {
        if (writing || choosingFile || Page.Content != null) return;
        // Only an uninterrupted round trip from an explicit history
        // shortcut can bring its external destination back into the popup.
        bool returning = standalone;
        var previous = returning ? returnTarget : followTarget ? target : null;
        int start = Search.SelectionStart, length = Search.SelectionLength;
        Open(floating: returning);
        if (returning == standalone) return;
        Search.Select(start, length);
        if (previous?.Available != true) return;
        if (standalone)
        {
            returnTarget = previous;
            UpdateFrame();
        }
        else
        {
            target = previous;
            followTarget = true;
            UpdateStatus();
        }
    }

    private void ToggleSidebar()
    {
        if (!RoomForSidebar)
        {
            Notice(Words.WidenHint);
            return;
        }
        pending?.Cancel();
        CancelSelection();
        RememberLayout(standalone ? layout.With(hideSidebar: !layout.HideSidebar) :
            layout.With(floatingSidebar: !layout.FloatingSidebar));
        UpdateFrame();
        FocusBrowser();
    }

    // Compact and full sidebars use the same focusable buttons. Resizing
    // must not change membership, cancel a drag or rebuild the result set.
    private void FitSidebar(bool compact)
    {
        compactSidebar = compact;
        Sidebar.Width = compact ? 70 : 182;
        Sidebar.Margin = new Thickness(compact ? 12 : 16, 0, 0, 14);
        Sidebar.Padding = new Thickness(compact ? 4 : 7, 6, compact ? 4 : 7, 7);
        SideHeading.Margin = compact ? new Thickness(0, 0, 0, 5) : new Thickness(11, 0, 3, 5);
        SideHeading.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SideHeadingText.Visibility = CreateLabel.Visibility = DatabaseLabel.Visibility =
            compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new[] { SideCreate, SideDatabase })
        {
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            var icon = (Symbol)((StackPanel)button.Content).Children[0];
            icon.Margin = compact ? new Thickness() : new Thickness(5, 0, 10, 0);
        }
        foreach (var tab in SideTabs.Children.OfType<Button>()) FitSideTab(tab);
    }

    private void FitSideTab(Button tab)
    {
        var row = (DockPanel)tab.Content;
        var icon = (Symbol)row.Children[0];
        var count = (TextBlock)row.Children[1];
        var name = (TextBlock)row.Children[2];
        var compact = compactSidebar;
        tab.Height = compact ? 49 : 36;
        tab.Padding = new Thickness(compact ? 1 : 11, 0, compact ? 1 : 11, 0);
        DockPanel.SetDock(icon, compact ? Dock.Top : Dock.Left);
        icon.Margin = compact ? new Thickness(0, 2, 0, 3) : new Thickness(0, 0, 10, 0);
        count.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        name.FontSize = compact ? 11.5 : 13;
        name.TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
    }

    private Button SideTab(ClipGroup group)
    {
        string symbol = group.Key switch
        {
            Filter.All => "Clock", Filter.Pinned => "Pin", "Today" => "Calendar",
            "Text" or "Image" or "Link" or "Files" or "Rich" or "Color" => group.Key,
            _ => group.Smart ? "Smart" : "Files"
        };
        var icon = new Symbol { Kind = symbol, Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0) };
        var count = sideCounts[group.Key] = new TextBlock
        {
            FontSize = 12, Opacity = .8, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(count, Dock.Right);
        var content = new DockPanel();
        content.Children.Add(icon);
        content.Children.Add(count);
        content.Children.Add(new TextBlock { Text = group.Label, TextTrimming = TextTrimming.CharacterEllipsis });
        var tab = new Button
        {
            Style = (Style)FindResource("Flat"), Margin = new Thickness(0, 1, 0, 1), Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        FitSideTab(tab);
        return tab;
    }

    // Counts reflect the entire group, independent of the search box. Keep
    // potentially expensive smart rules off both the UI and clipboard queues.
    private async void CountSidebar()
    {
        if (!Sidebar.IsVisible || HistorySuspended || exiting) return;
        var now = localNow();
        if (countedItems == items && countedDate == now.Date) return;
        var snapshot = countedItems = items;
        var plan = visibleGroups;
        countedDate = now.Date;
        countWork?.Cancel();
        using var source = countWork = new CancellationTokenSource();
        var token = source.Token;
        try
        {
            var values = await Task.Run(() =>
            {
                var counts = new int[plan.Length];
                for (int i = 0; i < plan.Length; ++i)
                {
                    var group = plan[i];
                    foreach (var clip in snapshot)
                    {
                        token.ThrowIfCancellationRequested();
                        if (group.Key == Filter.All ? !clip.Hidden : group.Matches(clip, now)) counts[i]++;
                    }
                }
                return counts;
            }, token);
            if (exiting || plan != visibleGroups || source != countWork || token.IsCancellationRequested) return;
            for (int i = 0; i < plan.Length; ++i)
            {
                var count = sideCounts[plan[i].Key].Text = values[i].ToString("N0");
                if (SideTabs.Children[i] is Button tab)
                {
                    string description = Words.CountClips(values[i]);
                    tab.ToolTip = TabHint(plan[i]) + "  ·  " + description;
                    System.Windows.Automation.AutomationProperties.SetItemStatus(tab, description);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowFailure(error); }
        finally
        {
            if (source == countWork)
            {
                if (source.IsCancellationRequested) countedItems = null;
                countWork = null;
            }
        }
    }
}
