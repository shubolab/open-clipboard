using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    // Virtualized cards can share a background read without storing images.
    // Removing the clip releases the key and the derived text along with it.
    private ConditionalWeakTable<Clip, Task<StyledText>> styles = new();

    internal Task<StyledText> ReadStyles(Clip source)
    {
        if (!source.HasFormatting) return Task.FromResult(StyledText.Plain(source.Text));
        Task<StyledText> Load(Clip key) => worker.Run(() =>
        {
            var entry = history.Get(key.Id);
            if (entry.Item.Digest != key.Digest) throw new InvalidOperationException(Words.ReopenClip);
            return StyledText.Read(entry);
        });
        return ConservingMemory == true ? Load(source) : styles.GetValue(source, Load);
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
