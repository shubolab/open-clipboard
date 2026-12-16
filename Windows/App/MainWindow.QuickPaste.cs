using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private uint? ignoredSequence;
    private TaskCompletionSource<bool>? captureIdle;

    internal (string Key, string Search) QuickQuery()
    {
        if (!preferences.QuickFromView) return (Filter.All, "");
        if (IsVisible || HistorySuspended) return (ActiveGroup.Key, Search.Text);
        var view = ResumableView;
        return (view == null ? StartGroup : ResumeGroup(view.Section), view?.Search ?? "");
    }

    // Never open a panel just to paste. The read snapshot waits behind the
    // clipboard monitor, then search runs independently of the storage queue.
    internal async Task QuickPaste()
    {
        if (exiting || writing || choosingFile || menuOpen || Page.Content != null || database?.IsActive == true || inspector?.IsActive == true) return;
        uint sequence = SystemClipboard.Sequence;
        IntPtr foreground = Desktop.Foreground;
        bool standalone = (IsVisible || HistorySuspended) && !transient;
        bool direct = !IsVisible || foreground != handle;
        var destination = standalone ? null : direct ? Desktop.Destination.Capture(foreground, handle) : target;
        if (!standalone && destination == null) return;
        bool LostTarget() => Desktop.Foreground != foreground ||
            destination != null && !(direct ? destination.StillFocused : destination.Available);

        CancelSelection();
        pending?.Cancel();
        using var cancellation = pending = new CancellationTokenSource();
        var token = cancellation.Token;
        bool shown = IsVisible;
        bool fromView = preferences.QuickFromView;
        var focus = Keyboard.FocusedElement;
        bool Stale() => exiting || token.IsCancellationRequested || LostTarget() || SystemClipboard.Sequence != sequence ||
            shown != IsVisible || choosingFile || Page.Content != null || menuOpen || writing ||
            preferences.QuickFromView != fromView || shown && focus != Keyboard.FocusedElement;
        try
        {
            // WM_HOTKEY can precede a queued WM_CLIPBOARDUPDATE.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (Stale()) return;
            // If the window could not register for notifications, the next
            // timer tick may still be far away. Join the fresh copy now.
            desktop?.CheckNow();
            if (captureIdle != null) await captureIdle.Task;
            if (Stale() || ignoredSequence == sequence) return;
            var snapshot = await worker.Run(() => (history.Items, history.Groups));
            if (Stale() || reading > 0) return;
            var query = QuickQuery();
            var group = snapshot.Groups.FirstOrDefault(g => g.Key == query.Key) ?? snapshot.Groups[0];
            var result = await Task.Run(() => Results.Query(snapshot.Items, group,
                Results.Terms(query.Search), DateTime.Now, token, history.IsDemo).FirstOrDefault(), token);
            if (Stale() || QuickQuery() != query || groups != snapshot.Groups) return;
            if (result == null)
            {
                if (shown) Notice(Words.NoClipAvailable);
                return;
            }
            pending = null;
            await WriteSelection([result.Id], sequence, destination, standalone, result.HasFormatting,
                direct: direct, interrupted: LostTarget, expected: snapshot.Items);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { if (pending == cancellation) pending = null; }
    }
}
