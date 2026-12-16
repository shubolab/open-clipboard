using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace OpenClipboard.Platform;

// One pending action per window. An unreachable share can hold File.Exists
// for seconds. Keep that work bounded and never launch from the probe itself.
internal sealed class TargetOpener
{
    private readonly Dictionary<Window, CancellationTokenSource> pending = new();
    private readonly SemaphoreSlim files = new(2);
    private readonly Func<string, bool, bool, ProcessStartInfo> prepare;
    private readonly Action<ProcessStartInfo> launch;

    internal TargetOpener() : this(Exports.Prepare, Exports.Launch) { }

    internal TargetOpener(Func<string, bool, bool, ProcessStartInfo> prepare, Action<ProcessStartInfo> launch)
    {
        this.prepare = prepare;
        this.launch = launch;
    }

    internal void Cancel(Window owner)
    {
        if (pending.TryGetValue(owner, out var previous))
        {
            pending.Remove(owner);
            previous.Cancel();
        }
    }

    internal async Task Open(Window owner, string value, bool file, bool edge, Func<bool> current)
    {
        owner.Dispatcher.VerifyAccess();
        Cancel(owner);
        if (!owner.IsVisible || !current()) return;
        using var source = pending[owner] = new CancellationTokenSource();
        var token = source.Token;
        void Lost(object? sender, EventArgs e) => source.Cancel();
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => source.Cancel();
        bool Valid() => !token.IsCancellationRequested && owner.IsVisible && current();
        owner.Deactivated += Lost;
        owner.Closed += Lost;
        owner.IsVisibleChanged += VisibilityChanged;
        try
        {
            if (file) await files.WaitAsync(token);
            ProcessStartInfo info;
            try { info = await Task.Run(() => prepare(value, file, edge), token); }
            finally { if (file) files.Release(); }

            // Give queued input (including a new selection) priority over
            // invoking the OS. ShellExecute itself may block, so keep it off UI.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!Valid()) return;
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                launch(info);
            }, token);
        }
        catch (Exception) when (!Valid()) { }
        finally
        {
            owner.Deactivated -= Lost;
            owner.Closed -= Lost;
            owner.IsVisibleChanged -= VisibilityChanged;
            if (pending.TryGetValue(owner, out var active) && active == source) pending.Remove(owner);
        }
    }
}
