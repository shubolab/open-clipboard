using System;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private sealed class PasteProbe(params PasteFocus[] sequence) : IPasteEvents
    {
        public bool IsCurrent { get; set; } = true;
        public PasteFocus Focus { get; set; } = sequence[0];
        public int Waits, Activations, Sends;
        public Action? OnCheck, OnWait;
        public bool Accept = true;
        public int Held;
        public bool Ready
        {
            get
            {
                OnCheck?.Invoke();
                return Waits >= Held;
            }
        }
        public void Activate() => Activations++;
        public bool Send() { Sends++; return Accept; }
        public Task Wait(CancellationToken token)
        {
            Waits++;
            if (Waits < sequence.Length) Focus = sequence[Waits];
            OnWait?.Invoke();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private static void CheckDelivery()
    {
        const PasteFocus none = PasteFocus.None, panel = PasteFocus.Panel;
        const PasteFocus dest = PasteFocus.Destination, other = PasteFocus.Other;
        static bool Run(PasteProbe events, bool auto = true, CancellationToken token = default) =>
            Result(events, auto, token) is PasteOutcome.Manual or PasteOutcome.Sent;
        static PasteOutcome Result(PasteProbe events, bool auto = true, CancellationToken token = default) =>
            PasteDelivery.Complete(events, auto, token).GetAwaiter().GetResult();
        Check(Result(new PasteProbe(dest)) == PasteOutcome.Sent && Result(new PasteProbe(dest), false) == PasteOutcome.Manual,
            "categorize only sent and manual completion as success");
        Check(Result(new PasteProbe(other)) == PasteOutcome.FocusChanged &&
            Result(new PasteProbe(dest) { IsCurrent = false }) == PasteOutcome.Stale, "distinguish stale data and changed focus");
        Check(Result(new PasteProbe(dest) { Accept = false }) == PasteOutcome.SendFailed &&
            Result(new PasteProbe(dest) { Held = 1000 }) == PasteOutcome.Timeout &&
            Result(new PasteProbe(dest), token: new CancellationToken(true)) == PasteOutcome.Cancelled,
            "separate input failure, timeouts and cancellation");
        var gap = new PasteProbe(none, panel, panel, none, dest);
        Check(Run(gap) && gap.Activations == 1 && gap.Sends == 1 && gap.Waits == 5,
            "one handoff across foreground gaps with one message turn for focus");
        var ready = new PasteProbe(dest);
        Check(Run(ready) && ready.Activations == 0 && ready.Sends == 1, "already focused");
        var manual = new PasteProbe(panel, dest);
        Check(Run(manual, false) && manual.Activations == 1 && manual.Sends == 0, "manual mode returns focus without sending");
        var moved = new PasteProbe(other);
        Check(!Run(moved) && moved.Activations == 0 && moved.Sends == 0, "never steal focus from a third app");
        var changed = new PasteProbe(panel, none, other, dest);
        Check(!Run(changed) && changed.Activations == 1 && changed.Sends == 0 && changed.Waits == 2,
            "stop on foreground change before destination is ready");
        var reopened = new PasteProbe(dest, panel);
        Check(!Run(reopened) && reopened.Activations == 0 && reopened.Sends == 0, "reopened panel cancels paste");
        var stale = new PasteProbe(panel, dest);
        stale.OnWait = () => stale.IsCurrent = false;
        Check(!Run(stale) && stale.Sends == 0, "clipboard replaced during handoff");
        var denied = new PasteProbe(panel, dest) { IsCurrent = false };
        Check(!Run(denied) && denied.Activations == 0 && denied.Sends == 0, "stale handle cannot reactivate");
        var late = new PasteProbe(dest);
        late.OnCheck = () => late.Focus = other;
        Check(!Run(late) && late.Sends == 0, "final foreground check");
        var replaced = new PasteProbe(dest);
        replaced.OnCheck = () => replaced.IsCurrent = false;
        Check(!Run(replaced) && replaced.Sends == 0, "final ownership check");
        var held = new PasteProbe(panel, dest) { Held = 7 };
        Check(Run(held) && held.Waits == 7 && held.Sends == 1, "wait for physical modifiers to be released");
        var blocked = new PasteProbe(dest) { Held = 1000 };
        Check(!Run(blocked) && blocked.Waits == 30 && blocked.Sends == 0, "wrong focus or held modifiers time out");
        var empty = new PasteProbe(none);
        Check(!Run(empty) && empty.Activations == 0 && empty.Sends == 0, "never guess an absent foreground");
        var cannot = new PasteProbe(panel);
        Check(!Run(cannot) && cannot.Activations == 1 && cannot.Sends == 0, "never retry focus activation");
        var rejected = new PasteProbe(dest) { Accept = false };
        Check(!Run(rejected) && rejected.Sends == 1, "failed input is not retried");
        using var cancellation = new CancellationTokenSource();
        var cancelled = new PasteProbe(panel, dest) { OnWait = cancellation.Cancel };
        Check(!Run(cancelled, token: cancellation.Token) && cancelled.Sends == 0, "cancellation in delay");
    }
}
