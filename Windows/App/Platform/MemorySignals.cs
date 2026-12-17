using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenClipboard.Platform;

// Windows leaves the low or high notification signalled for as long as
// its condition is true. A repeating registration would spin. Wait for
// the opposite edge only, staying conservative in the band between them.
internal sealed class MemorySignals : IDisposable
{
    private readonly WaitHandle low, high;
    private readonly Dispatcher dispatcher;
    private readonly Action<bool?> changed;
    private RegisteredWaitHandle? pending;
    private bool disposed;

    private sealed class Signal : WaitHandle
    {
        internal Signal(bool low)
        {
            var handle = CreateMemoryResourceNotification(low ? 0 : 1);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                throw new InvalidOperationException();
            }
            SafeWaitHandle = handle;
        }

        [DllImport("kernel32")]
        private static extern SafeWaitHandle CreateMemoryResourceNotification(int type);
    }

    internal static MemorySignals? Start(Action<bool?> changed, Func<bool, WaitHandle>? create = null)
    {
        create ??= low => new Signal(low);
        WaitHandle? low = null, high = null;
        bool initial;
        try
        {
            low = create(true);
            high = create(false);
            initial = low.WaitOne(0);
        }
        catch (Exception error) when (error is InvalidOperationException or TypeLoadException or EntryPointNotFoundException
            or DllNotFoundException or NotSupportedException or UnauthorizedAccessException)
        {
            low?.Dispose();
            high?.Dispose();
            changed(null);
            return null;
        }
        var watch = new MemorySignals(low, high, changed);
        watch.Sample(initial);
        return watch.disposed ? null : watch;
    }

    private MemorySignals(WaitHandle low, WaitHandle high, Action<bool?> changed)
    {
        this.low = low;
        this.high = high;
        this.changed = changed;
        dispatcher = Dispatcher.CurrentDispatcher;
    }

    private void Sample(bool conserving)
    {
        if (disposed) return;
        pending?.Unregister(null);
        try
        {
            pending = ThreadPool.RegisterWaitForSingleObject(conserving ? high : low, (_, _) =>
            {
                // All state and handle ownership belong to the UI thread.
                // A queued notification is harmless after Disconnect.
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Sample(!conserving)));
            }, null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            Dispose();
            changed(null);
            return;
        }
        changed(conserving);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pending?.Unregister(null);
        pending = null;
        low.Dispose();
        high.Dispose();
    }
}
