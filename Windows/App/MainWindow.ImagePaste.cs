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
    private bool CanPasteDocument => CanPastePictures || editorTarget?.Rich == true && CanPaste;
    private bool CanSend(Clip? clip) => clip?.Kind == Kind.Image ? CanPasteDocument : CanPaste;

    private void SetPreviewDestination(DetailPage page) =>
        page.SetDestination(CanSend(page.DisplayedRow?.Clip) ? TargetName : null, CanPastePictures);

    private void SetConfirmation()
    {
        string? destination = CanSend(Selected?.Clip) ? TargetName : null;
        bool word = destination != null && Multiple && WordTarget;
        ConfirmVerb.Text = destination == null ? Words.Copy : word ? Words.WordSeries : Words.PasteToPrefix + destination;
        ConfirmVerb.ToolTip = destination == null ? Words.CopyClipboard : word ? Words.WordSequenceHelp : ConfirmVerb.Text;
    }

    private void PastePicturesClicked(object sender, RoutedEventArgs e)
    {
        if (Selected is Row row && (Multiple || row.Clip.IsImageGroup)) Confirm(row);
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

    private bool WordTarget => CanPastePictures && target?.WordDocument == true;

    // A file-list or link conversion is one clipboard operation, except
    // per-link Markdown. Raw Explorer batches keep one CF_HDROP per record.
    internal static bool WordBatch(Clip[] selection, OutputFormat? format) => selection.Length > 1 &&
        (format == OutputFormat.Markdown ? selection.All(c => c.Kind == Kind.Link) :
        format == null && (selection.All(c => c.Kind == Kind.Files) ||
            selection.Any(c => c.Editable) && selection.All(c => c.Editable || c.Kind == Kind.Image)));

    internal Task<int> PasteWord(Clip[] selection, IWordPasteTarget destination, bool plain, OutputFormat? format)
    {
        if (!destination.WordDocument || !WordBatch(selection, format)) return Task.FromResult(0);
        return PasteSeries(selection, destination, destination, plain, format);
    }

    // Windows exposes one native bitmap at a time. Never stage files
    // or send paragraph breaks in a picture-only sequence.
    internal Task<int> PasteImages(Clip[] pictures, IPasteTarget destination) =>
        pictures.Any(c => c.Kind != Kind.Image) ? Task.FromResult(0) :
            PasteSeries(pictures, destination, null, false, null);

    private async Task<int> PasteSeries(Clip[] selection, IPasteTarget destination, IWordPasteTarget? word,
        bool plain, OutputFormat? format)
    {
        int total = selection.Sum(c => Math.Max(1, c.ImageCount));
        if (total > 10000) { Notice(word == null ? Words.ImageBatchLimit : Words.WordBatchLimit); return 0; }
        if (writing || exiting || Busy || !preferences.AutoPaste || total < 2 || !destination.CanStart(handle)) return 0;
        var ids = selection.Select(c => c.Id).ToArray();
        pending?.Cancel();
        using var cancellation = pending = new CancellationTokenSource();
        var token = cancellation.Token;
        uint sequence = SystemClipboard.Sequence;
        int sent = 0, row = 0, page = 0;
        bool wrote = false, missedBreak = false;
        writing = true;
        Func<bool> focused = () => destination.CanStart(handle);
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (SystemClipboard.Sequence != sequence || wrote && !SystemClipboard.OwnedBy(handle))
                throw new ClipboardChangedException();
            if (!focused() || word?.WordDocument == false) throw new OperationCanceledException();
        }

        try
        {
            while (sent < total)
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
                var item = selection[row];
                pasteProgress = string.Format(word == null ? Words.PastingNumber : Words.DocumentStep, sent + 1, total);
                UpdateActivity();
                sequence = await worker.Run(() =>
                {
                    Check();
                    if (sent == 0)
                    {
                        history.VerifySelection(selection, format);
                        if (format == OutputFormat.Markdown)
                            _ = history.ConvertSelection(ids, format.Value, token); // preflight the shared byte limit
                    }
                    bool Cancelled() => token.IsCancellationRequested || !focused() ||
                        word?.WordDocument == false || wrote && !SystemClipboard.OwnedBy(handle);
                    if (item.Kind != Kind.Image)
                    {
                        if (sent > 0) history.VerifySelection([item], format);
                        return SystemClipboard.WriteSelection(handle, history, [item.Id], sequence,
                            plain && item.Editable, false, Cancelled, token, format);
                    }
                    var picture = history.PictureForPaste(item).Frame(page);
                    return SystemClipboard.Write(handle, picture, sequence, cancelled: Cancelled);
                });
                wrote = true;
                Check();
                var outcome = sent == 0
                    ? await Handoff(destination, sequence, true, cancellation, ids, false)!
                    : await destination.Deliver(handle, sequence, true, token, direct: true, uninterrupted: focused);
                diagnostics.Delivery(outcome);
                if (outcome != PasteOutcome.Sent) break;
                ++sent;
                if (++page < Math.Max(1, item.ImageCount)) continue;
                ++row;
                page = 0;
                if (word == null) continue;

                // Count a pasted item even if the focus changes before its
                // paragraph. Keep image groups together with one final break.
                missedBreak = true;
                var result = await word.Paragraph(handle, sequence, token, destination.TrackInput());
                if (result != PasteOutcome.Sent)
                {
                    diagnostics.Delivery(result);
                    break;
                }
                missedBreak = false;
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
        if ((sent < total || missedBreak) && !token.IsCancellationRequested && wrote)
            Notice(string.Format(word == null ? Words.SequenceStopped :
                missedBreak ? Words.WordBreakStopped : Words.WordStopped, sent, total));
        if (!wrote) return sent;

        // Update order once for the actual prefix, never promote unsent
        // records or replace the user's new selection after a cancellation.
        RecordUse(sent != 0);
        if (sent == 0) return 0;
        int version = request;
        try
        {
            var current = await worker.Run(() =>
            {
                if (row > 0)
                {
                    var used = selection.Take(row).ToArray();
                    try { history.VerifySelection(used, format); }
                    catch (InvalidOperationException) { return history.Items; }
                    history.Used(ids.Take(row).ToArray());
                }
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
