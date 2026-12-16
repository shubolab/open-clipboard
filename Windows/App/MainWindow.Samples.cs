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
        Notice($"已添加 {batch.Length} 条示例", removed == null ? UndoSamples : Restore);
        if (removed != null) UndoButton.Content = "撤销删除";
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
        if (!CanUndoSamples || sampleBatch is not { } batch) { Notice("示例撤销时间已过"); return; }
        ForgetSampleUndo();
        int count = 0;
        if (!await Update(() => count = history.UndoSamples(batch))) return;
        string message = count == batch.Length ? $"已撤销 {count} 条示例" : $"已撤销 {count} 条，跳过已使用或移除的示例";
        Notice(message, removed == null ? null : Restore);
        if (removed != null) UndoButton.Content = "撤销删除";
    }
}
