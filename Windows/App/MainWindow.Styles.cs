using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    // A history clip can outlive thousands of visual containers. Bound
    // cached style reads even when every matching clip is still in history.
    // Weak keys also let deleted clips disappear before the next eviction.
    internal const int StyleCount = 48, StyleBytes = 96 * 1024;
    private sealed class StyleCards
    {
        internal readonly ConditionalWeakTable<Clip, Task<StyledText>> Entries = new();
        internal readonly Queue<WeakReference<Clip>> Order = new();
    }
    private volatile StyleCards styles = new();

    internal Task<StyledText> ReadStyles(Clip source)
    {
        // Windows stores HTML and RTF together in a single encrypted
        // attachment. Its size is known before any decryption or parsing.
        if (!source.HasFormatting || ConservingMemory == true || source.Text.Length > 65536 ||
            source.Cost - source.Text.Length * 2 > StyleBytes)
            return Task.FromResult(StyledText.Plain(source.Text));
        var cache = styles;
        if (cache.Entries.TryGetValue(source, out var existing)) return existing;
        while (cache.Order.Count >= StyleCount)
            if (cache.Order.Dequeue().TryGetTarget(out var old)) cache.Entries.Remove(old);
        var pendingRead = worker.Run(() =>
        {
            if (styles != cache) return StyledText.Plain(source.Text);
            var entry = history.Get(source.Id);
            if (entry.Item.Digest != source.Digest) throw new InvalidOperationException(Words.ReopenClip);
            return StyledText.Read(entry);
        });
        cache.Entries.Add(source, pendingRead);
        cache.Order.Enqueue(new WeakReference<Clip>(source));
        return pendingRead;
    }

    internal Task<InlinePreview> ReadPreview(Clip source, CancellationToken token) => worker.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var entry = history.Get(source.Id);
        if (entry.Item.Digest != source.Digest) throw new InvalidOperationException(Words.ReopenClip);
        token.ThrowIfCancellationRequested();
        return new InlinePreview(StyledText.ReadInline(entry, token), token);
    });

    internal async Task CopyInline(InlineDocument value, CancellationToken token)
    {
        if (value.Count == 0) { await CopyFragment(value.Value, () => token.IsCancellationRequested); return; }
        if (writing || exiting) throw new InvalidOperationException(Words.RetrySoon);
        uint sequence = SystemClipboard.Sequence;
        writing = true;
        try { await worker.Run(() => SystemClipboard.WriteInline(handle, value, sequence, token)); }
        finally { writing = false; }
    }

    internal async Task CopyFragment(StyledText value, Func<bool> cancelled)
    {
        if (writing || exiting) throw new InvalidOperationException(Words.RetrySoon);
        uint sequence = SystemClipboard.Sequence;
        writing = true;
        try
        {
            await worker.Run(() => !value.Styled || string.IsNullOrWhiteSpace(value.Text)
                ? SystemClipboard.WriteText(handle, value.Text, sequence, cancelled)
                : SystemClipboard.Write(handle, value.Encode("Open Clipboard"), sequence, cancelled: cancelled));
        }
        finally { writing = false; }
    }
}
