using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        CheckPopupReader(worker, screenshots);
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
        WaitFor(() => Reads(2) && panel.Page.Content is DetailPage
            { Picture.Source: System.Windows.Media.Imaging.BitmapSource { PixelWidth: 1280 } }, "read selected image");
        RenderExample(panel, "quick-list", screenshots);
        using (var gate = new ManualResetEventSlim())
        {
            var blocked = worker.Run(() => gate.Wait(6000));
            Task[] reads = new Task[12];
            try
            {
                for (int i = 0; i < reads.Length; ++i)
                {
                    var current = (DetailPage)panel.Page.Content;
                    reads[i] = current.ReadPicture(panel, At(2).Clip);
                    panel.QuickList.SelectedIndex = 3;
                    panel.QuickList.SelectedIndex = 2;
                }
                Check(!blocked.IsCompleted && reads.All(r => !r.IsCompleted), "change readers without waiting for pending I/O");
            }
            finally { gate.Set(); }
            WaitFor(() => reads.All(r => r.IsCanceled) && Reads(2) && panel.Page.Content is DetailPage
                { Picture.Source: System.Windows.Media.Imaging.BitmapSource { PixelWidth: 1280 } },
                "invalidate pending picture reads and decode only the final selection");
        }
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
        CheckDraggedReader(panel, At(0));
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

    private static void CheckDraggedReader(MainWindow panel, Row row)
    {
        var previous = SystemClipboard.Sequence;
        var before = Application.Current.Windows.OfType<PinnedPreview>().Count();
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        var grip = detail.DetachHandle;
        Check(grip.IsVisible && grip.ActualWidth > 80 && grip.ActualHeight > 12, "header has a visible drag target");
        void Begin(double x)
        {
            grip.RaiseEvent(new DragStartedEventArgs(5, 5) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(x, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        }
        void Drop(double x, bool canceled = false)
        {
            grip.RaiseEvent(new DragCompletedEventArgs(x, 0, canceled) { RoutedEvent = Thumb.DragCompletedEvent });
            Pump();
        }
        Begin(2);
        Drop(2);
        Begin(60);
        Drop(60, true);
        Begin(-120);
        KeyDown(panel, Key.Escape);
        Drop(-120);
        Check(panel.Page.Content == detail && Application.Current.Windows.OfType<PinnedPreview>().Count() == before,
            "tiny movements, capture loss and Escape never detach a reader");
        Begin(88);
        panel.QuickList.SelectedIndex = 1;
        Drop(88);
        Check(panel.Page.Content != detail && Application.Current.Windows.OfType<PinnedPreview>().Count() == before,
            "a delayed drop cannot detach a different record");
        panel.QuickList.SelectedIndex = 0;
        Pump();
        grip = ((DetailPage)panel.Page.Content!).DetachHandle;
        Begin(98);
        Drop(98);
        var view = panel.GetPreview(row);
        Check(panel.Page.Content == null && view.IsVisible && view.Topmost && view.Detail.ItemId == row.Clip.Id &&
            !view.Detail.DetachHandle.IsVisible && panel.Browser.IsVisible, "drop opens the chosen record and restores history");
        panel.Detail(row, false);
        Pump();
        grip = ((DetailPage)panel.Page.Content!).DetachHandle;
        Begin(90);
        Drop(90);
        Check(panel.GetPreview(row) == view && Application.Current.Windows.OfType<PinnedPreview>().Count() == before + 1 &&
            previous == SystemClipboard.Sequence, "reuse one preview without writing clipboard data");
        view.Close();
        Pump();
    }

    private static void CheckPopupReader(SerialWorker worker, bool screenshots)
    {
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var panel = new MainWindow(store, worker);
        panel.AttachClipboard(false);
        panel.Open(fromTray: true);
        WaitFor(() => panel.List.Items.Count == 8, "compact tray fixture");
        Pump();
        double width = panel.ActualWidth, height = panel.ActualHeight, left = panel.Left, top = panel.Top;
        bool Original() => Math.Abs(panel.ActualWidth - width) < 1 && Math.Abs(panel.ActualHeight - height) < 1 &&
            Math.Abs(panel.Left - left) < 1 && Math.Abs(panel.Top - top) < 1;
        void Toggle()
        {
            panel.QuickListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        Check(width < PanelPlacement.MinPreviewWidth && panel.Browser.IsVisible, "start with a compact history");
        panel.Detail((Row)panel.List.Items[0], false);
        Pump();
        if (SystemParameters.WorkArea.Width >= 760)
        {
            Check(panel.QuickPane.IsVisible && panel.ActualWidth >= PanelPlacement.MinPreviewWidth &&
                Math.Abs(panel.ActualHeight - height) < 1, "borrow width while previewing in a popup");
            var opened = panel.ActualWidth;
            KeyDown(panel, Key.Down);
            Pump();
            Check(panel.QuickList.SelectedIndex == 1 && panel.ActualWidth == opened, "stable while switching preview");
            var page = panel.Page.Content;
            Toggle();
            Check(Original() && panel.QuickListButton.IsVisible && !panel.QuickPane.IsVisible &&
                panel.Page.Content == page, "fold compact reader in place");
            KeyDown(panel, Key.Escape);
            Pump();
            panel.Detail((Row)panel.List.Items[1], false);
            Pump();
            Check(Original() && !panel.QuickPane.IsVisible, "honor explicitly collapsed compact reader");
            Toggle();
            Check(panel.QuickPane.IsVisible && panel.QuickList.SelectedIndex == 1, "expand again without losing the item");
            KeyDown(panel, Key.Down);
            WaitFor(() => panel.Page.Content is DetailPage { Picture.Source: System.Windows.Media.Imaging.BitmapSource { PixelWidth: 1280 } },
                "full image after expanding");
            RenderExample(panel, "popup-reader", screenshots);
        }
        KeyDown(panel, Key.Escape);
        Pump();
        Check(Original() && panel.Browser.IsVisible && !panel.QuickPane.IsVisible, "return to exact history frame");
        panel.Detail((Row)panel.List.SelectedItem, false);
        Pump();
        panel.Close();
        panel.Open(fromTray: true);
        Pump();
        Check(Original() && panel.Page.Content == null, "reopening never inherits temporary preview size");
        panel.Search.Text = "湖畔";
        WaitFor(() => panel.List.Items.Count == 1, "filtered popup");
        panel.List.Focus();
        KeyDown(panel, Key.Space);
        Pump();
        var title = ((DetailPage)panel.Page.Content!).ItemId;
        KeyDown(panel, Key.Escape);
        Pump();
        Check(panel.List.IsKeyboardFocusWithin && panel.Search.Text == "湖畔" && panel.Page.Content == null,
            "Escape returns keyboard control to the filtered results");
        KeyDown(panel, Key.Space);
        Pump();
        Check(panel.Page.Content is DetailPage reopened && reopened.ItemId == title && panel.Search.Text == "湖畔",
            "Space immediately reopens the same card instead of editing the query");
        KeyDown(panel, Key.Space);
        Pump();
        Check(panel.List.IsKeyboardFocusWithin, "closing with Space has the same focus behavior");
        panel.Disconnect();
        panel.Close();
    }
}
