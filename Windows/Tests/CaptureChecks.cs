using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCapture(string path)
    {
        var options = new Preferences();
        Check(options.SplitFiles, "split files on new install");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"Files\":true,\"HotKey\":\"Ctrl + Alt + V\"}"));
        var legacy = (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(stream);
        legacy.Validate();
        Check(!legacy.SplitFiles && legacy.Rules.Length == 0, "upgrade preserves merged copies");

        var keyword = new Exclusion(ExclusionField.Text, Comparison.Contains, "Private", "不收录的关键词");
        var filename = new Exclusion(ExclusionField.FileName, Comparison.Glob, "*.key");
        var folder = new Exclusion(ExclusionField.Path, Comparison.StartsWith, @"D:\财务\");
        var html = new Exclusion(ExclusionField.Format, Comparison.Exact, "HTML Format");
        var app = new Exclusion(ExclusionField.Application, Comparison.Exact, "Notepad.exe");
        var code = Exclusion.Presets()[0];
        options.Rules = [keyword, filename, folder, html, app, code];
        options.Validate();
        var file = new MemoryStream();
        RuleArchive.Write(file, options.Rules);
        var json = Encoding.UTF8.GetString(file.ToArray());
        Check(json.Contains("dev.openclipboard.content-exclusions") && json.Contains("filenameGlob") &&
            json.Contains("regularExpression") && json.Contains("isEnabled"), "macOS rule envelope fields");
        Exclusion[] Read(string value) => RuleArchive.Read(new MemoryStream(Encoding.UTF8.GetBytes(value)));
        var imported = Read(json);
        Fails<InvalidDataException>(() => Read(json + "{}"), "reject appended rule document");
        Check(imported.Select(r => r.Id).SequenceEqual(options.Rules.Select(r => r.Id)) &&
            imported.Zip(options.Rules, (left, right) => left.SameAs(right)).All(ok => ok), "cross-platform rule round trip");
        const string common = """
        {"format":"dev.openclipboard.content-exclusions","version":1,
         "rules":[{"id":"C7632249-5BE2-42F5-B8E1-B51A9B166D86","isEnabled":false,"operation":"contains",
                   "field":"text","pattern":"内部","name":"内部资料","caseSensitive":true,"presetID":null}]}
        """;
        Check(Read(common).Single() is { Pattern: "内部", Enabled: false, CaseSensitive: true }, "macOS UUID and disabled state");
        Check(RuleArchive.Merge([keyword.Toggle()], imported).Length == imported.Length &&
            !RuleArchive.Merge([keyword.Toggle()], imported)[0].Enabled, "local switches survive rule merge");
        Fails<InvalidDataException>(() => Read(common.Replace("contains", "unknown")), "unknown operation");
        Fails<InvalidDataException>(() => Read(common.Replace("contains", "filenameGlob")), "glob only applies to filenames");
        Fails<InvalidDataException>(() => Read(common.Replace("\"version\":1", "\"version\":2")), "reject unknown formats");
        Fails<InvalidDataException>(() => Read("{}"), "reject missing rule properties");
        Fails<InvalidDataException>(() => Read(common + "junk"), "reject trailing garbage");
        Fails<InvalidDataException>(() => Read(new string(' ', 1048577)), "rule byte limit");
        var note = new CaptureInput("example", ["CF_UNICODETEXT"]) { Text = "One private line" };
        var block = note.Filter(options);
        Check(block.Match == keyword.Id && block.Entries.Length == 0 && !block.Outcome.Contains("private"), "case-insensitive block, no payload");
        Check(!new Exclusion(ExclusionField.Text, Comparison.Contains, "Private", sensitive: true).Matches(note, []),
            "case-sensitive text filter");
        Check(new CaptureInput("notePad", []) { Text = "one" }.Filter(options).Match == app.Id, "app process matching");
        Check(new CaptureInput("msedge", ["HTML Format"]) { Text = "one" }.Filter(options).Match == html.Id, "registered format name");
        Check(new CaptureInput("msedge", ["HTML Format"]) { Text = "private" }.Filter(options).Match == keyword.Id, "first hit only");
        Check(new CaptureInput("msedge", []) { Text = " 246810 " }.Filter(options).Match == code.Id, "numeric preset");
        Check(new CaptureInput("msedge", []) { Text = "2026-12" }.Filter(options).Entries.Length == 1, "presets are bounded");
        Check(new CaptureInput("msedge", ["PNG"]) { Bitmap = Pixels() }.Filter(options).Entries.Single().Item.Kind == Kind.Image,
            "other content unaffected");

        var paths = new CaptureInput("explorer", ["CF_HDROP"])
        {
            Paths = [@"D:\甲.txt", @"D:\财务\report.txt", @"D:\notes\乙.md", @"D:\notes\C.KEY", @"D:\甲.txt"]
        };
        var eligible = paths.Filter(options);
        Check(eligible.Skipped == 2 && eligible.Match == folder.Id &&
            eligible.Entries.Select(e => e.Item.Text).SequenceEqual([paths.Paths[0], paths.Paths[2]]),
            "skip blocked paths and duplicates in native order");
        options.SplitFiles = false;
        Check(paths.Filter(options).Entries.Length == 0 && paths.Filter(options).Match == filename.Id,
            "either prohibited file excludes the whole merged entry");
        options.SplitFiles = true;
        Fails<InvalidDataException>(() => new Exclusion(ExclusionField.Text, Comparison.Regex, "(").Validate(), "invalid regular expression");
        Fails<InvalidDataException>(() => new Exclusion(ExclusionField.Text, Comparison.Exact, new string('字', 342)).Validate(),
            "match length counts UTF8 bytes");
        Fails<InvalidDataException>(() => Exclusion.CheckAll([keyword, keyword]), "rule ids unique");
        Fails<InvalidDataException>(() => Exclusion.CheckAll(Enumerable.Repeat(keyword,129).ToArray()), "rule count bounded");
        var excel = new CaptureInput("excel", ["HTML Format"])
            { Text = "sheet", Html = FormattedHtml(new string('a', 110000)) };
        Check(!excel.Filter(new()).Entries.Single().Item.HasFormatting &&
            excel.Filter(new() { KeepLargeExcel = true }).Entries.Single().Item.HasFormatting, "compact oversized Excel HTML only by default");
        var large = new CaptureInput("writer", ["HTML Format"]) { Text = new string('x', Clip.MaxText), Html = excel.Html };
        Check(large.Filter(new() { ItemMiB = 1 }).Entries.Length == 0 && large.Filter(new() { ItemMiB = 0 }).Entries.Length == 1,
            "cap includes attachments and can be disabled");

        using (var history = new History(path))
        {
            history.Save(options);
            history.Accept(block, countHit: false);
            Check(history.Usage.Hits.Length == 0, "test or manual read does not increase counts");
            history.Accept(block);
            Check(history.Items.Length == 0 && history.Usage.Hits.Single().Count == 1, "rejected copy adds only one hit");
            var group = new ClipGroup("临时文件组");
            history.SaveGroup(group);
            var accepted = history.Accept(eligible, group.Key);
            Check(accepted.Length == 2 && history.Items.SequenceEqual(accepted) && accepted.All(c => c.Groups.Contains(group.Key)),
                "transactional group insert keeps original order");
            history.Accept(eligible, "Pinned");
            Check(history.Items.Length == 2 && history.Items.All(c => c.Pinned && c.Groups.Contains(group.Key)) &&
                history.Usage.Added == 2 && history.Usage.Hits.Single(h => h.Id == folder.Id).Count == 2,
                "repeated files retain ids, memberships and once-per-copy counters");
            options.Limit = 100;
            history.Save(options);
            var batch = new CaptureInput("explorer", []) { Paths = Enumerable.Range(0,101).Select(i => @"X:\"+i).ToArray() }.Filter(options);
            Fails<InvalidOperationException>(() => history.Accept(batch), "atomic failure above history limit");
            Check(history.Items.Length == 2 && history.Usage.Added == 2, "no partial files or counter change on failure");
        }
        using (var history = new History(path))
        {
            Check(history.Items.Length == 2 && history.Settings.Rules.Length == 6 && history.Usage.Hits.Length == 2,
                "rules and totals persisted without rejected entries");
            options.Rules = [keyword.Toggle()];
            history.Save(options);
            Check(history.Usage.Hits.Single().Id == keyword.Id && note.Filter(options).Entries.Length == 1, "disable keeps hits, delete forgets");
            history.Reset();
            Check(history.Usage.Hits.Length == 0 && history.Settings.Rules.Length == 1, "reset retains rules but clears hits");
        }
    }
}
