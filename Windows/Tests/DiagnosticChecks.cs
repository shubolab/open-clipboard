using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckDiagnostics(string path)
    {
        var fallback = new DiagnosticLog();
        fallback.Settings(true, false, true, true, true, new ClipboardWatch(false, 0));
        Check(fallback.Take().Text.Contains("仅定时检查") && fallback.Take().Text.Contains("0.5 秒 · 自动回退"),
            "diagnostic states when notifications could not be registered");
        var log = new DiagnosticLog();
        void Ready() => log.Settings(true, false, true, true, true);
        Ready();
        Ready();
        log.Restart(RestartStatus.Off);
        log.Memory(false);
        var empty = log.Take();
        Check(empty.Rows.Count == 11 && empty.Events.Count == 0 && empty.Text.Contains("系统通知") &&
            empty.Text.Contains("已注册") && empty.Text.Contains("尚未尝试"), "diagnostic baseline is not a user event");
        log.Settings(true, true, true, false, false);
        log.Capture(true);
        log.Capture(true);
        log.Delivery(PasteOutcome.FocusChanged);
        log.Delivery(PasteOutcome.FocusChanged);
        log.Restart(RestartStatus.Ready);
        log.Restart(RestartStatus.Ready);
        var displayed = log.Take();
        Check(displayed.Events.Count == 6 && displayed.Events[1].Contains("焦点已改变") &&
            displayed.Events[0].Contains("由系统提示") && displayed.Text.Contains("意外退出恢复") &&
            displayed.Text.Contains("备用组合") && displayed.Text.Contains("手动粘贴"),
            "suppress duplicate status and order most recent first");
        string text = displayed.Text;
        Check(!text.Contains("\\") && !text.Contains("Ctrl") && !text.Contains("Alt") && !text.Contains("http") &&
            displayed.Rows.All(row => !row.Value.Contains("\n") && !row.Value.Contains("\t")),
            "only fixed categories and numeric data");
        log.Delivery(PasteOutcome.Sent);
        string report = Path.Combine(path, "本机诊断.txt");
        displayed.Export(report, false);
        Check(File.ReadAllBytes(report).SequenceEqual(Encoding.UTF8.GetBytes(text)) && !text.Contains("按键已发送"),
            "saved report is exactly the snapshot, excluding changes during export");
        Fails<IOException>(() => displayed.Export(report, false), "honor destination collision");
        log.ClearThrough(displayed);
        var later = log.Take();
        Check(later.Events.Count == 1 && later.Events[0].Contains("按键已发送") && later.Text.Contains("备用组合"),
            "clear preserves current status and events not visible in snapshot");
        later.Export(report, true);
        Check(File.ReadAllText(report) == later.Text, "explicit replace");
        for (int i = 0; i < 110; ++i) log.Capture(i % 2 != 0);
        var recent = log.Take();
        Check(recent.Events.Count == 100 && recent.Events.All(item => item.Contains("收录检查")), "last 100 changes only");
        log.ClearThrough(later);
        Check(log.Take().Events.Count == 100, "old snapshot cannot delete more recent changes");
        log.ClearThrough(recent);
        log.Capture(true);
        Check(log.Take().Events.Count == 0 && new DiagnosticLog().Take().Events.Count == 0,
            "clearing retains deduplication and does not persist a log");
        log.Memory(true);
        log.Memory(true);
        log.Memory(false);
        var pressure = log.Take();
        Check(pressure.Events.Count == 2 && pressure.Events[0].Contains(Words.MemoryNormal) &&
            pressure.Events[1].Contains(Words.MemoryReduced), "one event per memory state and no duplicate warnings");
        log.Memory(null);
        Check(log.Take().Rows.Contains((Words.MemoryStatus, Words.MemoryUnknown)), "report unavailable resource notifications");
    }
}
