using System;
using System.IO;
using System.Linq;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckMacSelections(string temp, string? output = null, string? returned = null)
    {
        string original = SwiftArchive(temp, "selections.ocarchive", "selection");
        var batch = MacArchive.Read(original);
        Check(batch.Entries.Length == 8 && batch.Skipped == 3 && batch.Repeated == 0 &&
            batch.TextFallbacks == 2 && batch.Groups.All(group => !group.Smart),
            $"Swift selection counts {batch.Entries.Length}/{batch.Skipped}/{batch.TextFallbacks} " +
            string.Join(", ", batch.Entries.Select(e => e.Item.Title + "/" + e.Item.Kind)));
        Verify(batch.Entries);
        string folder = Path.Combine(temp, "selections");
        using (var history = new History(folder))
        {
            var change = history.ImportPasteNow(batch);
            Check(change.Added == 8 && change.Merged == 0, "all mixed items committed");
        }
        using var reopened = new History(folder);
        Verify(reopened.Items.Select(reopened.GetFull).ToArray());
        string transfer = output ?? Path.Combine(temp, "selected-back.ocarchive");
        var plan = new MacArchive.ExportPlan(reopened.Groups, reopened.Items);
        Check(plan.Files == 2, "preview counts inert file references");
        plan.Save(transfer, false, reopened.GetFull);
        var after = MacArchive.Read(returned ?? transfer);
        Check(after.Entries.Length == 8 && after.Skipped == 0, "Windows export returns all converted items");
        Verify(after.Entries);
        var merged = reopened.ImportPasteNow(after);
        Check(merged.Added == 0 && merged.Merged == 8, "round trip does not duplicate mixed documents");

        static void Verify(Entry[] entries)
        {
            Entry Find(string title) => entries.Single(e => e.Item.Title == title);
            Check(Find("窄字符").Item.Text == "清晨的湖面 🌿" && Find("宽字符").Item.Text == "鸢尾 🌼",
                "plain UTI accepts UTF-8 and BOM-tagged UTF-16");
            const string path = "/Users/example/北岸 记事.txt";
            var file = Find("旧文件组").Item;
            Check(file.Text == path + "\r\n/Volumes/Photos/湖畔.png\r\n" + path && file.Paths.Length == 0 &&
                file.Kind == Kind.Text && file.Portable?.Primary == "public.file-url" &&
                new SmartRule(RuleField.Extension, "txt").Matches(file, DateTime.Now),
                "legacy file list retains duplicates and first extension without creating shell paths");
            var xml = Find("文件清单").Item;
            Check(xml.Text == "/tmp/蓝天 & 雨.md\r\n/tmp/Sample.pdf" &&
                PasteNowFields.Types(xml) == ("public.file-url", "public.text") &&
                new SmartRule(RuleField.Extension, "md").Matches(xml, DateTime.Now),
                "legacy XML names take precedence over a short fallback");
            var mixed = StyledText.ReadInline(Find("图文手记")).Symbols();
            Check(mixed.Count == 2 && mixed.Value.Text == "\uFFFC\r\n沿着堤岸\r\n\uFFFC" &&
                mixed.Value.Pieces.Any(p => p.Style.Bold && p.Text == "沿着") &&
                mixed.Images[0].Png.SequenceEqual(mixed.Images[1].Png), "image, formatted text, repeated image in order");
            var inline = StyledText.ReadInline(Find("嵌图长信"));
            Check(inline.Count == 1 && inline.Images[0].Alt == "薄雾" && inline.Images[0].Start == 2 &&
                inline.Value.Text == "日出薄雾湖边\r\n林中小路" &&
                inline.Value.Pieces.Any(p => p.Style.Italic && p.Text == "日出"), "inline picture, alternative label and styles");
            var rich = Find("文字优先");
            Check(rich.Item.Text == "日光\r\n轻风" && StyledText.ReadInline(rich).Count == 0 &&
                StyledText.Read(rich).Pieces.Any(p => p.Style.Bold && p.Text == "日光"),
                "a backup bitmap never replaces the preferred styled selection");
            Check(Find("多段正文").Item.Text == "秋日\r\n晨雾" && !Find("多段正文").Item.HasFormatting,
                "a text selection with secondary PNGs stays text");
            Check(entries.All(e => !e.Item.Text.Contains("not the payload") && !e.Item.Text.Contains("only a title") &&
                !e.Item.Text.Contains("Private")), "no excerpts, invalid lists or concealed objects");
        }
    }
}
