using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private ModifierKeys LayoutModifier => preferences.Numbers == NumberModifier.Control ? ModifierKeys.Alt : ModifierKeys.Control;
    private ViewMode? appliedView;
    private string ViewKey => filter;
    internal ViewMode CurrentView => preferences.ViewFor(ViewKey);
    private int GridColumns => TilePanel.ColumnsFor(Math.Max(0, List.ActualWidth - 32));
    private static readonly string[] ViewTitles = ["丰富列表", "简洁列表", "网格视图"];

    internal void ApplyLayout()
    {
        var view = CurrentView;
        if (appliedView == view) return;
        appliedView = view;
        List.ItemContainerStyle = (Style)FindResource(view switch
        {
            ViewMode.Compact => "CompactItem",
            ViewMode.Grid => "GridItem",
            _ => "HistoryItem"
        });
        List.ItemsPanel = (ItemsPanelTemplate)FindResource(view == ViewMode.Grid ? "Tiles" : "Rows");
        LayoutIcon.Kind = view.ToString();
        LayoutButton.ToolTip = "切换布局  ·  " + ViewTitles[(int)view];
    }

    internal async void SwitchView(ViewMode view)
    {
        if (applyingPortableRules) return;
        CancelSelection();
        pending?.Cancel();
        if (CurrentView == view) return;
        var next = preferences.Clone();
        next.Views ??= new();
        next.Views[ViewKey] = view;
        var previous = preferences;
        preferences = next;
        Refresh();
        if (!exiting) FocusBrowser();
        try { await worker.Run(() => { history.Save(next); return true; }); }
        catch (Exception error)
        {
            if (!exiting && preferences == next)
            {
                preferences = previous;
                Refresh();
            }
            ShowFailure(error);
        }
    }

    private void LayoutClicked(object sender, RoutedEventArgs e) => OpenPopup(LayoutMenu(false));

    private void SettingsMenuClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenPopup(LayoutMenu(true));
    }

    // Right-edge toolbar menus should open inward, even on a narrow
    // floating panel. WPF selects the alternative above at the work-area edge.
    private static ContextMenu HeaderMenu(FrameworkElement target) => new()
    {
        PlacementTarget = target,
        Placement = PlacementMode.Custom,
        CustomPopupPlacementCallback = (menu, button, _) =>
        [
            new(new Point(button.Width - menu.Width, button.Height), PopupPrimaryAxis.Horizontal),
            new(new Point(button.Width - menu.Width, -menu.Height), PopupPrimaryAxis.Horizontal)
        ]
    };

    internal ContextMenu LayoutMenu(bool more)
    {
        var menu = more ? HeaderMenu(SettingsButton) :
            new ContextMenu { PlacementTarget = LayoutButton, Placement = PlacementMode.Top };
        for (int i = 0; i < ViewTitles.Length; i++)
        {
            var view = (ViewMode)i;
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = new Symbol { Kind = view.ToString(), Width = 17, Height = 17, Margin = new Thickness(0, 0, 9, 0) };
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = ViewTitles[i] });
            var choice = new MenuItem { Header = header, InputGestureText = $"{HotKeys.ModifierName(LayoutModifier)}+{i + 1}" };
            AutomationProperties.SetName(choice, ViewTitles[i]);
            if (view == CurrentView)
            {
                AutomationProperties.SetItemStatus(choice, "当前布局");
                header.Children.Add(new Symbol { Kind = "Check", Width = 15, Height = 15, Margin = new Thickness(9, 0, 0, 0) });
                header.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
            choice.Click += (_, _) => SwitchView(view);
            menu.Items.Add(choice);
        }
        menu.Items.Add(new Separator());
        if (RoomForSidebar) Command(menu, ShowSidebar ? "隐藏分组侧栏" : "显示分组侧栏", ToggleSidebar, "Ctrl+B");
        Command(menu, preferences.HideFooter ? "显示底部状态栏" : "隐藏底部状态栏", ToggleFooter, "Ctrl+/");
        if (more)
        {
            ExtraGroupsOption(menu);
            Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
            menu.Items.Add(new Separator());
            Command(menu, standalone ? "切换到浮窗" : "打开独立窗口", SwitchWindowMode, "Ctrl+Shift+Space");
            Command(menu, (string)StayButton.ToolTip, TogglePin);
            Command(menu, preferences.Paused ? "继续记录剪贴板" : "暂停记录剪贴板", TogglePause, ActiveBinding(GlobalAction.Pause));
            menu.Items.Add(new Separator());
            Command(menu, "设置", Settings, "Ctrl+,");
            Command(menu, "常用操作", () => Guide(GuideSection.Keys), "F1");
        }
        return menu;
    }

    private void OpenPopup(ContextMenu menu)
    {
        pending?.Cancel();
        CancelSelection();
        menuOpen = true;
        menu.Closed += (_, _) => menuOpen = false;
        menu.IsOpen = true;
    }

    private void ResetView(string? start = null)
    {
        CancelSelection();
        pending?.Cancel();
        filter = start ?? visibleGroups[0].Key;
        if (Search.Text.Length > 0) Search.Clear();
        else Refresh();
        FocusBrowser();
    }

    private void FocusBrowser(bool selectSearch = false)
    {
        if (preferences.Vim && Search.Text.Length == 0) { List.Focus(); return; }
        Search.Focus();
        if (selectSearch) Search.SelectAll();
    }

    private async void ToggleFooter()
    {
        var next = preferences.Clone();
        next.HideFooter = !next.HideFooter;
        if (await SavePreferences(next) && next.HideFooter) Notice("右键齿轮或按 Ctrl + / 恢复状态栏");
    }

    private void BrowsePage(Key key)
    {
        if (Scroller == null || Busy) return;
        pending?.Cancel();
        CancelSelection();
        switch (key)
        {
            case Key.PageDown: Scroller.PageDown(); break;
            case Key.PageUp: Scroller.PageUp(); break;
            case Key.Up: case Key.Home: Scroller.ScrollToTop(); break;
            case Key.Down: case Key.End: Scroller.ScrollToBottom(); break;
        }
    }

    private void NavigateKey(Key key, bool shift)
    {
        int step = key is Key.Up or Key.Left ? -1 : 1;
        if (CurrentView == ViewMode.Grid && key is Key.Up or Key.Down &&
            (!Search.IsKeyboardFocused || Navigating)) step *= GridColumns;
        MoveOrDefer(step, shift);
    }

    private void FitFooter()
    {
        var narrow = ResultsSurface.ActualWidth < 410;
        ChooseHint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        bool tight = ResultsSurface.ActualWidth < 345;
        if (tight != List.Narrow)
        {
            List.Narrow = tight;
            RecordStatus.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
            RecordDot.Margin = tight ? new Thickness(1, 0, 1, 0) : new Thickness(1, 0, 7, 0);
            PicturesVerb.MaxWidth = tight ? 88 : 118;
            ConfirmVerb.MaxWidth = tight ? 92 : 110;
            SearchHint.Visibility = !tight && Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Activity.MaxWidth = tight ? 92 : double.PositiveInfinity;
            SearchFrame.Margin = tight ? new Thickness(10, 0, 12, 0) : new Thickness(16, 0, 16, 0);
        }
        if (ImageTools.Visibility != Visibility.Visible) return;
        bool images = selectedImages == List.SelectedItems.Count;
        bool series = images && CanPastePictures;
        ChooseImage.Visibility = images && ResultsSurface.ActualWidth >= 586 ? Visibility.Visible : Visibility.Collapsed;
        SavePictures.Visibility = images && ResultsSurface.ActualWidth >= 500 ? Visibility.Visible : Visibility.Collapsed;
        string label = CanPastePictures ? (series ? "逐张粘贴至 " : "图文粘贴至 ") + TargetName :
            images ? "合并复制图片" : "合并复制图文";
        PicturesVerb.Text = label;
        PastePictures.ToolTip = label + "  Enter\n" + (series ?
            "每张间隔约一秒。重新呼出历史、复制或操作鼠标键盘会停止。\nCtrl+C 合并复制图片。" :
            "按显示顺序合成一份文档。纯文本应用将显示图片尺寸标记。");
        System.Windows.Automation.AutomationProperties.SetName(PastePictures, label);
    }
}
