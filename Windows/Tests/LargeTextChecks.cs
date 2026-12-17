using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLargeClipboardText(IntPtr owner)
    {
        CheckSingleLargeText(owner);
        // Keep the individual strings inside both existing storage limits,
        // but fill the 32 MiB UTF-8 batch exactly, including separators.
        const int count = 22;
        int bytes = TextOutput.MaxBytes - 2 * (count - 1);
        using var history = History.Demo([]);
        var clips = Enumerable.Range(0, count).Select(i =>
        {
            string label = $"第{i:D2}段 🌿";
            int target = bytes / count + (i < bytes % count ? 1 : 0) - Encoding.UTF8.GetByteCount(label);
            return history.Add(Text(label + new string('湖', target / 3) + new string('.', target % 3)));
        }).ToArray();
        var oneMore = history.Add(Text(clips.Last().Text + "!"));
        var ids = clips.Select(c => c.Id).ToArray();
        var current = history.Items;
        Check(current.Length == count + 1 && clips.All(c => c.Text.Length < Clip.MaxText),
            "large transfer fixture inside individual and history bounds");
        Clipboard.SetText("外部剪贴板保持不变");
        uint before = SystemClipboard.Sequence;
        var tooLong = ids.Take(ids.Length - 1).Concat([oneMore.Id]).ToArray();
        foreach (bool plain in new[] { true, false })
            Fails<InvalidOperationException>(() => SystemClipboard.Write(owner, history.GetSelection(tooLong, plain), before, plain),
                "one UTF-8 byte over 32 MiB stops before replacing clipboard");
        Check(before == SystemClipboard.Sequence && Clipboard.GetText() == "外部剪贴板保持不变" &&
            history.Items.SequenceEqual(current), "overflow leaves ownership, contents and history unchanged");
        var full = history.GetSelection(ids, true);
        string text = full.Item.Text;
        Check(Encoding.UTF8.GetByteCount(text) == TextOutput.MaxBytes &&
            text.Split(["\r\n"], StringSplitOptions.None).SequenceEqual(clips.Select(c => c.Text)),
            "32 MiB uses actual UTF-8 byte length including CRLF and emoji");
        Fails<InvalidDataException>(() => full.Item.Serialize(), "transient selection cannot be persisted");
        SystemClipboard.Write(owner, full, before, true);
        Check(Clipboard.GetText() == text && history.Items.SequenceEqual(current),
            "entire 32 MiB round-trip through CF_UNICODETEXT without merging the library");
        var ignored = SystemClipboard.Read(SystemClipboard.Sequence, new(), IntPtr.Zero);
        Check(ignored.Entries.Length == 0 && ignored.Reason.Contains("文本过长"),
            "an external large batch still exceeds the single-clip capture limit");
        Clipboard.Clear();
    }

    private static void CheckSingleLargeText(IntPtr owner)
    {
        var prefs = new Preferences();
        string text = LongBody(Clip.MaxCapturedText);
        Clipboard.SetText(text);
        var read = SystemClipboard.Read(SystemClipboard.Sequence, prefs, IntPtr.Zero).Entries.Single();
        Check(read.Item.LongText && read.Item.Text == text, "read a full 12 MiB CF_UNICODETEXT record");
        using var store = History.Demo([]);
        var saved = store.Add(read);
        foreach (bool plain in new[] { false, true })
        {
            Clipboard.SetText("replace this");
            var output = store.GetSelection([saved.Id], plain);
            SystemClipboard.Write(owner, output, SystemClipboard.Sequence, plain);
            Check(Clipboard.GetText() == text && store.Items.Length == 1, "native full record paste, including final CRLF");
        }
        Clipboard.SetText(text + "x");
        var reject = SystemClipboard.Read(SystemClipboard.Sequence, prefs, IntPtr.Zero);
        Check(reject.Entries.Length == 0 && Clipboard.GetText() == text + "x", "no partial record over native cap");
        Clipboard.Clear();
    }
}
