using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static Exclusion PortableRule(string kind, string pattern, bool sensitive = false, bool enabled = true)
    {
        var (field, op) = PasteNowCondition.From(kind) ?? throw new ArgumentException();
        var rule = new Exclusion(field, op, pattern, "迁移测试", sensitive, enabled, pasteNowKind: kind, presetId: "example");
        rule.Validate();
        return rule;
    }

    private static void CheckPortableConditions(string path)
    {
        CheckRulePresets();
        bool Hit(Exclusion rule, string text) =>
            rule.Matches(new CaptureInput("editor", ["CF_UNICODETEXT"]) { Text = text }, []);
        const int budget = 64 * 1024;
        foreach (string scalar in new[] { "a", "à", "林", "🌳" })
        {
            int bytes = Encoding.UTF8.GetByteCount(scalar);
            string start = new('~', budget - bytes);
            Check(PasteNowCondition.Prefix(start + scalar + "x") == start + scalar, "keep complete UTF-8 scalar " + scalar);
            Check(PasteNowCondition.Prefix(start + "~" + scalar) == start + "~", "avoid cutting scalar " + scalar);
        }
        var phrase = PortableRule("textContains", "树🌳");
        var native = new Exclusion(ExclusionField.Text, Comparison.Contains, phrase.Pattern);
        string tail = new string('x', budget) + phrase.Pattern;
        Check(Hit(native, tail) && !Hit(phrase, tail) && !phrase.SameAs(native), "keep local text matching unchanged");
        var reused = new CaptureInput("editor", []) { Text = tail };
        Check(!phrase.Matches(reused, []), "cache bounded representation");
        reused.Text = phrase.Pattern;
        Check(phrase.Matches(reused, []), "discard cached prefix after changing plain text");
        Check(Hit(PortableRule("textPrefix", " A "), " a b") && !Hit(PortableRule("textPrefix", " A ", true), " a b"),
            "respect case and leave whitespace untouched");
        Check(!Hit(phrase.Toggle(), phrase.Pattern) && phrase.Toggle().Toggle().SameAs(phrase), "toggle retains mode");
        Check(!phrase.Matches(new Bookmark("https://example.com/", phrase.Pattern)) &&
            native.Matches(new Bookmark("https://example.com/", phrase.Pattern)), "native rules also inspect bookmark fields");
        var digits = PortableRule("textRegex", @"\d+");
        Check(Hit(digits, "设计9") && !digits.SameAs(PortableRule("textRegex", @"\D+")),
            "case folding never changes regular expression escapes");
        var directory = PortableRule("filePathPrefix", @" C:\项目\归档\ ");
        Check(Hit(directory, "文件\r\n  c:/项目/归档/记录.txt\r\n结束") && Hit(directory, @"C:\项目\归档") &&
            !Hit(directory, @"C:\项目\归档副本\记录.txt"), "folder boundary and slash variants");
        Check(Hit(PortableRule("filePathContains", "私有/"), @"\\host\共享\私有\说明.txt") &&
            !Hit(PortableRule("filePathContains", "私有/"), @"C:\私有草稿\说明.txt"), "compare UNC strings without opening files");
        Check(Hit(PortableRule("fileNamePattern", ".key"), "file:///C:/Notes/secret.key") &&
            Hit(PortableRule("fileNamePattern", "secret.key"), "~/folder/secret.key") &&
            !Hit(PortableRule("fileNamePattern", ".key"), "secret.key"), "URL, home and literal suffix");
        Check(Hit(PortableRule("fileNamePattern", "a?c.*"), "/tmp/abc.xlsx") &&
            !Hit(PortableRule("fileNamePattern", "notes"), "/tmp/notes.doc"), "glob and exact filename");
        Check(!Hit(directory, new string('x', budget) + "\n" + @"C:\项目\归档\说明.txt"), "plain file path obeys text budget");
        var files = new CaptureInput("explorer", ["CF_HDROP"]) { Paths = [@"C:\项目\归档\A.txt", @"C:\项目\归档副本\B.txt"] };
        var filtered = files.Filter(new Preferences { SplitFiles = true, Rules = [directory] });
        Check(filtered.Skipped == 1 && filtered.Entries.Single().Item.Text == files.Paths[1], "check individual file paths separately");
        foreach (var (kind, format) in new[] { ("public.image", "CF_DIBV5"), ("public.jpeg", "JFIF"),
            ("public.html", "HTML Format"), ("public.rtf", "Rich Text Format"), ("public.file-url", "CF_HDROP"),
            ("com.adobe.pdf", "application/pdf"), ("public.url", "UniformResourceLocatorW") })
        {
            var rule = PortableRule("pasteboardType", kind);
            Check(rule.Matches(new CaptureInput("app", [format]), []) && !rule.Matches(new CaptureInput("app", ["private"]), []),
                "explicit Windows format mapping " + kind);
        }
        Fails<InvalidDataException>(() => PortableRule("pasteboardType", "com.example.unknown"), "unsupported Apple type");
        Fails<InvalidDataException>(() => PortableRule("pasteboardType", "PUBLIC.IMAGE", true), "case-sensitive identifier");
        Fails<InvalidDataException>(() => new Exclusion(ExclusionField.Text, Comparison.Exact, "test",
            pasteNowKind: "textContains").Validate(), "do not reinterpret mismatched rule operations");
        Exclusion[] rules = [native, phrase.Toggle(), directory, digits];
        using var file = new MemoryStream();
        RuleArchive.Write(file, rules);
        file.Position = 0;
        var read = RuleArchive.Read(file);
        Check(read.Length == 4 && read[1].PasteNowKind == "textContains" && !read[1].Enabled &&
            read[1].PresetId == "example" && read[1].Id == phrase.Id, "v1 file keeps compatibility metadata");
        var merged = RuleArchive.Merge([new Exclusion(ExclusionField.Text, Comparison.StartsWith, "other", id: directory.Id)], read);
        Check(merged.Length == 5 && merged[3].Id != directory.Id && merged[3].SameAs(directory),
            "preserve imported mode when resolving a local identity collision");
        using (var h = new History(path)) h.Save(new Preferences { Rules = merged });
        using var reopened = new History(path);
        Check(reopened.Settings.Rules[3].SameAs(directory) && !reopened.Settings.Rules[2].Enabled &&
            reopened.Settings.Rules[4].PresetId == "example", "encrypted preference round trip");
    }

    private static void CheckRulePresets()
    {
        var local = Exclusion.Presets();
        var portable = PasteNowCondition.Presets();
        Exclusion.CheckAll([.. local, .. portable]);
        Check(local.Length == 8 && portable.Length == 6 && local.All(x => x.PasteNowKind == null) &&
            portable.Select(x => x.PresetId).Distinct().Count() == 6, "separate native and portable preset families");
        Check(!portable.Select(x => x.Id).Intersect(PasteNowCondition.Presets().Select(x => x.Id)).Any(),
            "editing two presets generates distinct local identities");
        Exclusion Local(string label) => local.Single(r => r.Name == label);
        Exclusion Portable(string key) => portable.Single(r => r.PresetId == "builtin." + key);
        bool Text(Exclusion x, string value) => x.Matches(new CaptureInput("test", ["CF_UNICODETEXT"]) { Text = value }, []);
        bool File(Exclusion x, string name) => x.Matches(new CaptureInput("explorer", ["CF_HDROP"]), [@"C:\work\" + name]);
        var env = Local("环境配置文件");
        Check(File(env, ".env") && File(env, ".ENV.local") && !File(env, ".environment") && !File(env, "old.env"),
            "new environment template uses a complete filename");
        Check(Text(Local("私钥区块"), "sample PRIVATE KEY-----") && Text(Local("一次性密码设置链接"), "sample otpauth://"),
            "block private key marker and OTP setup URI marker");
        var header = Local("Bearer 授权请求头");
        Check(Text(header, "line\r\n\tAuthorization:\tBearer sample") && !Text(header, "X-Authorization: Bearer sample") &&
            !Text(header, "Authorization: Bearer  "), "only complete authorization header lines with nonempty data");
        Check(File(Portable("tmp-files"), "A.TMP") && !File(Portable("tmp-files"), "A.tmp.bak") &&
            Text(Portable("tmp-files"), @"D:\work\private.tmp"), "temporary files and path strings");
        Check(File(Portable("public-file-url"), "A") && !Text(Portable("public-file-url"), @"C:\work\A"),
            "file format requires a real file list");
        Check(Portable("public-image").Matches(new CaptureInput("image", ["CF_DIBV5"]), []) &&
            !Text(Portable("public-image"), "image.png"), "image template uses the advertised format");
        Check(Text(Portable("pem-private-key"), "-----BEGIN SAMPLE") && !Text(Portable("pem-private-key"), "-----BEGINNER"),
            "preserve trailing blank in the PEM prefix");
        var folder = Portable("netease-uuremote");
        Check(Text(folder, folder.Pattern + "/file") && !Text(folder, folder.Pattern + "Else/file"),
            "portable path template observes the complete directory");
        var marker = Portable("xiaomi-interconnect");
        Check(marker.Matches(new CaptureInput("test", [marker.Pattern]), []) && !Text(marker, marker.Pattern) &&
            !marker.Matches(new CaptureInput("test", [marker.Pattern + ".data"]), []), "literal custom format marker");
        var options = new Preferences { Rules = [.. local, .. portable], Exclusions = "" };
        var plan = PasteNow.ReviewExport(options);
        Check(plan.Included.Length == 6 && plan.Skipped == 8, "only compatible presets are included");
        var file = PasteNow.Export(ClipGroup.Defaults(), [], null, _ => throw new Exception(), rules: plan);
        using var json = new MemoryStream();
        file.Write(json, includeRules: true);
        json.Position = 0;
        var rules = PasteNow.Read(json).PortableRules;
        Check(rules.Length == 6 && rules.All(x => x.SameAs(portable.Single(p => p.PresetId == x.PresetId))),
            "all six preset IDs and exact conditions survive a rules-only export");
    }
}
