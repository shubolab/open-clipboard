using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (string Label, WeakReference Weak)[] OpenForSuspension(MainWindow panel, int mode)
    {
        var picture = panel.List.Items.Cast<Row>().Single(r => r.Clip.Kind == Kind.Image);
        panel.List.Reveal(panel.List.Items.IndexOf(picture));
        WaitFor(() => picture.HasCardThumbnail, "exercise a realized thumbnail, not a fallback decode");
        var poster = picture.CardImage!.ImageSource;
        var styled = panel.List.Items.Cast<Row>().Single(r => r.Clip.HasFormatting);
        var styles = panel.ReadStyles(styled.Clip);
        var row = mode == 2 ? styled : picture;
        panel.List.SelectedItem = row;
        panel.Detail(row, false);
        WaitFor(() => styles.IsCompleted && panel.Page.Content is DetailPage page && (mode == 2 ? page.RichBody.IsVisible :
            page.Picture.Source is BitmapSource { PixelWidth: 1280 }), "ready decoded previews for lifetime check");
        var reader = (DetailPage)panel.Page.Content;
        // Simulate a screen reader enumerating the visual before minimize.
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(reader)?.GetChildren();
        if (mode == 1) reader.Commit.Focus();
        if (mode == 2) reader.RichBody.Focus();
        var values = new (string Label, WeakReference Weak)[]
        {
            ("row", new(row)), ("thumbnail", new(poster)), ("styles", new(styles)),
            ("list", new(panel.List.ItemsSource)),
            ("content", new(mode == 2 ? ((Paragraph)reader.RichBody.Document.Blocks.FirstBlock).Inlines.FirstInline : reader.Picture.Source))
        };
        if (mode == 0) return [.. values, ("page", new(reader))];
        return values;
    }

    private static void CheckSuspendedHistory(SerialWorker io)
    {
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var prefs = store.Settings.Clone();
        prefs.Resume = ResumeMode.Reset;
        prefs.QuickFromView = true;
        store.Save(prefs);
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22500, Top = -22000,
            Width = 815, Height = 572, ShowActivated = false, ShowInTaskbar = false
        };
        Check(panel.List.ItemsSource == null && panel.List.Items.Count == 0,
            "a tray-only launch does not materialize history");
        var background = panel.SavePreferences(prefs.Clone());
        WaitFor(() => background.IsCompleted && background.Result, "update background preferences");
        Check(panel.List.ItemsSource == null, "saving preferences while hidden never starts a query");
        panel.Open();
        void Minimize()
        {
            panel.WindowState = WindowState.Minimized;
            Pump();
            Check(panel.HistorySuspended && panel.WindowState == WindowState.Minimized &&
                panel.List.ItemsSource == null && panel.List.Items.Count == 0 && !panel.Activity.IsVisible &&
                panel.List.Tag == null && panel.QuickList.ItemsSource == null && !panel.QuickPane.IsVisible,
                "minimize drops rows, preview candidates and deferred commands");
        }
        void Restore(int count)
        {
            panel.WindowState = WindowState.Normal;
            WaitFor(() => !panel.HistorySuspended && panel.List.IsHitTestVisible && panel.List.Items.Count == count,
                "restore results from current library");
            Pump();
        }
        void Mutate(Action<History> action)
        {
            var change = panel.ModifyLibrary(h => { action(h); return true; });
            WaitFor(() => change.IsCompleted && change.Result, "background history change while minimized");
            Pump();
            Check(panel.HistorySuspended && panel.List.ItemsSource == null, "no offscreen refresh or decode");
        }
        Row Item(long id) => panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == id);
        WaitFor(() => panel.Sidebar.IsVisible && panel.List.Items.Count == 8, "show independent browser");
        for (int mode = 0; mode < 3; ++mode)
        {
            var references = OpenForSuspension(panel, mode);
            Minimize();
            for (int i = 0; i < 6 && references.Any(r => r.Weak.IsAlive); i++)
            {
                io.Run(() => true).Wait();
                Pump();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Pump();
            }
            var retained = references.Where(r => r.Weak.IsAlive).Select(r => r.Label).ToArray();
            Check(retained.Length == 0, $"suspended reader {mode} retained: {string.Join(", ", retained)}");
            Restore(8);
            panel.ShowHistory();
        }
        var sample = store.Items.Single(c => c.HasFormatting);
        var image = store.Items.Single(c => c.Kind == Kind.Image);
        panel.List.SelectedItem = Item(sample.Id);
        var before = panel.ReadStyles(sample);
        panel.Detail(Item(sample.Id), false);
        WaitFor(() => panel.Page.Content is DetailPage { RichBody.IsVisible: true }, "read formatted attachment");
        var page = (DetailPage)panel.Page.Content;
        var rich = new RichFlow.Layout(page.RichBody);
        var oldDocument = page.RichBody.Document;
        rich.Select(page.RichBody, rich.Value.Text.IndexOf("速写本", StringComparison.Ordinal), 3);
        Minimize();
        Check(panel.Page.Content == null && new TextRange(oldDocument.ContentStart, oldDocument.ContentEnd).Text.Trim().Length == 0,
            "release formatted page even when automation retains the document shell");
        Mutate(h => h.Add(new Entry(Clip.FromText("刚复制的文字", "notepad"))));
        Restore(9);
        WaitFor(() => panel.Page.Content is DetailPage { RichBody.IsVisible: true } reader &&
            reader.RichBody.Selection.Text == "速写本", "restore formatted text and manual selection");
        Check(panel.Page.Content != page && panel.ReadStyles(sample) != before &&
            ((Row)panel.List.Items[0]).Clip.Text == "刚复制的文字" && ((Row)panel.List.SelectedItem).Clip.Id == sample.Id,
            "discard cached attachment task, keep selection by ID and include newest capture");
        panel.ShowHistory();
        panel.List.SelectedItem = Item(image.Id);
        var thumb = Item(image.Id).Thumbnail;
        panel.Detail(Item(image.Id), false);
        WaitFor(() => panel.Page.Content is DetailPage loaded && loaded.Picture.Source is BitmapSource { PixelWidth: 1280 },
            "full picture loaded");
        Minimize();
        Check(panel.Page.Content == null, "image viewer not held in suspended window");
        panel.Open();
        WaitFor(() => panel.Page.Content is DetailPage detail && detail.Picture.Source is BitmapSource { PixelWidth: 1280 },
            "explicit reopen reloads picture");
        Check(thumb != null && Item(image.Id).Thumbnail != null && thumb != Item(image.Id).Thumbnail,
            "fresh bitmap after reactivation");
        panel.ShowHistory();
        panel.Detail(null, true);
        var draft = panel.Page.Content as DetailPage ?? throw new Exception("missing draft");
        draft.Body.Text = "未保存的草稿";
        Minimize();
        Restore(9);
        Check(panel.Page.Content == draft && draft.Dirty && draft.Body.Text == "未保存的草稿", "draft survives minimize");
        draft.Body.Clear();
        panel.ShowHistory();
        panel.List.SelectedItem = Item(sample.Id);
        panel.Detail(Item(sample.Id), false);
        Minimize();
        Mutate(h => h.Edit(sample.Id, "已由另一个窗口编辑"));
        Restore(9);
        Check(panel.Page.Content == null && panel.ToastText.Text.Contains("已变化"),
            "never apply old preview offsets to a replacement payload");
        panel.Search.Text = "github";
        panel.Search.Focus();
        panel.Search.Select(1, 3);
        Pump();
        Check(panel.List.Items.Count == 1, "live filter before minimize");
        Minimize();
        Check(panel.QuickQuery() == ("All", "github"), "query available without materializing rows");
        Mutate(h => h.Add(new Entry(Clip.FromText("github 最新记录", "notepad"))));
        Restore(2);
        Check(panel.Search.Text == "github" && panel.List.SelectedIndex == 1,
            "resume despite normal reopen policy and new matches");
        Check(panel.Search.IsKeyboardFocused && panel.Search.SelectedText == "ith",
            "restore the active search field and selection without selecting all");
        panel.Search.Clear();
        Minimize();
        Mutate(h =>
        {
            for (int i = 0; i < 93; ++i) h.Add(new Entry(Clip.FromText("画册 " + i, "notepad")));
        });
        Restore(103);
        foreach (var mode in new[] { ViewMode.Rich, ViewMode.Compact, ViewMode.Grid })
        {
            panel.SwitchView(mode);
            WaitFor(() => panel.List.IsHitTestVisible, "change layout " + mode);
            panel.List.SelectedIndex = 0;
            panel.MoveSelection(64, false);
            panel.MoveSelection(-1, true);
            Pump();
            panel.NumberVisibleRows();
            var anchor = panel.List.Items.Cast<Row>().Single(r => r.Position == "1");
            double Y(Row row) => ((ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(row))
                .TranslatePoint(new Point(), panel.List).Y;
            double y = Y(anchor);
            var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
            int count = store.Items.Length;
            Minimize();
            Check(anchor.Position == "", "release numbered rows");
            Mutate(h => h.Add(new Entry(Clip.FromText("额外复制 " + mode, "notepad"))));
            Restore(count + 1);
            Check(ids.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)) &&
                Math.Abs(y - Y(Item(anchor.Clip.Id))) < 1, "position and selection survive insertion " + mode);
            Check(panel.List.IsKeyboardFocusWithin, "restore result keyboard focus " + mode);
            panel.MoveSelection(1, true);
            Check(panel.List.SelectedItems.Count == 1, "reverse selection contracts " + mode);
        }
        panel.Search.Text = "画册 8";
        panel.MoveOrDefer(1);
        panel.SelectOrDefer(MainWindow.Pick.Preview);
        Minimize();
        panel.WindowState = WindowState.Normal;
        Minimize();
        int matches = store.Items.Count(c => c.Text.StartsWith("画册 ") && c.Text.Contains("8"));
        Restore(matches);
        Check(panel.Page.Content == null && panel.List.SelectedIndex == 0,
            "rapid minimize cancels old actions and survives interrupted restore");
        panel.MoveSelection(1, true);
        var pair = panel.SelectionFor((Row)panel.List.SelectedItem);
        Minimize();
        Mutate(h => h.Delete(pair[0]));
        Restore(matches - 1);
        Check(panel.List.SelectedItems.Count == 1 && ((Row)panel.List.SelectedItem).Clip.Id == pair[1],
            "only the surviving selection returns");
        Minimize();
        panel.Close();
        Check(!panel.HistorySuspended && !panel.IsVisible, "closing while minimized ends the standalone session");
        panel.Open(rememberTarget: true);
        WaitFor(() => panel.List.Items.Count == store.Items.Length && panel.Search.Text == "", "explicit close honors reset policy");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
