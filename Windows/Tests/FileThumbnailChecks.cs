using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFileThumbnails(SerialWorker worker, bool screenshots)
    {
        const string folder = @"D:\旅行手记\冬日湖畔\";
        const string first = folder + "山色与晚霞.png", second = folder + "湖畔 · 晨昏.tiff",
            third = folder + "月光小径.svg", fourth = folder + "远山标记.ico", note = folder + "旅行手记.md";
        var time = DateTime.Now;
        var png = Examples.Create(time).First(e => e.Item.Kind == Kind.Image).Image!;
        var small = Pictures.AsPng(Pictures.Decode(png, 128));
        var group = new Entry(Clip.FromFiles([first, fourth, note], "explorer"),
            snapshots: [new FileSnapshot(0, first, png), new FileSnapshot(1, fourth, IconBytes(Pixels(), small))]);
        Entry FileOf(string path, byte[] data) => new(Clip.FromFiles([path], "explorer"),
            snapshots: [new FileSnapshot(0, path, data)]);
        var report = FileOf(second, Seasons());
        var drawing = FileOf(third, VectorLake);
        var ordinary = new Entry(Clip.FromFiles([note], "explorer"));
        int loads = 0;
        var cache = new CardThumbnails((_, slot, token) =>
        {
            ++loads;
            return Task.FromResult(group.Snapshots[slot]);
        });
        var original = new Row(group.Item, [], time);
        var offscreen = new Row(group.Item, ["远山标记"], time);
        cache.Attach(offscreen);
        cache.Detach(offscreen);
        cache.Attach(original);
        cache.Attach(original);
        cache.Detach(original);
        WaitFor(() => original.HasFileThumbnail, "one request for both list containers");
        Check(loads == 1 && cache.Active == 1 && cache.Cached == 1 && offscreen.FileThumbnail == null &&
            original.FileThumbnail is { IsFrozen: true, PixelWidth: SnapshotThumbnail.Edge } &&
            original.Thumbnail == null && original.FileImage!.ImageSource == original.FileThumbnail,
            "quick scroll cancels before decrypt and caps detached copy");
        var retiredCover = original.FileImage!;
        var continuingDrag = new DragCard(original, 1, false);
        cache.Detach(original);
        Check(original.FileImage == null && original.FileThumbnail == null && cache.Active == 0 &&
            retiredCover.ImageSource == null && continuingDrag.Tile.Background is ImageBrush { ImageSource: not null },
            "recycled row releases its last frame while a drag retains its own brush");
        cache.Attach(original);
        Check(original.HasFileThumbnail && loads == 1, "visible again without rereading");
        cache.Attach(offscreen);
        WaitFor(() => offscreen.HasFileThumbnail, "search hit on second snapshot");
        Check(loads == 2 && offscreen.FileThumbnail?.PixelWidth == 128 && cache.Cached == 2, "different slot has its own cover");
        cache.Attach(new Row(group.Item, ["手记.md"], time));
        Check(cache.Active == 2, "no neighboring picture for a matched path with no saved image");
        var replacement = new Entry(group.Item.WithImages([]), snapshots: group.Snapshots);
        cache.KeepCurrent([replacement.Item]);
        Check(cache.Active == 0 && cache.Cached == 0 && !offscreen.HasFileThumbnail &&
            !original.HasFileThumbnail, "invalidate same path, slot and byte count when snapshot changes");
        var pending = new TaskCompletionSource<FileSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? awaited = null;
        var late = new CardThumbnails((_, _, token) => { awaited = token; return pending.Task; });
        late.Attach(original);
        WaitFor(() => awaited.HasValue, "read in flight");
        late.Clear();
        pending.SetResult(group.Snapshots[0]);
        Pump();
        Check(awaited!.Value.IsCancellationRequested && late.Cached == 0 && !original.HasFileThumbnail, "clear cancels in-flight cover");
        using var history = History.Demo([group, report, drawing, ordinary]);
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000,
            Width = 470, Height = 602, ShowInTaskbar = false, ShowActivated = false
        };
        panel.Show();
        Row[] Rows() => panel.List.Items.Cast<Row>().ToArray();
        void Ready() => WaitFor(() => panel.List.Items.Count == 4 && Rows().Count(r => r.HasFileThumbnail) == 3,
            "only the three visible snapshot records have images");
        Ready();
        var file = Rows().Single(r => r.Clip.FileCount == 3);
        var text = Rows().Single(r => r.Clip.FileImages.Length == 0);
        FrameworkElement Part(Row row, string id)
        {
            var card = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(row);
            return (FrameworkElement)card.Template.FindName(id, card);
        }
        Check(file.Clip.Kind == Kind.Files && file.PreviewTile && !text.PreviewTile &&
            ((Border)Part(file, "Tile")).Background is ImageBrush && Part(text, "Mark").IsVisible,
            "rich list keeps file identity and path-only fallback");
        var drag = new DragCard(file, 1, false);
        Check(drag.Tile.Background is ImageBrush { ImageSource: not null } cover && cover != file.FileImage &&
            cover.ImageSource == file.FileThumbnail && !file.Clip.Editable, "drag shares only frozen thumbnail pixels");
        RenderExample(panel, "file-thumbnails", screenshots);
        panel.SwitchView(ViewMode.Compact);
        Pump();
        Ready();
        Check(Part(Rows().Single(r => r.Clip.FileCount == 3), "Tile").IsVisible &&
            !Part(Rows().Single(r => !r.HasFileThumbnail), "Tile").IsVisible, "compact mode only keeps actual images");
        panel.SwitchView(ViewMode.Grid);
        Pump();
        Ready();
        file = Rows().Single(r => r.Clip.FileCount == 3);
        var label = (CaptionBlock)Part(file, "Caption");
        Check(Part(file, "Media").IsVisible && label.IsVisible && label.Text.Contains("山色与晚霞") &&
            Grid.GetRow(label) == 2 && label.TextWrapping == TextWrapping.NoWrap && !Part(file, "Meta").IsVisible,
            "grid file shows a filename and image together");
        RenderExample(panel, "file-thumbnails-grid", screenshots);
        panel.Search.Text = "远山标记";
        WaitFor(() => panel.List.Items.Count == 1 && Rows()[0].FileThumbnail?.PixelWidth == 128, "match uses the specific file in the group");
        panel.SwitchView(ViewMode.Rich);
        Pump();
        panel.Search.Text = "旅行手记.md";
        WaitFor(() => Rows().Length == 2 && Rows().All(r => !r.HasFileThumbnail) &&
            panel.CardThumbnails.Active == 0, "switching to text does not retain sibling art");
        panel.Search.Clear();
        Ready();
        panel.Hide();
        Pump();
        Check(panel.CardThumbnails.Loading == 0 && panel.CardThumbnails.Active == 0,
            "hidden list holds no subscriptions");
        panel.Disconnect();
        panel.Close();
        Check(panel.CardThumbnails.Cached == 0, "disconnect empties thumbnail cache");

        // Exercise WPF's actual virtualizing and recycling panels, including
        // scroll bursts while the decoder for a previous viewport is queued.
        using var many = History.Demo(Enumerable.Range(1, 96).Select(i => FileOf(folder + i + ".png", small)));
        var scroll = new MainWindow(many, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000,
            Width = 470, Height = 602, ShowInTaskbar = false, ShowActivated = false
        };
        scroll.Open();
        scroll.Width = 470;
        scroll.Height = 602;
        WaitFor(() => scroll.List.Items.Count == 96, "long snapshot list ready");
        var covers = scroll.CardThumbnails;
        foreach (var mode in new[] { ViewMode.Rich, ViewMode.Grid, ViewMode.Compact })
        {
            scroll.SwitchView(mode);
            Pump();
            foreach (int index in new[] { 2, 88, 12, 65, 4, 95 })
            {
                scroll.List.Reveal(index);
                Pump();
            }
            WaitFor(() => ((Row)scroll.List.Items[95]).HasFileThumbnail && covers.Loading == 0, "settled at last file " + mode);
            Check(covers.Active > 0 && covers.Active < 32 &&
                scroll.List.Items.Cast<Row>().Count(r => r.HasFileThumbnail) == covers.Active &&
                !((Row)scroll.List.Items[0]).HasFileThumbnail, "only realized rows own decoded pixels " + mode);
        }
        for (int i = 0; i < 96; i += 12)
        {
            scroll.List.Reveal(i);
            Pump();
            WaitFor(() => ((Row)scroll.List.Items[i]).HasFileThumbnail && covers.Loading == 0, "decode window at " + i);
        }
        Check(covers.Cached == CardThumbnails.Capacity, "cover cache bounded after paging through all files");
        scroll.WindowState = WindowState.Minimized;
        WaitFor(() => covers.Cached == 0 && covers.Active == 0, "minimize clears owned covers");
        scroll.WindowState = WindowState.Normal;
        WaitFor(() => covers.Loading == 0 && covers.Active > 0 && covers.Cached > 0, "new containers after resume");
        scroll.Hide();
        scroll.Disconnect();
        scroll.Close();
        CheckImageCardCache(worker, screenshots);
    }

    private static void CheckImageCardCache(SerialWorker worker, bool screenshots)
    {
        static Entry NewPicture(int index)
        {
            int width = 120 + index;
            var pixels = Enumerable.Repeat(0xff000000u | ((uint)(index * 257444) & 0xffffff), width * 138).ToArray();
            byte[] bytes = Pictures.AsPng(BitmapSource.Create(width, 138, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4));
            return new Entry(Clip.FromImage(bytes, "drawing"), bytes);
        }
        using var history = History.Demo(Enumerable.Range(1, 80).Select(NewPicture));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000,
            Width = 452, Height = 590, ShowInTaskbar = false, ShowActivated = false
        };
        var cards = panel.CardThumbnails;
        panel.Open();
        var low = new ManualResetEvent(false);
        var high = new ManualResetEvent(false);
        panel.ObserveMemory(isLow => isLow ? low : high);
        panel.Width = 452;
        panel.Height = 590;
        WaitFor(() => panel.List.Items.Count == 80 && cards.Active > 0, "recycled image rows");
        Row At(int i) => (Row)panel.List.Items[i];
        Row[] Rendered() => panel.List.Items.Cast<Row>().Where(r => r.HasCardThumbnail).ToArray();
        bool Current() => Rendered().All(row => row.CardImage is { ImageSource: BitmapSource source } &&
            source.IsFrozen && source.PixelWidth == row.Clip.Width && source.PixelHeight == row.Clip.Height);
        foreach (var mode in new[] { ViewMode.Rich, ViewMode.Compact, ViewMode.Grid })
        {
            panel.SwitchView(mode);
            Pump();
            foreach (int index in new[] { 79, 12, 43, 32, 0, 79 })
            {
                panel.List.Reveal(index);
                Pump();
            }
            WaitFor(() => At(79).HasCardThumbnail && cards.Loading == 0, "reach end " + mode);
            Check(!At(0).HasCardThumbnail && Current() && Rendered().Length == cards.Active &&
                cards.Active < 32, "no recycled picture or off-screen ownership " + mode);
            low.Set();
            WaitFor(() => panel.ConservingMemory == true && cards.Cached == 0, "clear and pause " + mode);
            Check(At(79).HasCardThumbnail && cards.Bytes == 0, "retain visible brush " + mode);
            var retired = At(79).CardImage!;
            panel.List.Reveal(0);
            Pump();
            Check(Rendered().Length == 0 && retired.ImageSource == null && cards.Active > 0 &&
                cards.Loading == 0 && At(0).Thumbnail != null,
                "pause background decodes, keep explicit preview " + mode);
            low.Reset();
            high.Set();
            WaitFor(() => At(0).HasCardThumbnail && cards.Loading == 0, "resume realized cells " + mode);
            Check(Current() && !At(79).HasCardThumbnail && cards.Bytes is > 0 and <= CardThumbnails.Budget,
                "no stale image after recovery " + mode);
            RenderExample(panel, "thumbnails-" + mode.ToString().ToLowerInvariant(), screenshots);
            high.Reset();
        }
        for (int i = 0; i < 80; i += 5)
        {
            panel.List.Reveal(i);
            Pump();
            WaitFor(() => At(i).HasCardThumbnail && cards.Loading == 0, "settle at image " + i);
        }
        Check(cards.Bytes <= CardThumbnails.Budget && cards.Cached == CardThumbnails.Capacity && Current(),
            "shared item and byte limits after paging");
        var candidate = At(75);
        cards.Attach(candidate);
        cards.Detach(candidate);
        Check(candidate.HasCardThumbnail, "releasing second view does not evict first");
        cards.KeepCurrent([]);
        Check(cards.Cached == 0 && cards.Active == 0 && cards.Bytes == 0 && Rendered().Length == 0,
            "immediate eviction when clips are removed");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
