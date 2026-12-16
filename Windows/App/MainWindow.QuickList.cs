using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private const int MinCandidates = 284, MinReader = 376;
    private bool syncingQuickList;
    private int quickIndex = -1;
    private PanelPlacement.ReaderAnchor? readerAnchor;
    private bool CanWidenReader => transient && !standalone && IsVisible && handle != IntPtr.Zero &&
        WindowState == WindowState.Normal && ActualWidth < PanelPlacement.MinPreviewWidth;

    private bool WidenReader()
    {
        if (!CanWidenReader || readerAnchor != null) return false;
        readerAnchor = PanelPlacement.WidenReader(handle);
        return readerAnchor != null;
    }

    private void RestoreReaderFrame()
    {
        if (readerAnchor is not { } anchor) return;
        readerAnchor = null;
        if (IsVisible && WindowState == WindowState.Normal) PanelPlacement.FoldReader(handle, anchor);
    }

    // The candidates are a second, virtualized view over the exact same rows.
    // Keep the browser's search, selection, grouping and scroll state intact.
    private void FitQuickList()
    {
        bool reading = !exiting && !HistorySuspended && IsVisible &&
            Page.Content is DetailPage { Editing: false } && quickIndex >= 0;
        bool canSplit = ActualWidth >= PanelPlacement.MinPreviewWidth;
        bool show = reading && canSplit && !layout.HideQuickList;
        QuickListButton.Visibility = reading && (canSplit || CanWidenReader) ? Visibility.Visible : Visibility.Collapsed;
        string title = show ? Words.HideQuickList : Words.ShowQuickList;
        QuickListButton.ToolTip = title + "  Ctrl+B";
        AutomationProperties.SetName(QuickListButton, title);
        bool changed = show != (QuickPane.Visibility == Visibility.Visible);
        if (show && !QuickDivider.IsDragging)
        {
            double desired = layout.QuickListWidth > 0 ? layout.QuickListWidth : Math.Min(416, Math.Round(ActualWidth * .40));
            QuickListColumn.MinWidth = MinCandidates;
            ReaderColumn.MinWidth = MinReader;
            double width = Math.Min(ActualWidth - MinReader - QuickDivider.Width, desired);
            QuickListColumn.Width = new GridLength(width);
            QuickList.Narrow = width < 372;
        }
        if (!changed) return;
        QuickPane.Visibility = QuickDivider.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            QuickListColumn.MinWidth = ReaderColumn.MinWidth = 0;
            QuickListColumn.Width = new GridLength(0);
        }
        SyncQuickList();
    }

    private void SyncQuickList()
    {
        bool visible = QuickPane.Visibility == Visibility.Visible;
        syncingQuickList = true;
        try
        {
            if (!visible)
            {
                QuickList.ItemsSource = null;
                QuickScope.Text = QuickPosition.Text = "";
                QuickScope.ToolTip = null;
                return;
            }
            QuickScope.Text = Search.Text.Trim() is { Length: > 0 } term ? $"{ActiveGroup.Label} · {term}" : ActiveGroup.Label;
            QuickScope.ToolTip = QuickScope.Text;
            QuickPosition.Text = $"{quickIndex + 1:N0} / {List.Items.Count:N0}";
            QuickList.IsEnabled = !Busy;
            if (QuickList.ItemsSource != List.ItemsSource) QuickList.ItemsSource = List.ItemsSource;
            if (QuickList.SelectedIndex == quickIndex) return;
            QuickList.SelectedIndex = quickIndex;
            QuickList.Reveal(quickIndex);
        }
        finally { syncingQuickList = false; }
    }

    private void QuickListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingQuickList || QuickList.SelectedIndex == quickIndex || QuickList.SelectedItem == null) return;
        if (QuickList.ItemsSource != List.ItemsSource || !PreviewAt(QuickList.SelectedIndex)) SyncQuickList();
        else QuickList.Reveal(quickIndex);
    }

    private void QuickListConfirmed(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Busy || writing || choosingFile ||
            Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is not Row row) return;
        e.Handled = true;
        if (Page.Content is DetailPage { Editing: false } detail && row.Clip.Id == detail.ItemId &&
            row.Clip.Digest == detail.Digest && row == QuickList.SelectedItem && row.Clip.Id == mouseDownId)
            Confirm(row, asText: PasteKeys.ForPointer(Keyboard.Modifiers));
    }

    private void QuickListClicked(object sender, RoutedEventArgs e) => ToggleQuickList();

    private void ToggleQuickList()
    {
        if (!QuickListButton.IsVisible) return;
        bool hide = QuickPane.Visibility == Visibility.Visible;
        if (!hide && CanWidenReader && !WidenReader())
        {
            Notice(Words.SinglePane);
            return;
        }
        RememberLayout(layout.WithQuickList(hide, layout.QuickListWidth));
        if (hide) RestoreReaderFrame();
        FitQuickList();
    }

    private void QuickDividerMoved(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled || QuickPane.Visibility != Visibility.Visible) return;
        SaveQuickWidth();
    }

    private void QuickDividerKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) SaveQuickWidth();
        else if (e.Key == Key.Home) ResetQuickWidth();
    }

    private void SaveQuickWidth()
    {
        if (QuickListColumn.Width.IsAbsolute && QuickListColumn.Width.Value >= MinCandidates)
            RememberLayout(layout.WithQuickList(false, QuickListColumn.Width.Value));
        FitQuickList();
    }

    private void QuickDividerReset(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        ResetQuickWidth();
    }

    private void ResetQuickWidth()
    {
        RememberLayout(layout.WithQuickList(false, 0));
        FitQuickList();
    }
}
