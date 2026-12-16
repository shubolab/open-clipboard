using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// UI thread only. Inputs are fixed categories and measurements. Never accept
// user-controlled strings, exception messages, process names or clipboard data.
internal sealed class DiagnosticLog
{
    internal enum Topic { Monitor, Interval, Capture, Shortcut, AutoPaste, Delivery, Restart }
    private readonly Dictionary<Topic, string> current = new();
    private readonly Queue<(long Id, string Text)> changes = new();
    private long serial;

    private static string Title(Topic key) => key switch
    {
        Topic.Monitor => "剪贴板监视",
        Topic.Interval => "定时检查",
        Topic.Capture => "最近收录检查",
        Topic.Shortcut => "历史快捷键",
        Topic.AutoPaste => "自动粘贴",
        Topic.Restart => "意外退出恢复",
        _ => "最近外部回贴"
    };

    internal void Settings(bool attached, bool paused, bool registered, bool preferred, bool automatic, ClipboardWatch? watch = null)
    {
        Update(Topic.Monitor, !attached ? "未连接" : paused ? "已暂停" :
            watch?.Registered == false ? "仅定时检查" : "系统通知");
        Update(Topic.Interval, !attached ? "未连接" : watch?.Effective switch
        {
            null or WatchMode.Notifications => "关闭",
            WatchMode.Adaptive => "自适应 · 0.2 / 0.4 秒",
            _ => ClipboardWatch.Label(watch.Effective) +
                (watch.Mode == WatchMode.Notifications ? " · 自动回退" : "")
        });
        Update(Topic.Shortcut, !attached || !registered ? "未注册" : preferred ? "已注册" : "备用组合");
        Update(Topic.AutoPaste, automatic ? "已开启" : "手动粘贴");
    }

    internal void Capture(bool success) => Update(Topic.Capture, success ? "检查完成" : "检查失败");

    internal void Restart(RestartStatus state) => Update(Topic.Restart, state switch
    {
        RestartStatus.Demo => "示例空间 · 停用",
        RestartStatus.Failed => "系统注册失败",
        RestartStatus.Ready => "已注册 · 由系统提示",
        RestartStatus.Temporary => "仅本次运行开启",
        RestartStatus.Suggest => "关闭 · 有恢复建议",
        _ => "关闭"
    });

    internal void Delivery(PasteOutcome result) => Update(Topic.Delivery, result switch
    {
        PasteOutcome.Sent => "按键已发送", PasteOutcome.Manual => "手动粘贴",
        PasteOutcome.Cancelled => "操作已取消", PasteOutcome.Stale => "目标或剪贴板已变化",
        PasteOutcome.FocusChanged => "焦点已改变", PasteOutcome.Timeout => "等待目标超时",
        PasteOutcome.SendFailed => "按键发送未完成", _ => "尚未尝试"
    });

    private void Update(Topic key, string value)
    {
        bool existed = current.TryGetValue(key, out string previous);
        if (previous == value) return;
        current[key] = value;
        if (!existed && key is not (Topic.Capture or Topic.Delivery)) return;
        if (changes.Count == 100) changes.Dequeue();
        string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        changes.Enqueue((++serial, time + "    " + Title(key) + "    " + value));
    }

    internal Snapshot Take()
    {
        var rows = new List<(string Name, string Value)>
        {
            ("Open Clipboard", typeof(App).Assembly.GetName().Version.ToString(3) +
                (Environment.Is64BitProcess ? "  ·  x64" : "  ·  x86")),
            ("Windows", Environment.OSVersion.Version.ToString()),
            ("工作集内存", (Environment.WorkingSet / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MiB")
        };
        foreach (var key in new[] { Topic.Monitor, Topic.Interval, Topic.Capture, Topic.Shortcut, Topic.AutoPaste, Topic.Delivery, Topic.Restart })
            rows.Add((Title(key), current.TryGetValue(key, out string result) ? result : "尚未尝试"));
        return new Snapshot(serial, rows.ToArray(), changes.Select(c => c.Text).Reverse().ToArray());
    }

    internal void ClearThrough(Snapshot snapshot)
    {
        while (changes.Count > 0 && changes.Peek().Id <= snapshot.Last) changes.Dequeue();
    }

    internal sealed class Snapshot(long last, (string Name, string Value)[] rows, string[] events)
    {
        internal long Last { get; } = last;
        internal IReadOnlyList<(string Name, string Value)> Rows { get; } = rows;
        internal IReadOnlyList<string> Events { get; } = events;
        internal string EventText { get; } = events.Length == 0 ? "本次运行尚无状态变化" : string.Join("\r\n", events);
        internal string Text => string.Join("\r\n", Rows.Select(r => r.Name + "\t" + r.Value)) +
            "\r\n\r\n最近状态变化\r\n" + EventText + "\r\n";

        internal byte[] Verified(string path)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(Text);
            var file = LocalFile.Read(path, bytes.Length, true, default);
            if (file.Size != bytes.Length || !file.Bytes.SequenceEqual(bytes))
                throw new System.IO.InvalidDataException("报告已更改，请重新导出。");
            // Share immutable report bytes. Never give another app a path
            // that could have been replaced between this check and its read.
            return bytes;
        }

        internal void Export(string path, bool replace)
        {
            byte[] data = new UTF8Encoding(false, true).GetBytes(Text);
            Exports.WriteFile(path, replace, file => file.Write(data, 0, data.Length));
        }
    }
}
