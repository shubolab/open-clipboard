using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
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
        CancelSelection();
        pending?.Cancel();
        if (CurrentView == view) return;
        var next = preferences.Clone();
        next.Views ??= new();
        next.Views[ViewKey] = view;
        var previous = preferences;
        preferences = next;
        Refresh();
        if (!exiting) Search.Focus();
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

    private void LayoutClicked(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LayoutButton, Placement = PlacementMode.Top };
        for (int i = 0; i < ViewTitles.Length; i++)
        {
            var view = (ViewMode)i;
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = new Symbol { Kind = view.ToString(), Width = 17, Height = 17, Margin = new Thickness(0, 0, 9, 0) };
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = ViewTitles[i] });
            var choice = new MenuItem { Header = header, InputGestureText = $"Ctrl+{i + 1}" };
            if (view == CurrentView)
            {
                header.Children.Add(new Symbol { Kind = "Check", Width = 15, Height = 15, Margin = new Thickness(9, 0, 0, 0) });
                header.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
            choice.Click += (_, _) => SwitchView(view);
            menu.Items.Add(choice);
        }
        OpenPopup(menu);
    }

    private void OpenPopup(ContextMenu menu)
    {
        pending?.Cancel();
        CancelSelection();
        menuOpen = true;
        menu.Closed += (_, _) => menuOpen = false;
        menu.IsOpen = true;
    }

    private void ResetView()
    {
        CancelSelection();
        pending?.Cancel();
        filter = groups[0].Key;
        if (Search.Text.Length > 0) Search.Clear();
        else Refresh();
        Search.Focus();
    }

    private void NavigateKey(Key key, bool shift)
    {
        int step = key is Key.Up or Key.Left ? -1 : 1;
        if (CurrentView == ViewMode.Grid && key is Key.Up or Key.Down &&
            (!Search.IsKeyboardFocused || deferredMoves.Count > 0)) step *= GridColumns;
        MoveOrDefer(step, shift);
    }

    private void FitFooter()
    {
        var narrow = ActualWidth < 410;
        ChooseHint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }
}
