using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard;

public partial class MainWindow
{
    // A virtualized card, preview and editor can share one background read.
    // Removing the clip releases the key and the derived text along with it.
    private ConditionalWeakTable<Clip, Task<StyledText>> styles = new();

    internal Task<StyledText> ReadStyles(Clip source)
    {
        if (!source.HasFormatting) return Task.FromResult(StyledText.Plain(source.Text));
        return styles.GetValue(source, key => worker.Run(() =>
        {
            var entry = history.Get(key.Id);
            if (entry.Item.Digest != key.Digest) throw new InvalidOperationException(Words.ReopenClip);
            return StyledText.Read(entry);
        }));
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
