using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Independently assembled in the format of PasteNowExclusions.swift.
    private static string PortableFixture(bool library = true)
    {
        const string example = """
            "excludeRules":[
                {"appBundleID":"com.google.Chrome","enabled":false},
                {"appBundleID":"com.microsoft.Excel","enabled":true},
                {"appBundleID":"com.example.unmapped","enabled":true}],
            "contentExcludeRules":[
                {"kind":"textContains","pattern":"内部案例","enabled":true,"isCaseSensitive":true,
                 "name":"内部资料","id":"10111213-1415-4617-8819-202122232425","presetID":"sample"},
                {"kind":"textContains","pattern":"内部案例","enabled":false,"isCaseSensitive":true},
                {"kind":"fileNamePattern","pattern":"*.key","enabled":false,"isCaseSensitive":false},
                {"kind":"pasteboardType","pattern":"unknown","enabled":true,"isCaseSensitive":true},
                {"kind":"filePathPrefix","pattern":"~/Private","enabled":true,"isCaseSensitive":false},
                {"kind":"textRegex","pattern":"[","enabled":true,"isCaseSensitive":false},
                {"kind":"textContains","pattern":"bad","enabled":"true","isCaseSensitive":false},
                {"kind":"unsupported","pattern":"bad","enabled":true,"isCaseSensitive":false}]
            """;
        return library ? MacExample().Replace("""
            "excludeRules":[{"enabled":true}],"contentExcludeRules":[]
            """, example) : """{"items":[],"lists":[],"applications":[],""" + example + "}";
    }

    private static PasteNow.Incoming ReadPortable(string text) =>
        PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static void CheckPortableRules(string path)
    {
        static string Json(PasteNow.Outgoing data, bool rules = false)
        {
            using var buffer = new MemoryStream();
            data.Write(buffer, includeRules: rules);
            Check(buffer.Length == (rules ? data.BytesWithRules : data.Bytes), "the displayed JSON size is exact");
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
        var batch = ReadPortable(PortableFixture());
        var only = ReadPortable(PortableFixture(false));
        var mixed = ReadPortable(PortableFixture().Replace("\"contentExcludeRules\":[", "\"contentExcludeRules\":[false,42,null,"));
        Check(mixed.PortableRules.Length == 6 && mixed.Exclusions == 14 && mixed.Entries.Length == 6,
            "invalid scalar entries do not prevent valid history and rules from migrating");
        var malformed = ReadPortable(MacExample().Replace("\"contentExcludeRules\":[]", "\"contentExcludeRules\":{\"invalid\":true}"));
        Check(malformed.Entries.Length == 6 && malformed.Exclusions == 2, "malformed optional family counts as one omission");
        Fails<InvalidDataException>(() => ReadPortable(MacExample().Replace("[{\"enabled\":true}]", "{}")),
            "required application rule array cannot be an object");
        const string repeatedApp = """{"appBundleID":"com.microsoft.Excel","enabled":true}""";
        var excess = ReadPortable("""{"items":[],"applications":[],"lists":[],"excludeRules":[null,""" +
            string.Join(",", Enumerable.Repeat(repeatedApp, 513)) + "]}");
        Check(excess.PortableRules.Length == 511 && excess.Exclusions == 514, "limit 512 independent of invalid positions");
        Check(batch.HasLibrary && !only.HasLibrary && batch.Entries.Length == 6 && batch.Exclusions == 11 &&
            only.PortableRules.Length == 6, "accept mixed and rules-only files, skip malformed and unknown rows");
        using (var h = new History(path))
        {
            var plan = PasteNow.ReviewImport(batch, h.Settings);
            Check(plan.Skipped == 5 && plan.Duplicates == 1 && plan.Included.Length == 5 && plan.Overflow == 0 &&
                plan.Total == 11, "partition the report without dropping counts");
            Check(plan.Included[0] is { Field: ExclusionField.Application, Pattern: "chrome", Enabled: false } &&
                plan.Included[1].Pattern == "EXCEL" && plan.Included[2].CaseSensitive && plan.Included[2].Enabled,
                "map known bundles only and retain flags");
            Fails<InvalidOperationException>(() => h.ImportPasteNow(only), "rules only requires opt-in");
            Fails<InvalidOperationException>(() => h.ImportPasteNow(only, rules: plan), "review must be for this batch");
            Fails<OperationCanceledException>(() => h.ImportPasteNow(batch, new CancellationToken(true), plan), "cancel changes together");
            Check(h.Settings.Rules.Length == 0 && h.Items.Length == 0, "cancel left no records or rules");
            var stale = h.Settings.Clone();
            stale.Exclusions = "Excel.exe";
            h.Save(stale);
            Fails<InvalidOperationException>(() => h.ImportPasteNow(batch, rules: plan), "detect changed exclusion list");
            plan = PasteNow.ReviewImport(batch, h.Settings);
            Check(plan.Included.Length == 4 && plan.Duplicates == 2, "blocked process is already excluded");
            var valid = batch.Groups;
            batch.Groups = [.. valid, new ClipGroup("冲突", key: "Text")];
            Fails<InvalidDataException>(() => h.ImportPasteNow(batch, rules: plan), "failed group merge rolls back preferences and history");
            batch.Groups = valid;
            Check(h.Settings.Rules.Length == 0 && h.Items.Length == 0, "failed import keeps memory consistent");
        }
        using (var h = new History(path))
        {
            Check(h.Items.Length == 0 && h.Settings.Rules.Length == 0 && h.Settings.Exclusions == "Excel.exe",
                "failed import keeps disk consistent after reopen");
            var first = h.ImportPasteNow(batch);
            Check(first.Added == 6 && h.Settings.Rules.Length == 0, "default migration is history only");
            var before = h.Items;
            var groups = h.Groups;
            var result = h.ImportPasteNow(only, rules: PasteNow.ReviewImport(only, h.Settings));
            Check(result.Total == 0 && h.Settings.Rules.Length == 4 && h.Items.SequenceEqual(before) && h.Groups == groups,
                "explicit rules-only import leaves all history untouched");
            var repeated = PasteNow.ReviewImport(batch, h.Settings);
            Check(repeated.Duplicates == 6 && repeated.Included.Length == 0 && repeated.Skipped == 5,
                "reimport does not reactivate disabled rules");
            var settings = h.Settings.Clone();
            settings.Rules = [.. settings.Rules, new Exclusion(ExclusionField.Text, Comparison.Exact, "local-only"),
                new Exclusion(ExclusionField.Application, Comparison.Exact, "chrome.exe"),
                new Exclusion(ExclusionField.Application, Comparison.Exact, "unknown-app")];
            h.Save(settings);
            var review = PasteNow.ReviewExport(h.Settings);
            Check(review.Skipped == 2 && review.Duplicates == 1 && review.Included.Length == 5,
                "omit unsupported filters and export an enabled duplicate app only once");
            int loads = 0;
            var file = PasteNow.Export(h.Groups, h.Items, null, item => { loads++; return h.Get(item.Id); }, rules: review);
            string noRules = Json(file), optIn = Json(file, true);
            Check(loads == h.Items.Count(c => c.Attached) && ReadPortable(noRules).Exclusions == 0 &&
                !noRules.Contains("内部案例") && !optIn.Contains("local-only") && !optIn.Contains("unknown-app"),
                "do not leak unchecked or unsupported rules, and load each attachment only once");
            var imported = ReadPortable(optIn);
            Check(imported.Exclusions == 5 && imported.PortableRules.Length == 5 && imported.Entries.Length == 6 &&
                imported.PortableRules.Single(r => r.Pattern == "chrome").Enabled &&
                imported.PortableRules.Single(r => r.Pattern == "内部案例") is { PresetId: "sample", CaseSensitive: true, Name: "内部资料" }
                && !imported.PortableRules.Single(r => r.Pattern == "*.key").Enabled, "round trip compatible JSON and disabled state");
            Check(optIn.Contains("\"enabled\":false") && optIn.Contains("\"isCaseSensitive\":false") &&
                optIn.Contains("10111213-1415-4617-8819-202122232425") && !optIn.Contains("__type"),
                "write Swift-compatible boolean and UUID primitives");
            var scoped = PasteNow.Export(h.Groups, h.Items, "Pinned", c => h.Get(c.Id), rules: review);
            Check(scoped.BytesWithRules == null && ReadPortable(Json(scoped)).Exclusions == 0, "single-group export never contains rules");
            var empty = PasteNow.Export(h.Groups, [], null, _ => throw new Exception(), rules: review);
            Fails<InvalidOperationException>(() => Json(empty), "no empty file if user has not opted in");
            Check(!ReadPortable(Json(empty, true)).HasLibrary, "export rules alone without synthesizing groups");
            var crowded = new Preferences
            {
                Rules = Enumerable.Range(0, 127).Select(i => new Exclusion(ExclusionField.Text, Comparison.Exact, "local" + i)).ToArray()
            };
            var limited = PasteNow.ReviewImport(only, crowded);
            Check(limited.Included.Length == 1 && limited.Overflow == 5 && limited.Total == 11,
                "128-rule limit distinguishes overflow from unsupported rows");
            var collision = new Preferences
            {
                Rules = [new Exclusion(ExclusionField.Text, Comparison.Contains, "another", id: only.PortableRules[2].Id)]
            };
            var changed = PasteNow.ReviewImport(only, collision).Included.Single(r => r.Pattern == "内部案例");
            Check(changed.Id != collision.Rules[0].Id && changed.PresetId == "sample", "regenerate conflicting identity only");
        }
        using (var clean = new History(Path.Combine(path, "combined")))
        {
            var counts = clean.ImportPasteNow(batch, rules: PasteNow.ReviewImport(batch, clean.Settings));
            Check(counts.Added == 6 && clean.Settings.Rules.Length == 5, "import records and rules in a single operation");
        }
        using var reopened = new History(Path.Combine(path, "combined"));
        Check(reopened.Items.Length == 6 && reopened.Settings.Rules.Length == 5 &&
            new CaptureInput("writer", ["CF_UNICODETEXT"]) { Text = "本周内部案例" }.Filter(reopened.Settings).Skipped == 1 &&
            new CaptureInput("chrome", ["CF_UNICODETEXT"]) { Text = "正常" }.Filter(reopened.Settings).Entries.Length == 1,
            "restored rules apply to subsequent clipboard events only");
    }
}
