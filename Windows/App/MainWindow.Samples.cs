using System;
using System.Diagnostics;
using System.Windows.Threading;
using OpenClipboard.Core;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly DispatcherTimer sampleUndoTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly Stopwatch sampleAge = new();
    private Clip[]? sampleBatch;
    private bool addingSamples;
    internal bool CanUndoSamples => sampleBatch != null && sampleAge.Elapsed < sampleUndoTimer.Interval;

    private void StartSampleUndo(Clip[] batch)
    {
        ForgetSampleUndo();
        sampleBatch = batch;
        sampleAge.Restart();
        sampleUndoTimer.Start();
        Notice(string.Format(Words.AddedSamples, batch.Length), removed == null ? UndoSamples : Restore);
        if (removed != null) UndoButton.Content = Words.UndoDelete;
    }

    private void ForgetSampleUndo()
    {
        sampleUndoTimer.Stop();
        sampleAge.Reset();
        sampleBatch = null;
        if (undo == UndoSamples) ClearNotice();
    }

    internal async void UndoSamples()
    {
        if (exiting || choosingFile || addingSamples) return;
        if (!CanUndoSamples || sampleBatch is not { } batch) { Notice(Words.SamplesExpired); return; }
        ForgetSampleUndo();
        int count = 0;
        if (!await Update(() => count = history.UndoSamples(batch))) return;
        string message = count == batch.Length ? string.Format(Words.SamplesUndone, count) : string.Format(Words.SamplesSkipped, count);
        Notice(message, removed == null ? null : Restore);
        if (removed != null) UndoButton.Content = Words.UndoDelete;
    }
}
