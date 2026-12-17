using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenClipboard.Platform;

internal enum PasteOutcome { Unknown, Sent, Manual, Cancelled, Stale, FocusChanged, Timeout, SendFailed }
internal enum PasteFocus { None, Panel, Destination, Other }

// A series hands foreground to the destination just once. Later steps
// require uninterrupted focus and a fresh input stamp after each Ctrl+V.
internal interface IPasteTarget
{
    bool CanStart(IntPtr panel);
    Func<bool> TrackInput();
    Task WaitBetweenChecks(CancellationToken token);
    Task<PasteOutcome> Deliver(IntPtr panel, uint sequence, bool automatic, CancellationToken token,
        bool direct = false, Func<bool>? uninterrupted = null);
}

// Only the captured Word document pane can receive paragraph breaks.
// A browser or a generic text field must never receive an extra Enter.
internal interface IWordPasteTarget : IPasteTarget
{
    bool WordDocument { get; }
    Task<PasteOutcome> Paragraph(IntPtr panel, uint sequence, CancellationToken token, Func<bool> uninterrupted);
}

internal interface IPasteEvents
{
    bool IsCurrent { get; }
    PasteFocus Focus { get; }
    bool Ready { get; }
    void Activate();
    bool Send();
    Task Wait(CancellationToken token);
}

internal static class PasteDelivery
{
    // Request the handoff once, while we still own foreground activation.
    // A foreground gap during Hide is common. A third window is never a gap.
    internal static async Task<PasteOutcome> Complete(IPasteEvents events, bool automatic, CancellationToken token)
    {
        bool requested = false, reached = false;
        try
        {
            for (int attempt = 0; attempt <= 30; attempt++)
            {
                if (token.IsCancellationRequested) return PasteOutcome.Cancelled;
                if (!events.IsCurrent) return PasteOutcome.Stale;
                switch (events.Focus)
                {
                    case PasteFocus.Other:
                        return PasteOutcome.FocusChanged;
                    case PasteFocus.Panel:
                        if (reached) return PasteOutcome.FocusChanged;
                        if (!requested)
                        {
                            requested = true;
                            if (events.Focus != PasteFocus.Panel) return PasteOutcome.FocusChanged;
                            events.Activate();
                        }
                        break;
                    case PasteFocus.Destination:
                        if (!automatic) return PasteOutcome.Manual;
                        // Give the destination a message turn to restore the active
                        // control. Recheck after testing key and control state.
                        if (reached && events.Ready)
                        {
                            if (token.IsCancellationRequested) return PasteOutcome.Cancelled;
                            if (!events.IsCurrent) return PasteOutcome.Stale;
                            if (events.Focus != PasteFocus.Destination) return PasteOutcome.FocusChanged;
                            return events.Send() ? PasteOutcome.Sent : PasteOutcome.SendFailed;
                        }
                        reached = true;
                        break;
                }
                if (attempt < 30) await events.Wait(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return PasteOutcome.Cancelled; }
        return PasteOutcome.Timeout;
    }
}
