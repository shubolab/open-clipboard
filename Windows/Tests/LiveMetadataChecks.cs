using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLiveMetadata(SerialWorker io)
    {
        var records = Examples.Demo(DateTime.Now);
        records.Add(new Entry(Clip.FromFiles([@"C:\笔记\清晨.txt", @"D:\图集\春日.png"], "explorer")));
        using var store = History.Demo(records);
        using var source = History.Demo(records);
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21000, Top = -21900,
            ShowActivated = false, ShowInTaskbar = false, Width = 806, Height = 650
        };
        panel.Show();
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == records.Count, "open live readers");
        var data = OffscreenDatabase(panel);
        foreach (var kind in new[] { Kind.Text, Kind.Files, Kind.Image })
        {
            var row = panel.List.Items.Cast<Row>().Single(r => r.Clip.Kind == kind &&
                (kind != Kind.Text || r.Clip.Text.Length > TextSections.Size));
            var saved = source.Items.Single(c => c.Digest == row.Clip.Digest);
            string title = "春日归档 · " + kind;
            source.Rename(saved.Id, title);
            using var stream = new MemoryStream();
            source.WriteArchive(stream);
            stream.Position = 0;
            var archive = ArchiveFile.Read(stream);
            panel.List.SelectedItem = row;
            panel.Detail(row, false);
            var reader = (DetailPage)panel.Page.Content;
            data.Table.SelectedItem = data.Table.Items.Cast<DatabaseRow>().Single(r => r.Id == row.Clip.Id);
            if (!data.Inspector.IsVisible) data.Eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => data.PreviewContent.Content is DetailPage current && current.ItemId == row.Clip.Id,
                "inspect the same entry in two windows");
            var inspector = (DetailPage)data.PreviewContent.Content;
            var pinned = panel.GetPreview(row);
            pinned.Top = pinned.Left = -21800;
            pinned.ShowActivated = pinned.ShowInTaskbar = false;
            pinned.Show();
            Pump();
            DetailPage[] pages = [reader, inspector, pinned.Detail];
            if (kind == Kind.Image)
                WaitFor(() => pages.All(p => p.Picture.Source is BitmapSource { PixelWidth: 1280 }), "three live images");
            else foreach (var page in pages)
            {
                page.Flip(1);
                if (kind == Kind.Text) page.Body.Select(page.Body.Text.IndexOf("梧桐", StringComparison.Ordinal), 2);
            }
            Pump();
            var displayed = pages.Select(page => page.Picture.Source).ToArray();
            var position = pages[0].Position.Text;
            var start = pages[0].Body.SelectionStart;
            if (kind == Kind.Text)
                Check(position.StartsWith("第 2 / ") && pages.All(p => p.Position.Text == position &&
                    p.Body.SelectionStart == start && p.Body.SelectedText == "梧桐"), "select the same phrase on the second page");
            Check(pages.All(p => !p.Info.Text.StartsWith(title)), "title is absent before import");
            var merge = panel.ModifyLibrary(h => h.ImportArchive(archive));
            WaitFor(() => merge.IsCompleted && !data.Searching && panel.List.IsHitTestVisible, "refresh after an archive merge");
            Check(merge.Result.Added == 0 && merge.Result.Merged == records.Count && merge.Result.Total == records.Count,
                "title-only metadata is counted as a merge");
            Check(panel.Page.Content == reader && data.PreviewContent.Content == inspector && pinned.Detail == pages[2] &&
                pages.All(p => p.Info.Text.StartsWith(title) && p.DisplayedRow?.Clip.Title == title),
                "refresh metadata in all windows without replacing the reader for " + kind);
            Check(panel.QuickList.SelectedItem is Row chosen && chosen.Clip.Id == row.Clip.Id && chosen.Clip.Title == title,
                "candidate follows refreshed metadata for " + kind);
            if (kind == Kind.Text)
                Check(pages.All(p => p.Position.Text == position && p.Body.SelectionStart == start && p.Body.SelectedText == "梧桐"),
                    "keep long section and manual selection");
            else if (kind == Kind.Files)
                Check(pages.All(p => p.CurrentTarget == @"D:\图集\春日.png"), "keep file position and avoid reopening the file");
            else Check(pages.Select(p => p.Picture.Source).SequenceEqual(displayed), "reuse all three image frames");
            pinned.Close();
            panel.ShowHistory();
            Pump();
        }
        data.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
