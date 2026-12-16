using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckNativeTitleCapture(SerialWorker worker)
    {
        using var store = History.Demo([]);
        store.Save(new Preferences());
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 620
        };
        int calls = 0;
        panel.FetchTitle = (request, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<string?>(request.Path == "/yes" ? "湖畔画册 · 初夏篇" : "错误");
        };
        panel.AttachClipboard();
        panel.Show();
        try
        {
            Clipboard.SetText("https://gallery.example.org/before");
            WaitFor(() => panel.List.Items.Count == 1, "capture before title opt-in");
            var prefs = store.Settings.Clone();
            prefs.FetchLinkTitles = true;
            var saved = panel.SavePreferences(prefs);
            WaitFor(() => saved.IsCompleted && saved.Result, "opt in on native clipboard");
            Clipboard.SetText("https://gallery.example.org/private?code=secret");
            WaitFor(() => panel.List.Items.Count == 2, "queries stored offline only");
            Clipboard.SetText("https://gallery.example.org/one\r\nhttps://gallery.example.org/two");
            WaitFor(() => panel.List.Items.Count == 3, "groups stored offline only");
            Check(calls == 0 && panel.LookupCount == 0 && store.Items.All(c => c.Title.Length == 0), "no requests on skipped captures");
            string url = "https://gallery.example.org/yes";
            Clipboard.SetText(url);
            WaitFor(() => panel.List.Items.Count == 4 && ((Row)panel.List.Items[0]).Clip.Title == "湖畔画册 · 初夏篇",
                "native clipboard event schedules one opt-in title and refreshes first row");
            Check(Clipboard.GetText() == url && calls == 1 && store.Items.First().Text == url && store.Usage.Added == 4,
                "supplementary metadata does not change system clipboard, usage or text");
            panel.SaveCurrent();
            Pump();
            worker.Run(() => true).Wait();
            Pump();
            Check(calls == 1, "manual save does not re-fetch");
        }
        finally { panel.Disconnect(); panel.Close(); Pump(); }
    }

    private static void CheckTitlePanel(SerialWorker worker)
    {
        using var store = History.Demo([]);
        var prefs = store.Settings.Clone();
        prefs.Paused = false;
        prefs.FetchLinkTitles = true;
        store.Save(prefs);
        var clips = Enumerable.Range(1, 5).Select(i => store.Add(Text($"https://gallery.example.org/album{i}"))).ToArray();
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 620
        };
        int started = 0, cancelled = 0;
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        panel.FetchTitle = (request, token) =>
        {
            token.Register(() => Interlocked.Increment(ref cancelled));
            Interlocked.Increment(ref started);
            return request.Path == "/album1" ? first.Task : blocked.Task;
        };
        panel.Show();
        try
        {
            WaitFor(() => panel.List.Items.Count == 5, "history before title lookup");
            Check(panel.LookupCount == 0 && started == 0, "no older records queued at startup");
            foreach (var clip in clips) panel.LookupTitle(clip);
            panel.LookupTitle(clips[0]);
            WaitFor(() => started == 3 && panel.LookupCount == 3, "three in flight, same capture shares the job");
            var unrelated = worker.Run(() => store.Items.Length);
            WaitFor(() => unrelated.IsCompleted && unrelated.Result == 5, "clipboard worker remains available");
            panel.Search.Text = "夏天";
            WaitFor(() => panel.List.Items.Count == 0, "initial query misses");
            first.SetResult("湖畔的夏天");
            WaitFor(() => panel.List.Items.Count == 1 && panel.LookupCount == 2, "new title re-runs visible search");
            var row = (Row)panel.List.Items[0];
            Check(row.Caption.Contains("湖畔的夏天") && row.Caption.Contains("gallery.example.org/album1") &&
                row.Clip.Id == clips[0].Id, "title and original address visible together");
            panel.LookupTitle(clips[3]);
            WaitFor(() => started == 4, "released slot is available for next capture");
            int before = cancelled;
            prefs = store.Settings.Clone();
            prefs.FetchLinkTitles = false;
            var change = panel.SavePreferences(prefs);
            WaitFor(() => change.IsCompleted && change.Result && panel.LookupCount == 0 && cancelled == before + 3,
                "opt out cancels all live title jobs");
            blocked.SetResult("太迟了");
            Pump();
            panel.LookupTitle(clips[4]);
            Pump();
            Check(started == 4 && store.Items.Count(c => c.Title != "") == 1, "late response ignored after opt out");
        }
        finally
        {
            panel.Disconnect();
            first.TrySetResult(null);
            blocked.TrySetResult(null);
            panel.Close();
            Pump();
        }
    }
}
