using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private MemorySignals? memorySignals;
    internal bool? ConservingMemory { get; private set; } = false;

    internal void ObserveMemory(Func<bool, WaitHandle>? create = null)
    {
        if (exiting || memorySignals != null) return;
        memorySignals = MemorySignals.Start(OnMemoryChanged, create);
    }

    private void OnMemoryChanged(bool? state)
    {
        if (exiting) return;
        diagnostics.Memory(state);
        if (state == ConservingMemory) return;
        bool reduced = state == true;
        ConservingMemory = state;
        if (Page.Content is SettingsPage settings) settings.ShowMemory();
        FileThumbnails.Conserve(reduced);
        foreach (Row row in List.Items) row.Conserve(reduced);
        if (!reduced) return;

        styles = new();
        _ = ReleasePages();
        // Never dismiss a pending undo or confirmation to show a reminder.
        if (preferences.WarnLowMemory && !writing && !choosingFile && pending == null &&
            TransferHost.Content == null && Toast.Visibility != Visibility.Visible &&
            confirmingDelete == null && undo == null)
            Notice(Words.MemoryNotice);
    }

    private async Task ReleasePages()
    {
        try { await worker.Run(history.ReleaseCachedPages); }
        catch (OperationCanceledException) { /* The store is shutting down. */ }
    }
}
