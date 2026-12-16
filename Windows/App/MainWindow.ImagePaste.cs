using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private string? pasteProgress;
    private bool CanPastePictures => !standalone && editorTarget == null && target?.Available == true && preferences.AutoPaste;

    private void PastePicturesClicked(object sender, RoutedEventArgs e)
    {
        if (Multiple && Selected is Row row) Confirm(row);
    }

    // Start foreground handoff before hiding the panel. Ignore only the
    // cancellation caused by our own Hide. The next Open must stop the run.
    private Task<PasteOutcome>? Handoff(IPasteTarget? destination, uint sequence, bool automatic,
        CancellationTokenSource cancellation, long[] ids, bool direct)
    {
        handingOff = !direct;
        var delivery = destination?.Deliver(handle, sequence, automatic, cancellation.Token, direct);
        if (!direct && !Topmost)
        {
            pending = null;
            try { Dismiss(ids); }
            finally { pending = cancellation; }
        }
        return delivery;
    }

    // Windows exposes one native bitmap at a time. Decode at most one
    // original per step. Do not stage files or press Enter in a target.
    internal async Task<int> PasteImages(Clip[] pictures, IPasteTarget destination)
    {
        if (writing || exiting || Busy || !preferences.AutoPaste || pictures.Length < 2 ||
            pictures.Any(c => c.Kind != Kind.Image) || !destination.CanStart(handle)) return 0;
        var ids = pictures.Select(c => c.Id).ToArray();
        pending?.Cancel();
        using var cancellation = pending = new CancellationTokenSource();
        var token = cancellation.Token;
        uint sequence = SystemClipboard.Sequence;
        int sent = 0;
        bool wrote = false;
        writing = true;
        Func<bool> focused = () => destination.CanStart(handle);
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (SystemClipboard.Sequence != sequence || wrote && !SystemClipboard.OwnedBy(handle))
                throw new ClipboardChangedException();
            if (!focused()) throw new OperationCanceledException();
        }

        try
        {
            while (sent < pictures.Length)
            {
                if (sent > 0)
                {
                    // Acknowledge our preceding keypress, then require one
                    // uninterrupted second. Never reactivate a lost target.
                    focused = destination.TrackInput();
                    for (int i = 0; i < 25; ++i)
                    {
                        Check();
                        await destination.WaitBetweenChecks(token);
                    }
                }
                Check();
                pasteProgress = string.Format(Words.PastingNumber, sent + 1, pictures.Length);
                UpdateActivity();
                sequence = await worker.Run(() =>
                {
                    Check();
                    if (sent == 0 && !history.ImagesUnchanged(pictures))
                        throw new InvalidOperationException(Words.SelectImageAgain);
                    var picture = history.PictureForPaste(pictures[sent]);
                    return SystemClipboard.Write(handle, picture, sequence, cancelled: () =>
                        token.IsCancellationRequested || !focused() || wrote && !SystemClipboard.OwnedBy(handle));
                });
                wrote = true;
                Check();
                var outcome = sent == 0
                    ? await Handoff(destination, sequence, true, cancellation, ids, false)!
                    : await destination.Deliver(handle, sequence, true, token, direct: true, uninterrupted: focused);
                diagnostics.Delivery(outcome);
                if (outcome != PasteOutcome.Sent) break;
                ++sent;
            }
        }
        catch (OperationCanceledException)
        {
            diagnostics.Delivery(token.IsCancellationRequested ? PasteOutcome.Cancelled : PasteOutcome.FocusChanged);
        }
        catch (ClipboardChangedException) { diagnostics.Delivery(PasteOutcome.Stale); }
        catch (Exception error)
        {
            diagnostics.Delivery(PasteOutcome.SendFailed);
            if (!wrote) ShowFailure(error);
        }
        finally
        {
            handingOff = false;
            pasteProgress = null;
            writing = false;
            if (pending == cancellation) pending = null;
            UpdateActivity();
        }
        if (exiting) return sent;
        if (!wrote && !token.IsCancellationRequested && SystemClipboard.Sequence != sequence)
            Notice(Words.KeptClipboard);
        if (sent < pictures.Length && !token.IsCancellationRequested && wrote)
            Notice(string.Format(Words.SequenceStopped, sent, pictures.Length));
        if (!wrote) return sent;

        // Update order once for the actual prefix, never promote unsent
        // pictures or replace the user's new selection after a cancellation.
        RecordUse(sent != 0);
        if (sent == 0) return 0;
        int version = request;
        try
        {
            var current = await worker.Run(() =>
            {
                var used = pictures.Take(sent).ToArray();
                if (history.ImagesUnchanged(used)) history.Used(ids.Take(sent).ToArray());
                return history.Items;
            });
            if (exiting) return sent;
            ApplySnapshot(current, groups);
            if (IsVisible && Page.Content == null && version == request && !writing)
            {
                if (token.IsCancellationRequested) Refresh(SelectedId, resumeOffset: Scroller?.VerticalOffset);
                else Refresh(ids[0], ids, preferences.KeepOrder ? Scroller?.VerticalOffset : null);
                UpdateStatus();
            }
        }
        catch (Exception error) { ShowFailure(error); }
        return sent;
    }
}
