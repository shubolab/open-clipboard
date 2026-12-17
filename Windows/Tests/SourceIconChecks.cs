using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSourceIcons(SerialWorker worker, bool screenshots)
    {
        using var me = Process.GetCurrentProcess();
        var actual = worker.Run(() => SourceIcon.Read(me.ProcessName, (uint)me.Id)).GetAwaiter().GetResult();
        Check(actual is { IsFrozen: true, PixelWidth: > 0 and <= 128 }, "extract the local process icon and freeze before disposing HICON");
        Check(SourceIcon.Read("not-the-pid", (uint)me.Id) == null &&
            SourceIcon.Read(@"\\invalid\server.exe", (uint)me.Id) == null &&
            SourceIcon.Read(me.ProcessName, 0) == null, "reject unrelated PIDs and path strings");

        const string name = "OpenClipboard";
        int reads = 0;
        using var wait = new ManualResetEventSlim();
        var icons = new SourceIcons((_, _) =>
        {
            Interlocked.Increment(ref reads);
            return wait.Wait(8000) ? actual : null;
        });
        var observed = icons.Observe(name, 1);
        Check(icons.Observe("openclipboard", 1).IsCompleted && icons.Observe(@"D:\App.exe", 1).IsCompleted,
            "coalesce in-flight lookups and reject paths");
        using var history = History.Demo([]);
        history.Add(new Entry(Clip.FromText("这里保留默认的类型图标。", "sample")));
        history.Add(new Entry(Clip.FromText("#4B74D8", name)));
        var scene = Examples.Create(DateTime.Now).First(e => e.Item.Kind == Kind.Image);
        history.Add(new Entry(Clip.FromImage(scene.Image!, name), scene.Image));
        history.Add(new Entry(Clip.FromText("https://github.com/vibecodingworks/open-clipboard", name)));
        history.Add(new Entry(Clip.FromText("周末去湖边，带上相机和速写本。", name)));
        var panel = new MainWindow(history, worker, icons: icons)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false, Height = 680
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 5 && panel.List.IsHitTestVisible, "panel renders before icon available");
        panel.MoveSelection(1, true);
        var selected = panel.SelectionFor((Row)panel.List.Items[0]);
        FrameworkElement Part(int index, string id)
        {
            var card = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(index);
            return (FrameworkElement)card.Template.FindName(id, card);
        }
        panel.UpdateLayout();
        Check(Part(0, "Mark").IsVisible && !Part(0, "SourceMark").IsVisible, "no blank before resource arrives");
        wait.Set();
        WaitFor(() => observed.IsCompleted && Part(0, "SourceMark").IsVisible, "badge updates without a reload");
        RenderExample(panel, "source-icons", screenshots);
        Check(Part(0, "SourceMark").ActualWidth == 28 && Part(1, "SourceMark").IsVisible &&
            !Part(0, "Mark").IsVisible && !Part(1, "Mark").IsVisible && Part(4, "Mark").IsVisible && !Part(4, "SourceMark").IsVisible,
            "normal badge replaces symbol only on matched cards");
        Check(Part(2, "SourceMark").ActualWidth == 20 && Part(2, "Tile").ActualWidth > 75 &&
            Part(3, "SourceMark").ActualWidth == 20 && selected.SequenceEqual(panel.SelectionFor((Row)panel.List.Items[0])) &&
            reads == 1, "inset icons keep picture, color, rows and selection intact");
        void TestCue(int index, string? file = null)
        {
            var row = (Row)panel.List.Items[index];
            var source = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(index);
            var neighbor = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
            var size = source.RenderSize;
            var before = panel.List.SelectedItems.Cast<Row>().ToArray();
            using (var cue = new DragCue(panel.Surface, row, before.Length, true))
            {
                cue.Position(false);
                WaitFor(() => cue.Card.IsVisible && source.Opacity == 0, "preview replaces only the drag origin");
                Pump();
                cue.Card.UpdateLayout();
                Check(!cue.Card.IsHitTestVisible && cue.Card.Opacity < .9, "drag feedback ignores pointer and dims");
                Check(source.RenderSize == size && neighbor.Opacity == 1 && row.Moving,
                    $"non-droppable feedback keeps list bounds {source.RenderSize} vs {size}, neighbor {neighbor.Opacity}, moving {row.Moving}");
                string caption = string.Concat(cue.Card.Title.Inlines.OfType<Run>().Select(run => run.Text));
                Check(caption == row.Caption, $"actual pressed card [{caption}] vs [{row.Caption}], context {cue.Card.Title.DataContext == row}");
                cue.Position(true);
                Pump();
                cue.Card.UpdateLayout();
                Check(cue.Card.Opacity > .9 && cue.Card.Pill.IsVisible == (before.Length > 1) &&
                    cue.Card.Amount.Text == $"{before.Length} 条", "selection count and permitted target feedback");
                Check(row.PreviewTile ? cue.Card.Tile.Background is ImageBrush && cue.Card.SmallOrigin.IsVisible :
                    cue.Card.Origin.IsVisible && cue.Card.Info.Text.Contains("纯文本"), "drag source and thumbnail or modifier");
                if (screenshots && file != null)
                {
                    var bmp = new RenderTargetBitmap((int)cue.Card.ActualWidth, (int)cue.Card.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(cue.Card);
                    File.WriteAllBytes(".build/previews/" + file + ".png", Pictures.AsPng(bmp));
                }
            }
            Pump();
            Check(!row.Moving && source.Opacity == 1 && before.SequenceEqual(panel.List.SelectedItems.Cast<Row>()),
                "cancelling restores the original row without changing selection");
        }
        TestCue(1, "drag-link");
        panel.MoveSelection(1, true);
        TestCue(2, "drag-picture");
        var highlight = new Row(((Row)panel.List.Items[0]).Clip, ["速写本"], DateTime.Now);
        using (var cue = new DragCue(panel.Surface, highlight, 1, false))
        {
            cue.Position(true);
            WaitFor(() => cue.Card.Title.Inlines.OfType<Run>().Any(r => r.Text == "速写本" && r.Background != null),
                "search terms remain highlighted in drag card");
        }
        panel.SwitchView(ViewMode.Compact);
        RenderExample(panel, "source-compact", screenshots);
        Check(!Part(2, "SourceMark").IsVisible && Part(2, "Tile").IsVisible && !Part(0, "Tile").IsVisible,
            "compact mode keeps previews without source icon");
        TestCue(2);
        panel.SwitchView(ViewMode.Grid);
        RenderExample(panel, "source-grid", screenshots);
        TestCue(2);
        panel.SwitchView(ViewMode.Rich);
        WaitFor(() => Part(0, "SourceMark").IsVisible, "restore icons after switching view");
        panel.EditGroup(null, true);
        Pump();
        var rule = (RuleEditor)((GroupEditor)panel.Page.Content).Rules.Children[0];
        rule.Set(new SmartRule(RuleField.Source, name));
        rule.Sources.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var picker = (SourcePicker)((GroupEditor)panel.Page.Content).Sources.Content;
        var first = (ListBoxItem)picker.List.ItemContainerGenerator.ContainerFromIndex(0);
        var fallback = (ListBoxItem)picker.List.ItemContainerGenerator.ContainerFromIndex(1);
        Check(!((Border)first.Template.FindName("Letter", first)).IsVisible &&
            ((Border)fallback.Template.FindName("Letter", fallback)).IsVisible && reads == 1,
            "source picker reuses only observed badges and shows initials for the rest");
        panel.ShowHistory();
        Pump();
        icons.Clear();
        panel.Refresh();
        WaitFor(() => !Part(0, "SourceMark").IsVisible && Part(0, "Mark").IsVisible, "reset clears session icons");
        panel.Disconnect();
        panel.Close();

        Row RowFor(string key) => new(Clip.FromText("row", key), [], DateTime.Now);
        using var delay = new ManualResetEventSlim();
        var queued = new SourceIcons((_, _) => delay.Wait(8000) ? actual : null);
        var old = queued.Observe("closing", 14);
        Row pending = RowFor("closing");
        queued.Attach([pending]);
        queued.Clear();
        delay.Set();
        WaitFor(() => old.IsCompleted, "late icon completed");
        Check(!pending.Icon.Available, "a stale load cannot repopulate after reset");
        int attempts = 0;
        var bounded = new SourceIcons((_, pid) => { ++attempts; return pid == 7 ? null : actual; });
        void Load(string key, uint pid)
        {
            var task = bounded.Observe(key, pid);
            WaitFor(() => task.IsCompleted, "async lookup");
        }
        Load("editor", 7); Load("editor", 7); Load("EDITOR", 8); Load("editor", 9);
        Check(attempts == 2, "failed process retries on new PID, success cached");
        for (int i = 0; i < SourceIcons.Limit; i++) Load("QA" + i, 9);
        Row oldest = RowFor("editor"), recent = RowFor("QA1");
        var sample = new Row(recent.Clip.With(sample: true), [], DateTime.Now);
        bounded.Attach([oldest, recent, sample]);
        Check(!oldest.Icon.Available && recent.Icon.Available && !sample.Icon.Available, "bounded cache and no fabricated sample origins");
    }
}
