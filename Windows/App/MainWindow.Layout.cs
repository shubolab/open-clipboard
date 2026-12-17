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
    private static readonly string[] ViewTitles = [Words.RichList, Words.CompactList, Words.GridView];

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
        LayoutButton.ToolTip = Words.SwitchLayoutPrefix + ViewTitles[(int)view];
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
                AutomationProperties.SetItemStatus(choice, Words.CurrentLayout);
                header.Children.Add(new Symbol { Kind = "Check", Width = 15, Height = 15, Margin = new Thickness(9, 0, 0, 0) });
                header.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
            choice.Click += (_, _) => SwitchView(view);
            menu.Items.Add(choice);
        }
        menu.Items.Add(new Separator());
        if (RoomForSidebar) Command(menu, ShowSidebar ? Words.HideSidebar : Words.ShowSidebar, ToggleSidebar, "Ctrl+B");
        Command(menu, preferences.HideFooter ? Words.ShowFooter : Words.HideFooter, ToggleFooter, Platform.KeyboardLayout.Display("Ctrl+/"));
        if (more)
        {
            ExtraGroupsOption(menu);
            Command(menu, Words.FindGroupMenu, () => PickGroup(), GroupShortcut);
            menu.Items.Add(new Separator());
            Command(menu, standalone ? Words.Float : Words.Standalone, SwitchWindowMode, "Ctrl+Shift+Space");
            Command(menu, (string)StayButton.ToolTip, TogglePin);
            Command(menu, preferences.Paused ? Words.ResumeClipboard : Words.PauseClipboard, TogglePause, ActiveBinding(GlobalAction.Pause));
            Command(menu, Words.SaveClipboardNow, SaveCurrent);
            Command(menu, Words.ClearCurrentMenu, () => ConfirmClear(true), ActiveBinding(GlobalAction.ClearClipboard));
            menu.Items.Add(new Separator());
            Command(menu, Words.Settings, Settings, Platform.KeyboardLayout.Display("Ctrl+,"));
            Command(menu, Words.CommonActions, () => Guide(GuideSection.Keys), "F1");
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
        if (await SavePreferences(next) && next.HideFooter)
            Notice(Words.RestoreFooter.Replace("Ctrl + /", Platform.KeyboardLayout.Display("Ctrl + /")));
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
        bool locating = OutsideCount > 0;
        var narrow = ResultsSurface.ActualWidth < (locating ? 560 : 410);
        ChooseHint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        bool tight = ResultsSurface.ActualWidth < 345;
        bool dotOnly = tight || locating && ResultsSurface.ActualWidth < (Words.IsChinese ? 410 : 460);
        RecordStatus.Visibility = dotOnly ? Visibility.Collapsed : Visibility.Visible;
        RecordDot.Margin = dotOnly ? new Thickness(1, 0, 1, 0) : new Thickness(1, 0, 7, 0);
        if (tight != List.Narrow)
        {
            List.Narrow = tight;
            PicturesVerb.MaxWidth = tight ? 88 : 118;
            ConfirmVerb.MaxWidth = tight ? 92 : 110;
            SearchHint.Visibility = !tight && Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Activity.MaxWidth = tight ? 92 : double.PositiveInfinity;
            SearchFrame.Margin = tight ? new Thickness(10, 0, 12, 0) : new Thickness(16, 0, 16, 0);
        }
        MixedTools.Content = tight || locating && ResultsSurface.ActualWidth < 460 ? Words.ChooseGroups : Words.OrganizeTip;
        if (ImageTools.Visibility != Visibility.Visible) return;
        bool images = selectedImages == List.SelectedItems.Count;
        bool series = images && CanPastePictures;
        bool word = !images && WordTarget;
        ChooseImage.Visibility = images && ResultsSurface.ActualWidth >= (locating ? 710 : 586) ? Visibility.Visible : Visibility.Collapsed;
        SavePictures.Visibility = images && ResultsSurface.ActualWidth >= (locating ? 610 : 500) ? Visibility.Visible : Visibility.Collapsed;
        string label = word ? Words.WordSeries : CanPasteDocument ? (series ? Words.PasteSequenceTo : images ? Words.PasteToPrefix : Words.PasteMixedPrefix) + TargetName :
            images ? Words.CopyImages : Words.CopyMixed;
        PicturesVerb.Text = Words.IsChinese ? label :
            CanPasteDocument ? Words.PasteToPrefix + TargetName : Words.CopyTogether;
        PastePictures.ToolTip = label + "  Enter\n" + (series ?
            Words.SequenceHelp :
            word ? Words.WordSequenceHelp : Words.PasteDocumentHelp);
        System.Windows.Automation.AutomationProperties.SetName(PastePictures, label);
    }
}
