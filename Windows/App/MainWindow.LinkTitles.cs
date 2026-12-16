using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private sealed class TitleLookup(Clip item)
    {
        internal Clip Item = item;
        internal readonly CancellationTokenSource Cancel = new();
    }

    // Only the dispatcher touches the pending table. Neither DNS nor a
    // slow server may occupy the clipboard worker or delay a paste.
    private readonly Dictionary<long, TitleLookup> lookups = [];
    internal int LookupCount => lookups.Count;
    internal Func<TitleRequest, CancellationToken, Task<string?>> FetchTitle { get; set; } = TitleResolver.Fetch;

    internal void CancelTitle(long id)
    {
        if (!lookups.TryGetValue(id, out var job)) return;
        lookups.Remove(id);
        job.Cancel.Cancel();
    }

    private void CancelTitles()
    {
        foreach (long id in lookups.Keys.ToArray()) CancelTitle(id);
    }

    private void CheckTitles(Clip[] snapshot)
    {
        foreach (var pair in lookups.ToArray())
        {
            var prior = pair.Value.Item;
            var current = Array.Find(snapshot, c => c.Id == pair.Key);
            if (current == null || current.Digest != prior.Digest || current.CopiedUtc != prior.CopiedUtc ||
                current.Hidden || current.Title.Length > 0) CancelTitle(pair.Key);
        }
    }

    internal async void LookupTitle(Clip item)
    {
        if (!preferences.FetchLinkTitles || preferences.Paused || exiting ||
            TitleRequest.For(item) is not TitleRequest request) return;
        if (lookups.TryGetValue(item.Id, out var previous))
        {
            if (previous.Item.Digest == item.Digest) { previous.Item = item; return; }
            CancelTitle(item.Id);
        }
        if (lookups.Count >= 3) return;
        var job = lookups[item.Id] = new TitleLookup(item);
        var token = job.Cancel.Token;
        try
        {
            var result = await Task.Run(() => FetchTitle(request, token), token);
            if (exiting || token.IsCancellationRequested || !preferences.FetchLinkTitles || preferences.Paused || result == null)
                return;
            var captured = job.Item;
            var snapshot = await worker.Run(() => history.ApplyLinkTitle(captured, result, token) ? history.Items : null);
            if (snapshot == null || exiting) return;
            ApplySnapshot(snapshot, groups);
            if (IsVisible) Refresh(SelectedId, resumeOffset: Scroller?.VerticalOffset);
        }
        catch (Exception) { /* Optional metadata must never interrupt capture or surface a URL in an error. */ }
        finally
        {
            if (lookups.TryGetValue(item.Id, out var current) && current == job) lookups.Remove(item.Id);
            job.Cancel.Dispose();
        }
    }
}
