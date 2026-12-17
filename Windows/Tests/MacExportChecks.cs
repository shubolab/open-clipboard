using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckMacExport(string temp, string? interoperabilityFile = null)
    {
        Directory.CreateDirectory(temp);
        var frames = Enumerable.Range(0, 100).Select(i =>
            new[] { ("public.utf8-plain-text", Encoding.UTF8.GetBytes("原文 " + i)) }).ToArray();
        var encoded = PropertyList.EncodeClipboard(frames, default);
        var decoded = PropertyList.ClipboardItems(encoded, default);
        Check(decoded.Length == 100 && decoded.Select((formats, i) => formats.Single().Value.SequenceEqual(frames[i][0].Item2))
            .All(same => same), "bplist roundtrip with wide references");
        RejectMac<OperationCanceledException>(() => PropertyList.EncodeClipboard(frames, new(true)), "plist writer cancellation");
        RejectMac<InvalidDataException>(() => PropertyList.EncodeClipboard([], default), "no empty payloads");
        string path = Path.Combine(temp, "跨平台 #100%25.ocarchive");
        var batch = MacArchive.Read(SwiftArchive(temp, "export-source.ocarchive", "stable"));
        using var history = new History(Path.Combine(temp, "export-db"));
        history.ImportPasteNow(batch);
        string longText = "Café ＡＢＣ " + new string('帆', 120000) + " 🪷 TailNeedle 海风尽头";
        var longClip = history.Add(new Entry(Clip.FromPlainText(longText, "notepad")));
        history.Rename(longClip.Id, "远航");
        history.Add(new Entry(Clip.FromFiles([@"C:\样本\只保留文字.txt"], "explorer")));
        history.Add(Entry.FromPdf(SamplePdf(), "reader", PdfData.Apple));
        history.Add(ImageGroup.Create([Pixels(),Pixels()], "camera"));
        history.SaveGroup(new ClipGroup("本地排除", [new SmartRule(RuleField.Excludes, "PRIVATE-RULE")]));
        history.SaveGroup(new ClipGroup("空后缀分段", [new SmartRule(RuleField.Extension, "a..b,tar.gz")]));
        history.SaveGroup(new ClipGroup("隐藏控制符", [new SmartRule(RuleField.Extension, "p\u200bdf")]));
        history.SaveGroup(new ClipGroup("日期选择", [
            new SmartRule(RuleField.Date, "本周"), new SmartRule(RuleField.Date, "2023-11-15"),
            new SmartRule(RuleField.PortableDate, "2023-11-15"), new SmartRule(RuleField.Body, "潮\"🌿"),
            new SmartRule(RuleField.FileSuffix, "docx")], true));
        history.SaveGroup(new ClipGroup("尾部查找", [new SmartRule(RuleField.HistorySearch, "TailNeedle")]));
        var plan = new MacArchive.ExportPlan(history.Groups, history.Items);
        Check(plan.LocalViews == 7 && plan.Groups == 10, "keep local defaults and include the four renamed Mac views");
        Check(plan.Count == 12 && plan.Skipped == 3 && plan.Hidden == 1 && plan.ImageSets == 1 && plan.Files == 2,
            "separate fallback, hidden and group counts");
        Check(!File.Exists(path), "planning creates no plaintext file");
        RejectMac<OperationCanceledException>(() => plan.Save(path, false, history.GetFull, new(true)), "cancel before write");
        RejectMac<InvalidDataException>(() => plan.Save(path + ".ocwin", false, history.GetFull), "never use a local backup suffix");
        var existing = Encoding.UTF8.GetBytes("PREVIOUS");
        File.WriteAllBytes(path, existing);
        File.WriteAllText(path + "-journal", "LIVE");
        RejectMac<InvalidDataException>(() => plan.Save(path, true, history.GetFull), "never replace an open database");
        Check(File.ReadAllBytes(path).SequenceEqual(existing) && File.ReadAllText(path + "-journal") == "LIVE",
            "preserve neighboring files");
        File.Delete(path + "-journal");
        RejectMac<IOException>(() => plan.Save(path, false, history.GetFull), "late destination collision");
        RejectMac<InvalidOperationException>(() => plan.Save(path, true, _ => throw new InvalidOperationException()), "attachment changed");
        using var cancel = new CancellationTokenSource();
        RejectMac<OperationCanceledException>(() => plan.Save(path, true, clip =>
        {
            cancel.Cancel();
            return history.GetFull(clip);
        }, cancel.Token), "cancel during export");
        Check(File.ReadAllBytes(path).SequenceEqual(existing) && !Directory.GetFiles(temp, ".open-clipboard-*").Any(),
            "leave previous destination intact and remove staging files");
        plan.Save(path, true, history.GetFull);
        if (interoperabilityFile != null) File.Copy(path, interoperabilityFile, false);
        CheckMacRoundTrip(path);
        using (var db = Database.OpenMac(path, default))
        {
            using var chunks = db.Prepare("SELECT text FROM clip_search_overflow ORDER BY part");
            bool tail = false;
            while (chunks.Read()) tail |= chunks.String(0, 262144).Contains("tailneedle");
            Check(tail, "search overflow includes the folded tail");
        }
        var group = history.Groups.Single(g => g.Name == "雾桥资料");
        var single = new MacArchive.ExportPlan(history.Groups, history.Items, group);
        single.Save(path, true, history.GetFull);
        var scoped = MacArchive.Read(path);
        Check(scoped.Entries.Length == 3 && scoped.Groups.Count(g => g.Key != MacArchive.HoldingKey) == 1 &&
            scoped.Groups.Any(g => g.Name == group.Name) && scoped.Entries.All(e => !e.Item.Text.Contains("TailNeedle")),
            "one group exports only its members and its name");
    }

    internal static void CheckMacRoundTrip(string path)
    {
        string longText = "Café ＡＢＣ " + new string('帆', 120000) + " 🪷 TailNeedle 海风尽头";
        var back = MacArchive.Read(path);
        Check(back.Entries.Length == 12 && back.Skipped == 0 && back.SkippedGroups == 0,
            $"reopen all supported entries {back.Entries.Length}, skipped {back.Skipped} + {back.SkippedGroups}");
        Check(back.Entries.Single(e => e.Item.Title == "远航").Item.Text == longText, "long text complete");
        Check(back.Entries.Count(e => e.Item.Hidden) == 1 && back.Entries.Count(e => e.Item.Pinned) == 2 &&
            back.Groups.Single(g => g.Name == "雾桥资料").Order.Length == 3, "manual positions and flags");
        Check(back.Entries.Any(e => e.Item.ImageCount == 2 && e.PictureBytes(1).Length > 0) &&
            back.Entries.Any(e => e.Pdf?.SequenceEqual(SamplePdf()) == true), "image groups and PDF");
        Check(back.Groups.All(g => g.Name is not ("本地排除" or "空后缀分段" or "隐藏控制符")) &&
            back.Groups.Single(g => g.Name == "日期选择").Rules.Length == 5,
            "only complete rules, preserving nested dates, quotes and emoji");
        Check(back.Entries.Single(e => e.Item.Text.EndsWith("只保留文字.txt")).Item.Kind == Kind.Text,
            "never construct a file drop across platforms");
        var ordered = back.Groups.Single(g => g.Name == "雾桥资料").Order
            .Select(id => back.Entries.Single(e => e.Item.Id == id).Item).ToArray();
        Check(ordered[0].Hidden && ordered[0].HasFormatting && ordered[0].Text == "春潮来信" &&
            ordered[1].Title == "雾桥手记" && ordered[2].Bookmarks.Single().Title == "Spring",
            "Swift re-export preserved titles, order and hidden format");
    }
}
