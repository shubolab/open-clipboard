using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckMacSelections(string temp, string? output = null, string? returned = null)
    {
        CheckMigrationRetention();
        CheckLegacyFileNames();
        string original = SwiftArchive(temp, "selections.ocarchive", "selection");
        var batch = MacArchive.Read(original);
        Check(batch.Entries.Length == 8 && batch.Skipped == 3 && batch.PrivateSkipped == 1 && batch.Unsupported == 2 && batch.Repeated == 0 &&
            batch.TextFallbacks == 2 && batch.Groups.All(group => !group.Smart),
            $"Swift selection counts {batch.Entries.Length}/{batch.Skipped}/{batch.TextFallbacks} " +
            string.Join(", ", batch.Entries.Select(e => e.Item.Title + "/" + e.Item.Kind)));
        Verify(batch.Entries);
        string folder = Path.Combine(temp, "selections");
        using (var history = new History(folder))
        {
            Check(History.EstimateImport([], batch.Entries, history.Settings.Cutoff(DateTime.UtcNow)) == (0, 8, 0),
                "default local cleanup will hide eight old imports in groups, not remove them");
            var change = history.ImportPasteNow(batch);
            Check(change.Added == 8 && change.Merged == 0, "all mixed items committed");
        }
        using var reopened = new History(folder);
        Check(reopened.Items.All(c => c.Hidden && c.Protected), "actual cleanup agrees with the preview");
        Check(History.EstimateImport(reopened.Items, batch.Entries, reopened.Settings.Cutoff(DateTime.UtcNow)) == (8, 8, 0),
            "merging a visible old copy brings it back until the next cleanup");
        Verify(reopened.Items.Select(reopened.GetFull).ToArray());
        var mixedEntry = batch.Entries.Single(e => e.Item.Title == "图文手记");
        Check(mixedEntry.Item.Text == "[2 × 1 px]\r\n沿着堤岸\r\n[2 × 1 px]", "stable dimension labels for unlabeled images");
        var language = Words.IsChinese ? UiLanguage.Chinese : UiLanguage.English;
        try
        {
            Words.Configure(Words.IsChinese ? UiLanguage.English : UiLanguage.Chinese);
            var switched = MacArchive.Read(original);
            var estimate = History.EstimateImport(reopened.Items, switched.Entries, DateTime.MinValue);
            var other = switched.Entries.Single(e => e.Item.Title == "图文手记").Item;
            Check(estimate.Merged == 8, $"switching languages merged {estimate.Merged} of 8. " +
                $"Mixed selection plain text: {other.Text}");
            Check(reopened.ImportPasteNow(switched).Added == 0, "language switch never duplicates a mixed clip");
            var content = StyledText.ReadInline(mixedEntry).Symbols();
            var oldDocument = new InlineDocument(content.Value, content.Images.Select(p =>
                new InlinePicture(p.Start, p.Length, "", p.Png, p.Width, p.Height)).ToArray());
            foreach (var previous in new[] { UiLanguage.Chinese, UiLanguage.English })
            {
                Words.Configure(previous);
                var old = oldDocument.Encode("Notes");
                Check(old.Item.Text.StartsWith(Words.IsChinese ? "[图片 2" : "[Image 2"), "simulate 0.86 fallback");
                Words.Configure(previous == UiLanguage.Chinese ? UiLanguage.English : UiLanguage.Chinese);
                var again = MacArchive.Read(original, local: [old.Item]);
                var retained = again.Entries.Single(e => e.Item.Title == "图文手记");
                Check(retained.Item.Digest == old.Item.Digest && retained.Attachment!.SequenceEqual(old.Attachment!),
                    "preserve exact bytes of the prior localized selection");
                var different = Entry.FromText(old.Item.Text, "Notes", TextFormats.Html(Encoding.UTF8.GetBytes("unrelated")), null);
                var collision = MacArchive.Read(original, local: [different.Item]);
                Check(different.Item.HasFormatting && collision.Entries.Single(e =>
                    e.Item.Title == "图文手记").Item.Digest == mixedEntry.Item.Digest, "same plain text cannot force a legacy match");
            }
        }
        finally { Words.Configure(language); }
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

    private static void CheckLegacyFileNames()
    {
        byte[] Xml(string values) => Encoding.UTF8.GetBytes("<plist version=\"1.0\"><array>" + values + "</array></plist>");
        const string path = "<string>/tmp/Archive.png</string>";
        Check(PropertyList.FileListText(Xml(path + path)) == "/tmp/Archive.png\r\n/tmp/Archive.png",
            "duplicate legacy names are not deduplicated");
        foreach (var suffix in new[] { "<string></string>", "<integer>3</integer>", "<string>name</string>",
            "<array/>", "<string>/tmp/lines\n/other</string>", "<string>https://example.org</string>",
            string.Concat(Enumerable.Repeat(path, 1023)) })
            Check(PropertyList.FileListText(Xml(path + suffix)) == null, "legacy list refuses partial results");
        Check(PropertyList.FileListText(Xml("<string>/" + new string('x', PropertyList.Limit) + "</string>")) == null,
            "legacy file property list is bounded");
        RejectMac<OperationCanceledException>(() => PropertyList.FileListText(Xml(path), new(true)), "cancel legacy list");
        var payload = new System.Collections.Generic.Dictionary<string, byte[]>
        {
            [PropertyList.FileNames] = Xml(path),
            ["public.file-url"] = Encoding.UTF8.GetBytes("file:///tmp/Book.pdf"),
            ["public.plain-text"] = Encoding.UTF8.GetBytes("only a title")
        };
        var item = PasteNow.ConvertFormats(payload, "public.file-url", null, "Finder", new(), default, out bool fallback);
        Check(fallback && item?.Item.Text == "file:///tmp/Book.pdf" && item.Item.Paths.Length == 0,
            "modern file URL takes priority over legacy list and title");
        Check(PasteNow.ReadPlain(new() { ["public.plain-text"] = [0xfe,0xff,0,65] }) == "A" &&
            PasteNow.ReadPlain(new() { ["public.plain-text"] = [0xfe,0xff,0] }) == null &&
            PasteNow.ReadPlain(new() { ["public.plain-text"] = [65,0,66] }) == null, "text BOM and invalid encodings");
    }

    private static void CheckMigrationRetention()
    {
        var cutoff = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
        Clip Old(int index) => Text("Migration " + index).Item.With(time: cutoff.AddTicks(-1));
        Clip[] local = [Old(1).With(time: cutoff), Old(2).With(pinned: true), Old(3).With(groups: ["Local"]),
            Old(4).With(hidden: true, groups: ["Local"]), Old(5)];
        Entry[] source = [new(Old(1)), new(Old(2)), new(Old(3)), new(Old(4).With(hidden: true, groups: ["Remote"])),
            new(Old(5).With(pinned: true)), new(Old(6)), new(Old(7).With(groups: ["Remote"])), new(Old(8).With(time: cutoff))];
        Check(History.EstimateImport(local, source, cutoff) == (5, 2, 1),
            "newer local date, pins on either side, hidden in both and exact cutoff are exempt");
        Check(History.EstimateImport(local, source, DateTime.MinValue) == (5, 0, 0), "no age limit");
    }
}
