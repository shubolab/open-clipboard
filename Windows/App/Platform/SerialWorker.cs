using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace OpenClipboard.Platform;

// Preserve the order of clipboard notifications, edits and writes. No SQLite
// work, decoding of full-size captures or clipboard retries on the UI thread.
internal sealed class SerialWorker : IDisposable
{
    private readonly BlockingCollection<Action> jobs = new();
    private readonly Thread thread;

    public SerialWorker(Action? initialize = null)
    {
        thread = new Thread(() =>
        {
            initialize?.Invoke();
            foreach (var job in jobs.GetConsumingEnumerable()) job();
        }) { IsBackground = true, Name = "Open Clipboard I/O" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> Run<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (jobs.IsAddingCompleted) return Task.FromCanceled<T>(new CancellationToken(true));
        jobs.Add(() =>
        {
            try { result.SetResult(action()); }
            catch (Exception error) { result.SetException(error); }
        });
        return result.Task;
    }

    public void Dispose()
    {
        jobs.CompleteAdding();
        if (thread.Join(2500)) jobs.Dispose();
    }
}
