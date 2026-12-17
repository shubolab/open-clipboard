using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

// The history and preview lists can display the same row. Images and file
// snapshots share a decoder and a budget. The identity is the immutable
// thumbnail or file index, never a path or a user-editable title.
internal sealed class CardThumbnails(Func<Clip, int, CancellationToken, Task<FileSnapshot>> read)
{
    internal const int Capacity = 32;
    internal const long Budget = 8 * 1024 * 1024;
    private readonly SemaphoreSlim slot = new(1);
    private readonly Dictionary<Row, Request> active = [];
    private readonly Dictionary<(Array Data, int Index), CachedImage> cache = [];
    private long order;
    private bool conserving;
    internal long Bytes { get; private set; }
    internal int Cached => cache.Count;
    internal int Active => active.Count;
    internal int Loading => active.Count(item => item.Value.Source != null);

    private sealed class CachedImage(BitmapSource? image, long last)
    {
        internal readonly BitmapSource? Image = image;
        internal readonly long Bytes = image == null ? 0 :
            (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
        internal long Last = last;
    }

    private sealed class Request(Array data, int index)
    {
        internal readonly (Array Data, int Index) Key = (data, index);
        internal int Users = 1;
        internal bool Completed;
        internal CancellationTokenSource? Source;
    }

    internal void Conserve(bool reduce)
    {
        if (conserving == reduce) return;
        conserving = reduce;
        if (reduce) { EmptyCache(); return; }
        // A currently displayed image stays attached. Resume only requests
        // still needed by a visible cell, after both lists have settled.
        foreach (var pair in active.ToArray())
            if (!pair.Value.Completed && pair.Value.Source == null) Start(pair.Key, pair.Value);
    }

    internal void Attach(Row row)
    {
        if (active.TryGetValue(row, out var visible)) { ++visible.Users; return; }
        Request request;
        if (row.Clip is { Kind: Kind.Image, Thumbnail: { } thumbnail })
            request = new Request(thumbnail, 0);
        else
        {
            var files = row.Clip.FileImages;
            if (files.Length == 0) return;
            int index = row.Targets?.Best ?? 0;
            if (!files.Any(item => item.Index == index)) return;
            request = new Request(files, index);
        }
        active.Add(row, request);
        if (!conserving) Start(row, request);
    }

    private void Start(Row row, Request request)
    {
        if (!cache.TryGetValue(request.Key, out var found)) { Load(row, request); return; }
        found.Last = ++order;
        request.Completed = true;
        Set(row, found.Image);
    }

    private static void Set(Row row, BitmapSource? image)
    {
        if (row.Clip.Kind == Kind.Image) row.SetCardThumbnail(image);
        else row.SetFileThumbnail(image);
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
        Set(row, null);
    }

    internal void Clear()
    {
        foreach (var row in active.Keys.ToArray()) Forget(row);
        EmptyCache();
    }

    private void EmptyCache()
    {
        cache.Clear();
        Bytes = 0;
    }

    private void Remove((Array Data, int Index) key)
    {
        Bytes -= cache[key].Bytes;
        cache.Remove(key);
    }

    private void Remember((Array Data, int Index) key, BitmapSource? image)
    {
        var entry = new CachedImage(image, ++order);
        if (cache.ContainsKey(key)) Remove(key);
        if (entry.Bytes > Budget) return;
        while (cache.Count >= Capacity || Bytes + entry.Bytes > Budget)
            Remove(cache.OrderBy(pair => pair.Value.Last).First().Key);
        cache[key] = entry;
        Bytes += entry.Bytes;
    }

    internal void KeepCurrent(Clip[] items)
    {
        if (cache.Count == 0 && active.Count == 0) return;
        var current = new HashSet<Array>();
        foreach (var clip in items)
        {
            if (clip.Thumbnail != null) current.Add(clip.Thumbnail);
            if (clip.FileImages.Length > 0) current.Add(clip.FileImages);
        }
        foreach (var key in cache.Keys.Where(k => !current.Contains(k.Data)).ToArray()) Remove(key);
        foreach (var pair in active.Where(p => !current.Contains(p.Value.Key.Data)).ToArray()) Forget(pair.Key);
    }

    private async void Load(Row row, Request request)
    {
        using var source = request.Source = new CancellationTokenSource();
        var token = source.Token;
        BitmapSource? image = null;
        try
        {
            // A fast scroll can recycle a cell before its first frame.
            // File reads use a longer delay before submitting decryption.
            if (request.Key.Data is byte[]) await Task.Yield();
            else await Task.Delay(90, token);
            await slot.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if (conserving) return;
                if (request.Key.Data is byte[] bytes)
                    image = await Task.Run(() => Pictures.Decode(bytes, 240), token);
                else
                {
                    var snapshot = await read(row.Clip, request.Key.Index, token);
                    image = await Task.Run(() => SnapshotThumbnail.Render(snapshot, token), token);
                }
            }
            finally { slot.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { /* The caption or original file path remains usable. */ }
        finally { request.Source = null; }
        if (token.IsCancellationRequested || !active.TryGetValue(row, out var current) || current != request) return;
        request.Completed = true;
        if (!conserving) Remember(request.Key, image);
        Set(row, image);
    }
}
