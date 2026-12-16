using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private const string GroupLabels = "旅行 & 摄影\r\n湖畔 [路线] 🌱";
    private const string GroupAnchors = "<meta charset=utf-8><div><a href=\"https://guide.example.org/album\">旅行 " +
        "<b>&amp; 摄影</b></a><br><a id='sample' href='https://guide.example.org/route(2)?n=1&amp;b=3'>" +
        "湖畔 <span>[路线]</span> 🌱</a></div>";
    private const string DescribedAnchors = "<a href='https://guide.example.org/album' title='旅行 &amp; 摄影'>旅行 &amp; 摄影</a><br>" +
        "<a href='https://guide.example.org/route(2)?n=1&amp;b=3' title='近湖   栈道 &amp; 芦苇'>湖畔 [路线] 🌱</a>";
    private const string PlainGroup = "旅行 & 摄影\r\nhttps://guide.example.org/album\r\n湖畔 [路线] 🌱\r\nhttps://guide.example.org/route(2)?n=1&b=3";
    private static readonly string DescribedGroup = PlainGroup.Replace("🌱\r\n", "🌱\r\n近湖 栈道 & 芦苇\r\n");
    private static Entry LinkFixture(string plain = GroupLabels, string html = GroupAnchors) =>
        Entry.FromText(plain, "chrome", TextFormats.Html(Encoding.UTF8.GetBytes(html)), null);

    private static void CheckBookmarks(string folder)
    {
        CheckBrowserLinks();
        var source = LinkFixture();
        var group = source.Item;
        const string route = "https://guide.example.org/route(2)?n=1&b=3";
        Check(group.Kind == Kind.Link && group.HasFormatting && group.Bookmarks.Length == 2 &&
            group.Bookmarks[1].Address == route && group.Bookmarks[0].Title == "旅行 & 摄影", "extract all nested links and entities");
        Check(new TargetList(group, ["guide", "路线"]).Best == 1 &&
            new TargetList(group, ["摄影", "route", "b=3"]).Best == 1, "follow most matching title and address terms");
        Check(Results.Find([group], "Link", "旅行 route", DateTime.Now).Length == 1 &&
            new SmartRule(RuleField.Contains, "album").Matches(group, DateTime.Today), "derived search and smart conditions");
        string expected = "[旅行 \\& 摄影](https://guide.example.org/album)\r\n[湖畔 \\[路线\\] 🌱](https://guide.example.org/route%282%29?n=1&b=3)";
        var single = LinkFixture("https://example.org/info", "<a href='https://example.org/info' title='山水相册'>https://example.org/info</a>");
        Check(single.Item.Bookmarks.Single().Title == "山水相册" &&
            Results.Find([single.Item], "All", "山水", DateTime.Now).Length == 1, "browser title supplements URL-only selection");
        Check(TextOutput.Format([single.Item.With(title: "我的收藏"), group.With(title: "整组")], OutputFormat.Markdown) ==
            "[我的收藏](https://example.org/info)\r\n" + expected, "manual title precedence on single, distinct names in a group");
        var described = LinkFixture(GroupLabels, DescribedAnchors);
        var annotated = described.Item;
        Check(annotated.Bookmarks.Length == 2 && annotated.Bookmarks[0].Description == "" &&
            annotated.Bookmarks[1].Description == "近湖 栈道 & 芦苇" &&
            TextOutput.Plain(annotated.With(title: "整组")) == DescribedGroup,
            "verified group includes each independent description once");
        Check(TextOutput.Plain(single.Item.With(title: "手动标题")) == "https://example.org/info" &&
            TextOutput.Format([annotated], OutputFormat.WebTitles) == PlainGroup &&
            TextOutput.Format([annotated], OutputFormat.Markdown) == expected, "single, explicit titles and Markdown keep their semantics");
        Check(TextOutput.CombinePlain([group, Text("中间一行").Item, annotated]) ==
            PlainGroup + "\r\n中间一行\r\n" + DescribedGroup, "plain mixed selection follows display order");
        var wide = new[] { Text(new string('a', Clip.MaxText - 40)).Item, group };
        Check(TextOutput.CombinePlain(wide).EndsWith("\r\n" + PlainGroup), "expanded link batch crosses the draft limit");
        Fails<InvalidOperationException>(() => TextOutput.Combine(wide, TextOutput.Plain, limit: Clip.MaxText),
            "expanded URL bytes count before transfer");
        Fails<OperationCanceledException>(() => TextOutput.CombinePlain([annotated], new System.Threading.CancellationToken(true)),
            "cancel a pending plain link merge");
        var chooser = new TargetList(annotated, ["近湖"]);
        Check(chooser.Best == 1 && chooser.Preview()[1].Contains("近湖 栈道 & 芦苇") &&
            chooser.Filter(["栈道", "guide"], default).SequenceEqual([1]) &&
            chooser.Caption(["栈道"]).Contains("栈道"), "filter, select, preview and explain matching descriptions");
        Check(Results.Find([annotated], "All", "芦苇 路线", DateTime.Now).Length == 1 &&
            new SmartRule(RuleField.Contains, "栈道").Matches(annotated, DateTime.Today) &&
            !new SmartRule(RuleField.Excludes, "栈道").Matches(annotated, DateTime.Today), "group description is indexed");
        var noReeds = new Exclusion(ExclusionField.Text, Comparison.Contains, "芦苇");
        var capture = new CaptureInput("chrome", ["HTML Format"])
            { Text = GroupLabels, Html = TextFormats.Unpack(described.Attachment!).Html };
        Check(capture.Filter(new Preferences { Rules = [noReeds] }).Match == noReeds.Id, "exclude a tooltip before persistence");
        var redirect = LinkFixture(GroupLabels, DescribedAnchors.Replace("近湖   栈道 &amp; 芦苇", "https://other.example/"));
        Check(TextOutput.Plain(redirect.Item) == PlainGroup, "a conflicting URL in an HTML tooltip is never an extra destination");
        string[] rejected =
        [
            "<a href='https://example.org/'>示例", "<a href='https://example.org/'>示例</a>正文",
            "<a href='/path'>示例</a>", "<a href='file:///test'>示例</a>", "<a href='other:abc'>示例</a>",
            "<a href='https://example.org/' href='https://other.example/'>示例</a>",
            "<a href='https://example.org/'><a href='https://other.example/'>示例</a></a>",
            "<a href='https://example.org/'>示例</a><a href='https://example.org/'></a>",
            "<a href='https://name@example.org/'>示例</a>", "<a href='https://example.org/'><img src='pixel'/>示例</a>",
            "<a href='https://example.org/'>示例</a><a href='https://example.org/'>未选中</a>",
            "<a href='https://example.org/'>示例</a><script>unused</script>"
        ];
        foreach (string candidate in rejected)
            Check(LinkFixture("示例", candidate).Item is { Kind: Kind.Text, HasFormatting: true, Bookmarks.Length: 0 },
                "malformed or partial fragment remains ordinary text");
        const string firstUrl = "https://guide.example.org/album";
        var partial = LinkFixture(firstUrl, GroupAnchors);
        Check(partial.Item.BlockedLink && partial.Item.Kind == Kind.Text && partial.Item.HasFormatting &&
            !partial.Item.NeedsBookmarkIndex && partial.Item.Text == firstUrl && Bookmark.For(partial.Item).Length == 0 &&
            new Row(partial.Item, [], DateTime.Now).Targets == null && TitleRequest.For(partial.Item) == null,
            "one compatibility URL cannot stand in for a group, even for automatic title lookup");
        Check(TextOutput.Plain(partial.Item) == firstUrl, "fallback URL is still available as original text");
        Fails<InvalidOperationException>(() => TextOutput.Format([group, partial.Item], OutputFormat.Markdown),
            "a malformed link group cancels the entire Markdown operation");
        var malformed = LinkFixture(firstUrl, "<a href='" + firstUrl + "'>相册</a><A href='file:///x'>文件</A>");
        Check(malformed.Item.BlockedLink && malformed.Item.Bookmarks.Length == 0, "unsafe second target cannot collapse the group");
        var oversized = LinkFixture(firstUrl, "<a href='" + firstUrl + "'>相册</a>" + new string(' ', 131072) +
            "<a href='https://example.org/next'>下一项</a>");
        Check(oversized.Item.BlockedLink && !oversized.Item.NeedsBookmarkIndex, "do not act on an oversized unverified HTML fallback");
        var ordinary = LinkFixture(firstUrl, "<abbr>URL</abbr><b>" + firstUrl + "</b>");
        Check(!ordinary.Item.BlockedLink && ordinary.Item.Kind == Kind.Link &&
            !ordinary.Item.NeedsBookmarkIndex && Bookmark.For(ordinary.Item).Single().Address == firstUrl,
            "a single emphasized URL with no anchors still works");
        var visible = LinkFixture("https://example.org/real", "<a href='https://other.example/'>https://example.org/real</a>").Item;
        Check(visible.Bookmarks.Length == 0 && new TargetList(visible, []).Path == visible.Text,
            "never change a visible URL to a different destination");
        var different = LinkFixture("示例", "<a href='https://example.org/'>其他</a>");
        Check(different.Item.Bookmarks.Length == 0, "do not trust an unrelated selection");
        var equal = LinkFixture("一 二", "<a href='https://example.org/'>一</a> <a href='https://example.org/'>二</a>");
        Check(TextOutput.Plain(equal.Item) == "一\r\nhttps://example.org/\r\n二\r\nhttps://example.org/",
            "repeated addresses have distinct titles in the plain group");
        Check(TextOutput.Format([equal.Item], OutputFormat.Markdown).StartsWith("[一]") &&
            TextOutput.Format([equal.Item], OutputFormat.Markdown).Contains("[二]"), "preserve repeated destinations");
        var full = string.Join(" ", Enumerable.Repeat("<a href='https://example.org/'>一</a>", 128));
        string labels = string.Join(" ", Enumerable.Repeat("一", 128));
        Check(LinkFixture(labels, full).Item.Bookmarks.Length == 128 && LinkFixture(labels + " 二", full +
            " <a href='https://example.org/'>二</a>").Item.Bookmarks.Length == 0, "all-or-nothing group limit");
        string large = new string('长', 11000);
        Check(LinkFixture(large, "<a href='https://example.org/'>" + large + "</a>").Item.Bookmarks.Length == 0, "expanded 32 KiB budget");
        var hidden = new Exclusion(ExclusionField.Text, Comparison.Contains, "guide.example.org");
        var input = new CaptureInput("chrome", ["HTML Format"]) { Text = GroupLabels, Html = TextFormats.Unpack(source.Attachment!).Html };
        var declined = input.Filter(new Preferences { Rules = [hidden] });
        Check(declined.Entries.Length == 0 && declined.Match == hidden.Id, "matching an embedded URL prevents capture");
        long id;
        byte[] archive;
        using (var history = new History(folder))
        {
            var unindexed = Clip.Deserialize(group.Serialize(), 0, group.CopiedUtc.Ticks, true);
            Check(unindexed.Kind == Kind.Text && unindexed.LinkIndex == null, "pre-index row readable, raw kind preserved");
            id = history.Add(new Entry(unindexed, source.Attachment)).Id;
            history.Rename(id, "手动标题");
            var another = Clip.Deserialize(single.Item.Serialize(), 0, single.Item.CopiedUtc.Ticks, false);
            history.Add(new Entry(another, single.Attachment));
            Check(history.GetSelection([id], true).Item.Text == PlainGroup && history.Get(id).Item.LinkIndex == null,
                "plain group before deferred indexing leaves the original untouched");
            var batch = history.IndexBookmarks(1);
            Check(batch == (1, 1, true) && history.IndexBookmarks() == (1, 1, false) &&
                history.IndexBookmarks().Count == 0, "bounded backfill only once");
            var stored = history.Get(id);
            Check(stored.Item.Pinned && stored.Item.Kind == Kind.Link && stored.Item.CopiedUtc == group.CopiedUtc &&
                stored.Item.Digest == group.Digest && stored.Item.Title == "手动标题" &&
                stored.Attachment!.SequenceEqual(source.Attachment!), "indexing keeps native content, time, pin, title and identity");
            Check(history.GetSelection([id], true).Item.Text == PlainGroup && history.GetSelection([id]).Item.Text == GroupLabels &&
                history.ConvertSelection([id], OutputFormat.Markdown, default) == expected, "original, group text and explicit Markdown");
            var legacy = annotated.With(linkIndex: annotated.Bookmarks.Select(b => new Bookmark(b.Address, b.Title, null)).ToArray());
            var old = history.Add(new Entry(legacy, described.Attachment));
            Check(old.NeedsBookmarkIndex && history.GetSelection([old.Id], true).Item.Text == DescribedGroup,
                "previous version without descriptions is usable immediately");
            Check(history.IndexBookmarks() == (1, 1, false) && history.IndexBookmarks().Count == 0 &&
                history.GetSelection([old.Id, id], true).Item.Text == DescribedGroup + "\r\n" + PlainGroup,
                "upgrade only old projections then retain complete group order");
            Check(history.Get(old.Id).Attachment!.SequenceEqual(described.Attachment!) &&
                history.Get(old.Id).Item.Digest == annotated.Digest, "preserve native bytes and identity through migration");
            history.Add(partial);
            history.Add(ordinary);
            var uncheckedFallback = Clip.Deserialize(ordinary.Item.Serialize(), 0, ordinary.Item.CopiedUtc.Ticks, false).With(linkIndex: []);
            Check(uncheckedFallback.NeedsBookmarkIndex && uncheckedFallback.BlockedLink &&
                !uncheckedFallback.IndexBookmarks(ordinary.Attachment!).BlockedLink,
                "an older URL-only rich row is checked before it can open");
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            archive = stream.ToArray();
        }
        Check(!Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(folder, "history.sqlite"))).Contains("guide.example.org"),
            "URL index encrypted on disk");
        Check(ArchiveFile.Read(new MemoryStream(archive)).Entries.Single(e => e.Item.Id == id).Item.Bookmarks.Length == 2,
            "rebuild searchable titles from the original archived HTML");
        Check(ArchiveFile.Read(new MemoryStream(archive)).Entries.Single(e => e.Item.Digest == partial.Item.Digest).Item.BlockedLink,
            "recompute the compatibility URL decision on archive restore");
        using (var reopened = new History(folder))
        {
            Check(reopened.IndexBookmarks().Count == 0 && reopened.Get(id).Item.Bookmarks[1].Address == route,
                "load encrypted index without reading rich payloads");
            Check(reopened.Items.Single(c => c.Digest == annotated.Digest).Bookmarks[1].Description.Contains("芦苇"),
                "encrypted description index survives restart");
            Check(reopened.Items.Single(c => c.Digest == partial.Item.Digest).BlockedLink &&
                reopened.Items.Single(c => c.Digest == ordinary.Item.Digest).Kind == Kind.Link,
                "encrypted index distinguishes a verified single from an incomplete group without repeated reads");
            reopened.Edit(id, "纯文本");
        }
        using var clean = new History(folder);
        Check(clean.Get(id).Item.Kind == Kind.Text && clean.Get(id).Item.Bookmarks.Length == 0, "edits cannot leave stale links");
    }
}
