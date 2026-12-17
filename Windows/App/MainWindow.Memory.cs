using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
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
        bool recovering = ConservingMemory == true;
        bool reduced = state == true;
        ConservingMemory = state;
        if (Page.Content is SettingsPage settings) settings.ShowMemory();
        CardThumbnails.Conserve(reduced);
        if (!reduced)
        {
            if (recovering)
            {
                if (List.IsVisible) ResumeCaptions(List);
                if (QuickList.IsVisible) ResumeCaptions(QuickList);
            }
            return;
        }

        styles = new();
        _ = ReleasePages();
        // Never dismiss a pending undo or confirmation to show a reminder.
        if (preferences.WarnLowMemory && !writing && !choosingFile && pending == null &&
            TransferHost.Content == null && Toast.Visibility != Visibility.Visible &&
            confirmingDelete == null && undo == null)
            Notice(Words.MemoryNotice);
    }

    // Visit the realized controls only. Re-running the query here would
    // replace the user's selection and invalidate a pending paste.
    private static void ResumeCaptions(DependencyObject root)
    {
        if (root is CaptionBlock caption) { caption.ResumeStyles(); return; }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
            ResumeCaptions(VisualTreeHelper.GetChild(root, i));
    }

    private async Task ReleasePages()
    {
        try { await worker.Run(history.ReleaseCachedPages); }
        catch (OperationCanceledException) { /* The store is shutting down. */ }
    }
}
