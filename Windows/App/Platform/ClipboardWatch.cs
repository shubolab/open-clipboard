using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Notifications and the optional timer share a single sequence cursor.
// This state machine runs only on the panel dispatcher. It never opens the clipboard.
internal sealed class ClipboardWatch(bool registered, uint baseline)
{
    private uint last = baseline;
    private int unchanged;
    private bool paused;
    internal bool Registered { get; } = registered;
    internal WatchMode Mode { get; private set; }
    internal WatchMode Effective => !Registered && Mode == WatchMode.Notifications ? WatchMode.HalfSecond : Mode;
    internal int Milliseconds => paused ? 0 : Effective switch
    {
        WatchMode.Adaptive => unchanged >= 25 ? 400 : 200,
        WatchMode.TenthSecond => 100,
        WatchMode.HalfSecond => 500,
        WatchMode.Second => 1000,
        _ => 0
    };

    internal static string Label(WatchMode mode) => mode switch
    {
        WatchMode.Adaptive => Words.Adaptive,
        WatchMode.TenthSecond => Words.TenthSecond,
        WatchMode.HalfSecond => Words.HalfSecond,
        WatchMode.Second => Words.OneSecond,
        _ => Words.NotificationsOnly
    };

    internal void Configure(WatchMode mode, bool stop, uint current)
    {
        if (Mode == mode && paused == stop) return;
        // Never import a copy made while paused, even if its notification
        // is still in the queue. Changing speed alone must not skip a copy.
        if (paused != stop) last = current;
        Mode = mode;
        paused = stop;
        unchanged = 0;
    }

    internal bool Observe(uint sequence, bool tick = false)
    {
        if (last == sequence)
        {
            if (tick && !paused && Effective == WatchMode.Adaptive && unchanged < 25) ++unchanged;
            return false;
        }
        last = sequence;
        unchanged = 0;
        return !paused;
    }
}
