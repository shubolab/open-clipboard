using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLanguages(string folder)
    {
        Check(Words.IsChineseUI(CultureInfo.GetCultureInfo("zh-CN")) &&
            Words.IsChineseUI(CultureInfo.GetCultureInfo("zh-HK")) &&
            !Words.IsChineseUI(CultureInfo.GetCultureInfo("en-AU")) &&
            !Words.IsChineseUI(CultureInfo.GetCultureInfo("de-DE")), "follow Windows display language with English fallback");
        var culture = CultureInfo.CurrentCulture;
        var fields = typeof(Words).GetProperties(BindingFlags.Static | BindingFlags.Public);
        string[] Read(UiLanguage language)
        {
            Words.Configure(language);
            return fields.Select(x => (string)x.GetValue(null)!).ToArray();
        }
        var cn = Read(UiLanguage.Chinese);
        var en = Read(UiLanguage.English);
        Check(cn.Length >= 1900 && cn.Contains("复制") && en.Contains("Copy"), "both dictionaries include panel labels");
        static string Args(string t) => string.Join(" ", Regex.Matches(t, @"(?<!\{)\{[0-9][^}]*\}")
            .Cast<Match>().Select(m => m.Value).Distinct().OrderBy(s => s));
        var gaps = Enumerable.Range(0, cn.Length).Where(i => string.IsNullOrEmpty(en[i]) || string.IsNullOrEmpty(cn[i]) ||
            Args(cn[i]) != Args(en[i]) || Regex.IsMatch(en[i], @"[\u3400-\u9fff]")).Select(i => fields[i].Name).ToArray();
        Check(gaps.Length == 0, "both languages have corresponding format placeholders " + string.Join(", ", gaps));
        Check(CultureInfo.CurrentCulture == culture, "UI choice never changes numeric and date parsing");
        var expected = typeof(ReleaseNotes).Assembly.GetManifestResourceNames()
            .Count(name => Regex.IsMatch(name, @"^OpenClipboard\.Notes\.\d+\.\d+\.\d+\.md$"));
        Check(ReleaseNotes.All.Count == expected && ReleaseNotes.All[0].Number.ToString() == ReleaseNotes.Current &&
            ReleaseNotes.All.All(n => n.Changes.Length > 0 &&
                n.Changes.All(line => !string.IsNullOrWhiteSpace(line) && !Regex.IsMatch(line, @"[\u3400-\u9fff]"))),
            "English highlights are available offline for every packaged version");
        var invalid = new Preferences { Language = (UiLanguage)88 };
        invalid.Validate();
        Check(invalid.Language == UiLanguage.System && new Preferences().Language == UiLanguage.System,
            "missing or unsupported preference follows Windows");
        var manual = new ClipGroup("图片");
        Check(manual.Label == manual.Name && new ClipGroup("图片", key: "Text").Label == "图片" &&
            ClipGroup.Defaults().Single(g => g.Key == "Image").Label == "Images", "translate only built-in labels");
        var group = new ClipGroup("筛选 · Today", [new SmartRule(RuleField.Source, "文件资源管理器"),
            new SmartRule(RuleField.Kind, "文本"), new SmartRule(RuleField.Date, "今天")]);
        var now = DateTime.Now;
        Words.Configure(UiLanguage.Chinese);
        using (var store = new History(folder))
        {
            store.Add(new Entry(Clip.FromText("Copy · 复制 · 今天", "explorer")));
            store.SaveGroup(group);
            var pref = store.Settings.Clone();
            pref.Language = UiLanguage.English;
            store.Save(pref);
        }
        using (var store = new History(folder))
        {
            Words.Configure(store.Settings.Language);
            var item = store.Items.Single();
            var selected = store.Groups.Single(g => g.Key == group.Key);
            Check(item.Text == "Copy · 复制 · 今天" && item.KindName == "Text" && selected.Label == group.Name &&
                selected.Matches(item, now) && selected.Rules[1].Value == "文本", "English UI reads Chinese history and matching rules");
            Check(SmartRule.SourceName(item.Source) == "File Explorer" && HistorySearch.Matches(item, ["文本", "资源管理器"]) &&
                HistorySearch.Matches(item, ["Text", "File", "Explorer"]), "search and filter across UI languages");
            Words.Configure(UiLanguage.Chinese);
            Check(item.KindName == "文本" && SmartRule.SourceName(item.Source) == "文件资源管理器" &&
                new SmartRule(RuleField.Source, "File Explorer").Matches(item, now), "source aliases match after language switch");
        }
    }
}
