using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Only the isolated Win32 clipboard suite calls this method.
    private static void CheckQuickReaderClipboard(SerialWorker io)
    {
        using var store = History.Demo([Text("春日"), Text("夏至"), Text("秋分")]);
        var panel = new MainWindow(store, io);
        panel.AttachClipboard(false);
        panel.Open();
        panel.Width = 820;
        WaitFor(() => panel.List.Items.Count == 3, "preview clipboard fixture");
        panel.Detail((Row)panel.List.Items[0], false);
        Pump();
        var closed = (DetailPage)panel.Page.Content;
        panel.QuickList.SelectedIndex = 1;
        var current = (DetailPage)panel.Page.Content;
        var selected = (Row)panel.QuickList.SelectedItem;
        Check(closed != current && current.ItemId == selected.Clip.Id, "move before delayed confirm");
        Clipboard.SetText("保留刚复制的内容");
        var sequence = SystemClipboard.Sequence;
        closed.Take(false, copy: true);
        io.Run(() => true).Wait();
        Pump();
        Check(sequence == SystemClipboard.Sequence && store.Usage.Copies == 0, "discard delayed confirm from previous card");

        // Model a write committed by another editor before the UI has had
        // a chance to apply its callback. Never take an unseen revision.
        io.Run(() => store.Edit(selected.Clip.Id, "还没看到的改动")).Wait();
        current.Take(false, copy: true);
        io.Run(() => true).Wait();
        Pump();
        Check(sequence == SystemClipboard.Sequence && store.Usage.Copies == 0 && panel.ToastText.Text.Contains("变化"),
            "an edited version cannot be sent by the old preview");
        panel.QuickList.SelectedIndex = 2;
        var final = (Row)panel.QuickList.SelectedItem;
        ((DetailPage)panel.Page.Content).Take(false, copy: true);
        WaitFor(() => store.Usage.Copies == 1 && Clipboard.GetText() == final.Clip.Text, "take exactly the card the reader shows");
        Pump();
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckQuickList(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21800, Top = -21700,
            ShowActivated = false, ShowInTaskbar = false, Width = 806, Height = 653
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 8, "demo results");
        Pump();
        Row At(int index) => (Row)panel.List.Items[index];
        bool Reads(int index) => panel.Page.Content is DetailPage reader &&
            reader.ItemId == At(index).Clip.Id && panel.QuickList.SelectedIndex == index &&
            panel.QuickList.SelectedItem == At(index) && panel.List.SelectedIndex == index;
        void Toggle() => panel.QuickListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        panel.Detail(At(0), false);
        Pump();
        Check(panel.QuickPane.IsVisible && panel.QuickListButton.IsVisible && Reads(0) &&
            panel.QuickList.ItemsSource == panel.List.ItemsSource && panel.QuickPosition.Text == "1 / 8" &&
            panel.QuickList.IsEnabled && !panel.PreviousRecord.IsEnabled,
            "wide preview shares rows and selects current only");
        KeyDown(panel, Key.Down);
        Check(Reads(1), "arrows synchronize both lists");
        panel.QuickList.SelectedIndex = 2;
        WaitFor(() => Reads(2) && panel.Page.Content is DetailPage { Picture.Source: not null }, "read selected image");
        RenderExample(panel, "quick-list", screenshots);
        panel.QuickList.SelectedIndex = 1;
        panel.QuickList.SelectedIndex = 2;
        panel.QuickList.SelectedIndex = 7;
        WaitFor(() => Reads(7) && panel.Page.Content is DetailPage { RichBody.IsVisible: true },
            "a late image must not override the final rich text selection");
        Check(!panel.NextRecord.IsEnabled && panel.QuickPosition.Text == "8 / 8", "last candidate");
        Theme.Apply("Dark");
        RenderExample(panel, "quick-list-dark", screenshots);
        var selected = (ListBoxItem)panel.QuickList.ItemContainerGenerator.ContainerFromIndex(7);
        Check(selected.TranslatePoint(new Point(0, selected.ActualHeight), panel.QuickList).Y <= panel.QuickList.ActualHeight + 1,
            "show the entire selected row after rapid moves");
        Theme.Apply("Light");
        var page = panel.Page.Content;
        panel.QuickListColumn.Width = new GridLength(396);
        panel.QuickDivider.RaiseEvent(new DragCompletedEventArgs(74, 0, false)
            { RoutedEvent = Thumb.DragCompletedEvent });
        Pump();
        Toggle();
        Pump();
        Check(!panel.QuickPane.IsVisible && panel.QuickList.ItemsSource == null && panel.QuickListButton.IsVisible &&
            panel.QuickListColumn.ActualWidth == 0 && panel.Page.Content == page, "fold candidates without reloading the reader");
        Toggle();
        Pump();
        Check(Reads(7) && panel.Page.Content == page && Math.Abs(panel.QuickListColumn.ActualWidth - 396) <= 1,
            "restore candidate width and current item");
        panel.Width = 720;
        Pump();
        Check(panel.QuickListColumn.ActualWidth >= 284 && panel.Page.ActualWidth >= 375, "protect both minimum widths");
        RenderExample(panel, "quick-list-min", screenshots);
        panel.Width = 436;
        Pump();
        Check(!panel.QuickPane.IsVisible && !panel.QuickListButton.IsVisible && panel.QuickList.ItemsSource == null &&
            panel.Page.Content == page && panel.Page.ActualWidth >= 425, "narrow preview uses the full width");
        KeyDown(panel, Key.Up);
        panel.Width = 806;
        Pump();
        Check(Reads(6) && Math.Abs(panel.QuickListColumn.ActualWidth - 396) <= 1, "reveal current after narrow navigation");
        KeyDown(panel, Key.Space);
        Pump();
        Check(panel.Page.Content == null && panel.QuickList.ItemsSource == null && panel.List.SelectedIndex == 6,
            "close preview on the same item and release secondary view");
        panel.Detail(null, true);
        Pump();
        Check(!panel.QuickPane.IsVisible && !panel.QuickListButton.IsVisible && panel.Page.IsVisible, "no candidates when editing");
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();

        using var many = History.Demo(Enumerable.Range(0, 232).Select(i => Text("夏日随笔 · " + i)));
        panel = new MainWindow(many, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21800, Top = -21700,
            ShowActivated = false, ShowInTaskbar = false, Width = 860, Height = 516
        };
        panel.Show();
        panel.Search.Text = "夏日";
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 232, "async results");
        panel.MoveSelection(201, false);
        Pump();
        panel.Detail(At(201), false);
        WaitFor(() => panel.QuickList.ItemContainerGenerator.ContainerFromIndex(201) != null,
            "scroll to offscreen candidate on entry");
        Check(Reads(201) && panel.QuickScope.Text.EndsWith("夏日") &&
            panel.QuickList.ItemContainerGenerator.ContainerFromIndex(0) == null, "filtered and virtualized");
        panel.QuickList.SelectedIndex = 20;
        KeyDown(panel, Key.Up);
        Pump();
        Check(Reads(19) && panel.QuickList.ItemContainerGenerator.ContainerFromIndex(19) != null, "reveal on keyboard change");
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.List.ItemContainerGenerator.ContainerFromIndex(19) != null, "reveal current on return");
        Check(panel.List.SelectedIndex == 19 && panel.Search.Text == "夏日", "keep query and selection on Escape");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
