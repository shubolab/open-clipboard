using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSmartSubjects(string path)
    {
        static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        static PasteNow.Incoming With(string predicate, int mode = 1, string extra = "")
        {
            string filter = "{\"ruleName\":\"筛选\",\"composeType\":" + mode + ",\"predicateTypes\":[" + predicate + "]" + extra + "}";
            string example = MacExample().Replace("e30=", Encode(filter))
                .Replace("\"baseUniformType\":\"public.file-url\",", "\"baseUniformType\":\"public.file-url\",\"secondaryUniformType\":\"org.Test.Text\",\"text\":\"/Users/小林/notes.TaR.ＧＺ\",");
            return PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(example)));
        }
        var data = With("""{"fileExtension":"  *.*TaR.Gz  "},{"uniformType":"org.Test.Text"},{"containText":"小林"}""");
        var group = data.Groups.Single(g => g.Smart);
        var imported = data.Entries.Single(e => e.Item.Text.StartsWith("file://")).Item;
        var now = new DateTime(2026, 12, 16, 11, 40, 20, DateTimeKind.Local);
        bool Match(RuleField field, string value, Clip clip) => new SmartRule(field, value).Matches(clip, now);
        Check(group.Rules[0].Value == "tar.gz" && group.Matches(imported, now) &&
            !group.Matches(Clip.FromText(imported.Text, "PasteNow"), now), "native compound suffix subject with literal dot, width and case");
        Check(imported.Kind == Kind.Text && !Match(RuleField.Extension, "tar.gz", imported) &&
            !Match(RuleField.UniformType, "org.test.text", imported) && !Match(RuleField.UniformType, "public.url", imported) &&
            Match(RuleField.UniformType, "public.file-url", imported), "exact declared types and inert path fallback");
        Check(!Match(RuleField.FileSuffix, "gz", Clip.FromText("/Users/小林/notes.tar.gz", "notepad")),
            "a path-looking text is not a file URL");
        Check(!Match(RuleField.FileSuffix, "gz", Clip.FromFiles([@"C:\work\log.gz.bak", @"C:\work\notes.gz"], "explorer")) &&
            Match(RuleField.Extension, "gz", Clip.FromFiles([@"C:\work\log.gz.bak", @"C:\work\notes.gz"], "explorer")),
            "only first-path suffix, no substring or second-file approximation");
        var native = Clip.FromFiles([@"C:\work\包装.tar.GZ", @"C:\work\notes.pdf"], "explorer");
        Check(Match(RuleField.FileSuffix, "*.tar.gz", native) && Match(RuleField.Body, "包装", native) &&
            !Match(RuleField.Body, "notes", native), "first path for a native file set");
        var excerpt = data.Entries.Single(e => e.Item.Title == "备忘").Item;
        Check(Match(RuleField.Body, "short ", excerpt) && !Match(RuleField.Body, " short", excerpt) &&
            !Match(RuleField.Body, "设计", excerpt) && Match(RuleField.Contains, "设计", excerpt),
            "portable literals preserve spaces and the imported field, regular text searches the visible row");
        var either = With("""{"uniformType":"public.image"},{"uniformType":"public.url"}""", 0).Groups.Single(g => g.Smart);
        Check(either.Any && data.Entries.Count(e => either.Matches(e.Item, now)) == 2, "OR applies to the two exact primary values");
        foreach (string predicate in new[] { """{"uniformType":"public.text "}""", """{"uniformType":"a b"}""",
            """{"fileExtension":null}""", """{"fileExtension":".* * "}""", """{"fileExtension":1}""",
            """{"fileExtension":"txt","uniformType":"x"}""", """{"unknown":"x"}""",
            """{"containText":"a\u0000b"}""", "{\"uniformType\":\"" + new string('a', 513) + "\"}",
            "{\"fileExtension\":\"" + new string('字', 342) + "\"}", "{\"containText\":\"" + new string('字', 1366) + "\"}" })
        {
            var failed = With("""{"uniformType":"public.text"},""" + predicate);
            Check(failed.SkippedGroups == 1 && failed.Groups.All(g => !g.Smart), "drop the entire malformed filter");
        }
        Check(With("""{"uniformType":"public.text"}""", extra: ",\"composeType\":0").SkippedGroups == 1,
            "ambiguous portable composition");
        var longLiteral = " " + new string('a', 4094) + " ";
        Check(With("{\"containText\":\"" + longLiteral + "\"}").Groups.Single(g => g.Smart).Rules[0].Value == longLiteral,
            "4096-byte native literal keeps outer whitespace");
        var yesterday = new SmartRule(RuleField.PortableDate, "昨天");
        var midnight = now.Date.ToUniversalTime();
        Clip At(DateTime date) => Clip.FromText("t", "notepad").With(time: date);
        Check(yesterday.Matches(At(midnight), now) && yesterday.Matches(At(midnight.AddDays(-1)), now) &&
            !yesterday.Matches(At(midnight.AddTicks(1)), now) && !yesterday.Matches(At(midnight.AddDays(-1).AddTicks(-1)), now),
            "PasteNow midnight is inclusive, within 24 hours");
        Check(!Match(RuleField.Date, "昨天", At(midnight)) &&
            Match(RuleField.PortableDate, "2026-12-15", At(midnight)) && !Match(RuleField.Date, "2026-12-15", At(midnight)),
            "keep Windows calendar filters independent");
        Check(Match(RuleField.PortableDate, "本周", At(midnight.AddDays(-2))) && !Match(RuleField.PortableDate, "本周", At(midnight.AddDays(-3))) &&
            Match(RuleField.PortableDate, "今天", At(midnight.AddDays(1))), "ISO week and only lower bound for portable today");
        var edge = now.ToUniversalTime().AddDays(-7);
        Check(Match(RuleField.PastDays, "7", At(edge)) && !Match(RuleField.PastDays, "7", At(edge.AddTicks(-1))) &&
            Match(RuleField.PastDays, "0", At(now.ToUniversalTime())) && !Match(RuleField.PastDays, "0", At(now.ToUniversalTime().AddSeconds(-1))),
            "past days use elapsed UTC time, including the exact threshold");
        foreach (string value in new[] { "1.5", "365001", "-2", "+2", "1e3" })
            Fails<InvalidDataException>(() => new SmartRule(RuleField.PastDays, value).Validate(), "require a bounded number of days");
        var words = Clip.FromText("ｃａｆé 奶茶", "notepad").With(title: "行程");
        foreach (string query in new[] { "cafe　记事本", "notepad 奶茶 行程", "cafe 武汉", "Café 行程 链接" })
            Check(Match(RuleField.HistorySearch, query, words) == Results.Matches(words, Results.Terms(query)), "same as search box");
        Check(Match(RuleField.HistorySearch, "记事本 cafe 行程", words) && !Match(RuleField.HistorySearch, "记事本 cafe 广州", words),
            "history search AND across source, content and title");

        using var local = new History(path);
        local.ImportPasteNow(data);
        local.SaveGroup(new ClipGroup("筛选长词", [new(RuleField.Body, longLiteral)]));
        local.SaveGroup(new ClipGroup("仅本机", [new(RuleField.PastDays, "14"), new(RuleField.HistorySearch, "记事本 cafe")]));
        using var ms = new MemoryStream();
        local.WriteArchive(ms);
        ms.Position = 0;
        var archive = ArchiveFile.Read(ms);
        Check(archive.Groups.Single(g => g.Name == "筛选长词").Rules[0].Value == longLiteral &&
            archive.Groups.Single(g => g.Name == "仅本机").Rules[1].Field == RuleField.HistorySearch, "restore new predicates from local archive");
        using var transfer = new MemoryStream();
        PasteNow.Export(local.Groups, local.Items, null, c => local.Get(c.Id)).Write(transfer);
        transfer.Position = 0;
        var again = PasteNow.Read(transfer);
        var restored = again.Groups.Single(g => g.Name == group.Name);
        var original = again.Entries.Single(e => e.Item.Text == imported.Text).Item;
        Check(restored.Matches(original, now) && original.Kind == Kind.Text &&
            restored.Rules.Select(r => (r.Field, r.Value)).SequenceEqual(group.Rules.Select(r => (r.Field, r.Value))),
            "portable round trip keeps file semantics and data-only references");
        Check(again.Groups.All(g => g.Name != "仅本机") && again.Groups.Single(g => g.Name == "筛选长词").Rules[0].Value == longLiteral,
            "local-only predicates never broaden a portable list");
    }
}
