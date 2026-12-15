using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenClipboard.Platform;

internal enum PasteFocus { None, Panel, Destination, Other }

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
    internal static async Task<bool> Complete(IPasteEvents events, bool automatic, CancellationToken token)
    {
        bool requested = false, reached = false;
        try
        {
            for (int attempt = 0; attempt <= 30; attempt++)
            {
                if (token.IsCancellationRequested || !events.IsCurrent) return false;
                switch (events.Focus)
                {
                    case PasteFocus.Other:
                        return false;
                    case PasteFocus.Panel:
                        if (reached) return false;
                        if (!requested)
                        {
                            requested = true;
                            if (events.Focus != PasteFocus.Panel) return false;
                            events.Activate();
                        }
                        break;
                    case PasteFocus.Destination:
                        if (!automatic) return true;
                        // Give the destination a message turn to restore the active
                        // control. Recheck after testing key and control state.
                        if (reached && events.Ready)
                            return !token.IsCancellationRequested && events.IsCurrent &&
                                events.Focus == PasteFocus.Destination && events.Send();
                        reached = true;
                        break;
                }
                if (attempt < 30) await events.Wait(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return false;
    }
}
