using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Opt-in integration check at the ordinary history limit. Use real DPAPI
    // and SQLite, but no system clipboard, hot keys, or existing user profile.
    private static void CheckScale(string temp)
    {
        const int count = 10000;
        string[] lines = Enumerable.Range(0, count).Select(i => $"湖光山色 {i:D5} · 新方案 🌿").ToArray();
        var path = Path.Combine(temp, "records.txt");
        File.WriteAllLines(path, lines);
        var watch = Stopwatch.StartNew();
        void Elapsed(string name)
        {
            Console.WriteLine($"{name,-28} {watch.Elapsed.TotalMilliseconds,9:F1} ms");
            watch.Restart();
        }
        using (var sample = new History(temp))
        {
            sample.Save(new Preferences { Limit = count, Paused = true });
            Check(sample.ImportLines(TextLines.Read(path), "All").Added == count, "ten thousand DPAPI entries");
        }
        Elapsed("import");
        using var history = new History(temp);
        var items = history.Items;
        Check(items.Select(c => c.Text).SequenceEqual(lines), "reload every line in order");
        Elapsed("open database");
        var group = history.Groups[0];
        var rows = Results.Find(items, group, "新方案 湖光", DateTime.Now);
        Check(rows.Length == count && rows[count - 1].Clip == items.Last(), "full text search ordered");
        Elapsed("query all matches");
        var reversed = items.Reverse().Select(c => c.Id).ToArray();
        Check(history.GetSelection(reversed).Item.Text == string.Join("\r\n", lines.Reverse()), "complete reversed copy");
        Elapsed("prepare selection");
        history.Used(reversed);
        Check(history.Items.SequenceEqual(items), "default reuse leaves all ten thousand original times intact");
        Elapsed("reuse without sorting");
        var settings = history.Settings.Clone();
        settings.KeepOrder = false;
        history.Save(settings);
        watch.Restart();
        history.Used(reversed);
        Check(history.Items.Select(c => c.Id).SequenceEqual(reversed), "reverse reuse in one commit");
        Elapsed("reuse selection");
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        Theme.Apply("Light");
        using var io = new SerialWorker();
        var panel = new MainWindow(history, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == count, "show history");
        Pump();
        Elapsed("first WPF render");
        panel.Search.Text = "新方案 湖光";
        WaitFor(() => panel.List.IsHitTestVisible, "large query");
        Pump();
        Elapsed("WPF type and render");
        panel.List.SelectAll();
        Pump();
        Check(panel.List.SelectedItems.Count == count && panel.SelectionFor((Row)panel.List.Items[0]).SequenceEqual(reversed),
            "all records selected in visible order");
        Check(panel.OutsideCount > count - 100 && panel.OutsideCount < count && panel.LocateSelection.IsVisible,
            "offscreen selection at history limit");
        Elapsed("select all");
        int lead = panel.List.SelectionLead;
        panel.LocateSelection.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Pump();
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(count - 1) != null &&
            panel.List.SelectedItems.Count == count && panel.List.SelectionLead == lead && panel.OutsideCount > count - 100,
            "jump to far edge preserves full batch");
        Elapsed("reveal last selected");
        panel.LocateSelection.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Pump();
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(0) != null &&
            panel.List.SelectedItems.Count == count && panel.List.SelectionLead == lead && panel.OutsideCount < count,
            "jump back after selecting all");
        Elapsed("reveal first selected");
        panel.Refresh(reversed[0], reversed);
        WaitFor(() => panel.List.IsHitTestVisible, "reload while selected");
        Pump();
        Check(panel.List.SelectedItems.Count == count && panel.Count.Text.Contains(count.ToString("N0")), "whole selection restored");
        Elapsed("refresh all selected");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == count - 1, "contract restored range");
        Elapsed("contract by one");
        var partial = reversed.Where((_, i) => i % 4 != 0).ToArray();
        panel.Refresh(partial[0], partial);
        WaitFor(() => panel.List.IsHitTestVisible, "reload discontiguous selection");
        Pump();
        Check(panel.SelectionFor((Row)panel.List.SelectedItem).SequenceEqual(partial), "preserve 7500 discontiguous records");
        Elapsed("refresh partial selection");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == count - 2, "rebuild range after a discontiguous selection");
        Elapsed("extend partial selection");
        panel.Search.Text = "09999";
        WaitFor(() => panel.List.Items.Count == 1, "single result from 10,000");
        Check(((Row)panel.List.SelectedItem).Clip.Id == reversed[0], "unique result verified");
        Elapsed("narrow to one result");
        var database = panel.GetDatabase("All");
        database.WindowStartupLocation = WindowStartupLocation.Manual;
        database.Left = database.Top = -24000;
        database.ShowActivated = database.ShowInTaskbar = false;
        database.Show();
        WaitFor(() => !database.Searching && database.Table.Items.Count == count, "database startup");
        Pump();
        Elapsed("database WPF render");
        var subset = database.Table.Items.Cast<DatabaseRow>().Where((_, i) => i % 4 != 0).ToArray();
        database.Table.SelectRows(subset);
        Check(database.Table.SelectedItems.Count == subset.Length, "database batch selection");
        Elapsed("database select partial");
        database.Update(history.Items, history.Groups);
        WaitFor(() => !database.Searching, "database updated");
        Pump();
        Check(database.Table.SelectedItems.Cast<DatabaseRow>().Select(r => r.Id).SequenceEqual(partial),
            "database retains every chosen ID");
        Elapsed("database restore partial");
        database.Close();
        panel.Disconnect();
        panel.Close();

        var paths = FileSeries(count, Clip.MaxPathText);
        using var files = new History(Path.Combine(temp, "split"));
        files.Save(new Preferences { Limit = count, SplitFiles = true });
        var incoming = new CaptureInput("explorer", ["CF_HDROP"]) { Paths = paths };
        watch.Restart();
        var selection = incoming.Filter(files.Settings);
        Check(selection.Entries.Length == count, "full split file set");
        Elapsed("filter split files");
        var stored = files.Accept(selection);
        Check(stored.Length == count && files.Items.Select(c => c.Text).SequenceEqual(paths), "split file capture order");
        Elapsed("insert split files");
        var updated = files.Accept(new CaptureResult("", [], selection.Entries.Reverse().ToArray()));
        Check(updated.Select(c => c.Id).SequenceEqual(stored.Reverse().Select(c => c.Id)), "file reconciliation preserves identity");
        Elapsed("re-copy reversed files");
        var grouped = files.GetSelection(updated.Select(c => c.Id).ToArray());
        var native = SystemClipboard.NativeFormats(grouped)[15];
        Check(SystemClipboard.UnpackPaths(native).SequenceEqual(paths.Reverse()), "file batch round trip in reverse order");
        Elapsed("prepare and read CF_HDROP");
    }
}
