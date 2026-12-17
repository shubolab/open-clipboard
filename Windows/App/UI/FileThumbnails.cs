using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

// A row can simultaneously appear in both the history and the preview list.
// A snapshot index is immutable. Replacing a file, even with the same path
// and byte count, creates a new index and cannot reuse its predecessor's art.
internal sealed class FileThumbnails(Func<Clip, int, CancellationToken, Task<FileSnapshot>> read)
{
    internal const int Capacity = 32;
    private readonly SemaphoreSlim slot = new(1);
    private readonly Dictionary<Row, Request> active = [];
    private readonly Dictionary<(FileSlot[] Files, int Index), (BitmapSource? Image, long Last)> cache = [];
    private long order;
    private bool conserving;
    internal void Conserve(bool activeNow)
    {
        conserving = activeNow;
        if (conserving) cache.Clear();
        // Keep attached covers and their reference counts intact. The last
        // cell to detach releases its picture without retaining a spare copy.
    }

    internal int Cached => cache.Count;
    internal int Active => active.Count;
    internal int Loading => active.Count(item => item.Value.Source != null);

    private sealed class Request
    {
        internal int Users = 1;
        internal CancellationTokenSource? Source;
    }

    internal void Attach(Row row)
    {
        if (row.Clip.FileImages.Length == 0) return;
        if (active.TryGetValue(row, out var visible)) { ++visible.Users; return; }
        int index = row.Targets?.Best ?? 0;
        var files = row.Clip.FileImages;
        if (!files.Any(item => item.Index == index)) return;
        var request = new Request();
        active.Add(row, request);
        if (cache.TryGetValue((files, index), out var found))
        {
            cache[(files, index)] = (found.Image, ++order);
            row.SetFileThumbnail(found.Image);
        }
        else Load(row, request, index);
    }

    internal void Detach(Row row)
    {
        if (active.TryGetValue(row, out var visible) && --visible.Users == 0) Forget(row);
    }

    private void Forget(Row row)
    {
        var current = active[row];
        active.Remove(row);
        current.Source?.Cancel();
        row.SetFileThumbnail(null);
    }

    internal void Clear()
    {
        foreach (var row in active.Keys.ToArray()) Forget(row);
        cache.Clear();
    }

    internal void KeepCurrent(Clip[] items)
    {
        if (cache.Count == 0 && active.Count == 0) return;
        var current = new HashSet<FileSlot[]>(items.Where(c => c.FileImages.Length > 0).Select(c => c.FileImages));
        foreach (var key in cache.Keys.Where(k => !current.Contains(k.Files)).ToArray()) cache.Remove(key);
        foreach (var row in active.Keys.Where(r => !current.Contains(r.Clip.FileImages)).ToArray()) Forget(row);
    }

    private async void Load(Row row, Request request, int index)
    {
        using var source = request.Source = new CancellationTokenSource();
        var token = source.Token;
        BitmapSource? image = null;
        try
        {
            // Let fast scrolling, searching and recycled cells settle before
            // submitting even one decryption request to the history worker.
            await Task.Delay(90, token);
            await slot.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                var snapshot = await read(row.Clip, index, token);
                image = await Task.Run(() => SnapshotThumbnail.Render(snapshot, token), token);
            }
            finally { slot.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { /* The path and existing application icon remain usable. */ }
        finally { request.Source = null; }
        if (token.IsCancellationRequested || !active.TryGetValue(row, out var current) || current != request) return;
        if (!conserving)
        {
            if (cache.Count >= Capacity) cache.Remove(cache.OrderBy(pair => pair.Value.Last).First().Key);
            cache[(row.Clip.FileImages, index)] = (image, ++order);
        }
        row.SetFileThumbnail(image);
    }
}
