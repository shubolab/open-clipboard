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
    internal enum Topic { Monitor, Interval, Capture, Shortcut, AutoPaste, Delivery, Restart, Memory }
    private readonly Dictionary<Topic, string> current = new();
    private readonly Queue<(long Id, string Text)> changes = new();
    private long serial;

    private static string Title(Topic key) => key switch
    {
        Topic.Monitor => Words.Monitor,
        Topic.Interval => Words.Polling,
        Topic.Capture => Words.LastCapture,
        Topic.Shortcut => Words.HistoryHotkey,
        Topic.AutoPaste => Words.AutoPaste,
        Topic.Restart => Words.RestartStatus,
        Topic.Memory => Words.MemoryStatus,
        _ => Words.LastPaste
    };

    internal void Settings(bool attached, bool paused, bool registered, bool preferred, bool automatic, ClipboardWatch? watch = null)
    {
        Update(Topic.Monitor, !attached ? Words.NotConnected : paused ? Words.PausedShort :
            watch?.Registered == false ? Words.PollingOnly : Words.Notifications);
        Update(Topic.Interval, !attached ? Words.NotConnected : watch?.Effective switch
        {
            null or WatchMode.Notifications => Words.Off,
            WatchMode.Adaptive => Words.PollAdaptive,
            _ => ClipboardWatch.Label(watch.Effective) +
                (watch.Mode == WatchMode.Notifications ? Words.Fallback : "")
        });
        Update(Topic.Shortcut, !attached || !registered ? Words.NotRegistered : preferred ? Words.Registered : Words.BackupShortcut);
        Update(Topic.AutoPaste, automatic ? Words.Enabled : Words.ManualPaste);
    }

    internal void Capture(bool success) => Update(Topic.Capture, success ? Words.CheckComplete : Words.CheckFailed);

    internal void Memory(bool? conserving) => Update(Topic.Memory, conserving switch
    {
        true => Words.MemoryReduced, false => Words.MemoryNormal, null => Words.MemoryUnknown
    });

    internal void Restart(RestartStatus state) => Update(Topic.Restart, state switch
    {
        RestartStatus.Demo => Words.DemoOff,
        RestartStatus.Failed => Words.FailedRegister,
        RestartStatus.Ready => Words.RegisteredPrompt,
        RestartStatus.Temporary => Words.ThisRunOnly,
        RestartStatus.Suggest => Words.OffSuggestion,
        _ => Words.Off
    });

    internal void Delivery(PasteOutcome result) => Update(Topic.Delivery, result switch
    {
        PasteOutcome.Sent => Words.InputSent, PasteOutcome.Manual => Words.ManualPaste,
        PasteOutcome.Cancelled => Words.ActionCanceled, PasteOutcome.Stale => Words.TargetChanged,
        PasteOutcome.FocusChanged => Words.FocusChanged, PasteOutcome.Timeout => Words.TargetTimeout,
        PasteOutcome.SendFailed => Words.InputPartial, _ => Words.NeverTried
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
            (Words.WorkingSet, (Environment.WorkingSet / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MiB")
        };
        foreach (var key in new[] { Topic.Monitor, Topic.Interval, Topic.Capture, Topic.Shortcut, Topic.AutoPaste, Topic.Delivery, Topic.Restart, Topic.Memory })
            rows.Add((Title(key), current.TryGetValue(key, out string result) ? result : Words.NeverTried));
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
        internal string EventText { get; } = events.Length == 0 ? Words.NoStatusChanges : string.Join("\r\n", events);
        internal string Text => string.Join("\r\n", Rows.Select(r => r.Name + "\t" + r.Value)) +
            Words.ChangesHeader + EventText + "\r\n";

        internal byte[] Verified(string path)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(Text);
            var file = LocalFile.Read(path, bytes.Length, true, default);
            if (file.Size != bytes.Length || !file.Bytes.SequenceEqual(bytes))
                throw new System.IO.InvalidDataException(Words.ChangedReport);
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
