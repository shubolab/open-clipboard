using System;
using System.Collections.Generic;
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
    internal delegate Task<Func<Task>> Preparation(string value, TargetAction action, CancellationToken token);
    private readonly Preparation prepare;

    internal TargetOpener() : this(Prepare) { }
    internal TargetOpener(Preparation prepare) => this.prepare = prepare;

    private static Task<Func<Task>> Prepare(string value, TargetAction action, CancellationToken token)
    {
        if (action == TargetAction.Document) return DocumentOpening.Prepare(value, token);
        var info = Exports.Prepare(value, action == TargetAction.Locate, action == TargetAction.Edge);
        return Task.FromResult<Func<Task>>(() => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            Exports.Launch(info);
        }, token));
    }

    internal void Cancel(Window owner)
    {
        if (pending.TryGetValue(owner, out var previous))
        {
            pending.Remove(owner);
            previous.Cancel();
        }
    }

    internal async Task Open(Window owner, string value, TargetAction action, Func<bool> current)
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
            bool file = action is TargetAction.Document or TargetAction.Locate;
            if (file) await files.WaitAsync(token);
            Func<Task> launch;
            try { launch = await Task.Run(() => prepare(value, action, token), token); }
            finally { if (file) files.Release(); }

            // Windows.System.Launcher must be invoked on the dispatcher.
            // ShellExecute and Explorer still run on a worker.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!Valid()) return;
            await launch();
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
