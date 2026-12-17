using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Produced independently by Python plistlib. The first and third
    // positions reference the very same binary URL object.
    private static readonly byte[] LinkPairs = Convert.FromBase64String(
        "YnBsaXN0MDCiAQSjAgMCXxAfaHR0cHM6Ly9ndWlkZS5leGFtcGxlLm9yZy9hbGJ1bV8QKmh0dHBzOi8vZ3VpZGUuZXhhbXBsZS5vcmcvcm91dGUoMik/bj0xJmI9M6MFBgdnZcWITAAgACYAIGREX3FqblZ1VAAgAFuN736/AF0AINg83zFkZmiV9Hy+kAkICw8xXmJxhgAAAAAAAAEBAAAAAAAAAAgAAAAAAAAAAAAAAAAAAACP");
    private const string Album = "https://guide.example.org/album";
    private const string Addresses = Album + "\r\nhttps://guide.example.org/route(2)?n=1&b=3\r\n" + Album;
    private const string GroupWithRepeat = PlainGroup + "\r\n晨间精选\r\n" + Album;
    private static byte[] UriLines => Encoding.UTF8.GetBytes("\uFEFF# browser\r\n\n" + Addresses + "\n\0");

    private static void CheckBrowserLinks()
    {
        CheckReferenceDecoding();
        var links = PropertyList.ReadLinks(LinkPairs);
        Check(links.Length == 3 && links[0].Address == links[2].Address && links[0].Title != links[2].Title &&
            links[1].Title == "湖畔 [路线] 🌱", "positional binary WebKit URL titles");
        var xml = BrowserLinks.Encode(links)!;
        var decoded = PropertyList.ReadLinks(xml);
        Check(Encoding.UTF8.GetString(xml).Contains("&amp;b=3") && decoded.Length == 3 &&
            decoded[2].Title == "晨间精选", "paired XML with escaped query and repeated destinations");
        static byte[] Pair(string urls, string titles) => Encoding.UTF8.GetBytes(
            "<plist version=\"1.0\"><array><array>" + urls + "</array><array>" + titles + "</array></array></plist>");
        const string url = "<string>" + Album + "</string>", name = "<string>Title</string>";
        foreach (var invalid in new[] { Pair(url, ""), Pair("", ""), Pair(url, "<integer>3</integer>"),
            Pair(url, "<string>https://another.example/</string>"), Pair("<string>file:///demo</string>", name),
            Pair(url + "<string>https://user:pass@example.org/</string>", name + name),
            Pair(string.Concat(Enumerable.Repeat(url, 129)), string.Concat(Enumerable.Repeat(name, 129))),
            Pair(url, "<string>" + new string('你', 11000) + "</string>"), LinkPairs.Take(50).ToArray() })
            Check(PropertyList.ReadLinks(invalid).Length == 0, "invalid member prevents partial restore");
        Check(BrowserLinks.Encode([links[0], new Bookmark(Album, "\ufffe")]) == null, "HTML-only noncharacter");
        Check(BrowserLinks.ReadUris(UriLines).Select(u => u.Address).SequenceEqual(links.Select(l => l.Address)),
            "URI-list comments, repetitions and CRLF");
        foreach (string bad in new[] { Album + "\nfile:///x", "# unsafe\0data\n" + Album, Album + "\nabout:blank" })
            Check(BrowserLinks.ReadUris(Encoding.UTF8.GetBytes(bad)).Length == 0, "no partial URI-list capture");
        var entry = BrowserLinks.Imported(links, "Safari", Album, FormattedHtml("<b>unrelated</b>"), null)!;
        Check(entry.Item.Text == Addresses && TextOutput.Plain(entry.Item) == GroupWithRepeat &&
            Results.Find([entry.Item], "Link", "晨间精选", DateTime.Now).Length == 1 &&
            new TargetList(entry.Item, ["晨间"]).Best == 2, "replace first URL compatibility string, search and select by third title");
        static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        string mac = $$"""
            {"lists":[],"applications":[],"excludeRules":[],"contentExcludeRules":[],"items":[
            {"checksum":"link-1","baseUniformType":"public.url","timestamp":12,"pasteItemDataStructArray":[
                {"type":"{{PropertyList.WebKit}}","data":"{{Convert.ToBase64String(LinkPairs)}}"},
                {"type":"public.url","data":"{{B64(Album)}}"}]},
            {"checksum":"link-2","baseUniformType":"public.url","timestamp":13,"pasteItemDataStructArray":[
                {"type":"public.url-name","data":"{{Convert.ToBase64String(Encoding.Unicode.GetBytes("\uFEFF第二站"))}}"},
                {"type":"public.url","data":"{{B64("https://guide.example.org/b")}}"}]},
            {"checksum":"link-3","baseUniformType":"public.url","timestamp":14,"pasteItemDataStructArray":[
                {"type":"{{PropertyList.Links}}","data":"{{Convert.ToBase64String(xml)}}"},
                {"type":"public.url","data":"{{B64("https://guide.example.org/unexpected")}}"}]},
            {"checksum":"link-4","baseUniformType":"public.url","timestamp":15,"pasteItemDataStructArray":[
                {"type":"{{PropertyList.Links}}","data":"AAAA"},
                {"type":"public.url","data":"{{B64(Album)}}"}]}]}
            """;
        var imported = PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(mac)));
        var single = imported.Entries.Single(e => e.Item.Bookmarks.Length == 1);
        Check(imported.Skipped == 2 && imported.Entries.Length == 2 && single.Item.Bookmarks[0].Title == "第二站" &&
            TextOutput.Plain(imported.Entries.Single(e => e.Item.Bookmarks.Length == 3).Item) == GroupWithRepeat,
            "Mac native single and multiple URL types, including UTF-16 title and corrupt alternatives");
        using var local = History.Demo([entry, single, LinkFixture(GroupLabels, DescribedAnchors)]);
        using var stream = new MemoryStream();
        PasteNow.Export(local.Groups, local.Items, null, c => local.Get(c.Id)).Write(stream);
        string json = Encoding.UTF8.GetString(stream.ToArray()).Replace(@"\/", "/");
        Check(json.Contains(BrowserLinks.Title), "portable native title");
        Check(json.Contains(PropertyList.Links) && json.Contains(Convert.ToBase64String(xml)), "portable paired representation");
        stream.Position = 0;
        var back = PasteNow.Read(stream);
        Check(back.Entries.Length == 3 && back.Skipped == 0 &&
            back.Entries.Any(e => e.Item.Text == GroupLabels && TextOutput.Plain(e.Item) == DescribedGroup) &&
            back.Entries.Any(e => TextOutput.Plain(e.Item) == GroupWithRepeat) &&
            back.Entries.Any(e => e.Item.Bookmarks[0].Title == "第二站"), "preserve original selection and descriptions across migration");
    }

    private static void CheckNativeLinks(IntPtr owner)
    {
        CheckReferences(owner);
        uint Id(string format) => SystemClipboard.RegisterClipboardFormat(format);
        uint Put(params (uint Type, byte[] Bytes)[] formats) =>
            SystemClipboard.WriteFormats(owner, formats.ToDictionary(f => f.Type, f => f.Bytes), SystemClipboard.Sequence);
        CaptureResult Read(params Exclusion[] rules) => SystemClipboard.Read(SystemClipboard.Sequence,
            new Preferences { Rules = rules }, IntPtr.Zero);
        var compat = Encoding.Unicode.GetBytes(Album + "\0");
        foreach (string format in new[] { PropertyList.WebKit, PropertyList.Links, "text/uri-list" })
        {
            bool paired = format != "text/uri-list";
            var bytes = paired ? LinkPairs : UriLines;
            uint stamp = paired ? Put((Id(format), bytes), (13, compat)) : Put((Id(format), bytes));
            var result = Read();
            var entry = result.Entries.Single();
            Check(result.Formats.Contains(format) && entry.Item.Bookmarks.Length == 3 && entry.Item.Text == Addresses &&
                SystemClipboard.Sequence == stamp, "native clipboard " + format);
            var marker = new Exclusion(ExclusionField.Text, Comparison.Contains, paired ? "晨间精选" : "route");
            var rule = new Exclusion(ExclusionField.Format, Comparison.Exact, format);
            Check(Read(marker).Match == marker.Id && Read(rule).Match == rule.Id, "link metadata and source format rules");
            var offer = new DataObject();
            offer.SetData(format, new MemoryStream(bytes), false);
            if (paired) offer.SetText(Album);
            var drop = SystemClipboard.ImportDrop((ComData)offer, "browser", new());
            Check(drop.Size >= bytes.Length && drop.Filter(new()).Entries.Single().Item.Bookmarks.Length == 3,
                "OLE import accepts complete link groups");
            if (!paired) continue;
            SystemClipboard.Write(owner, entry, stamp);
            Check(Clipboard.GetText() == Addresses && Clipboard.ContainsData(DataFormats.Html) &&
                TextOutput.Plain(Read().Entries.Single().Item) == GroupWithRepeat, "normal HTML transfer and recapture");
            SystemClipboard.Write(owner, entry, SystemClipboard.Sequence, true);
            Check(Clipboard.GetText() == GroupWithRepeat && !Clipboard.ContainsData(DataFormats.Html), "group as plain");
            foreach (byte[] broken in new byte[][] { [1, 2, 3], new byte[BrowserLinks.Limit + 1] })
            {
                Put((Id(format), broken), (13, compat));
                Check(Read().Entries.Length == 0, "corrupt or oversized group cannot turn into a single link");
            }
        }
        Put((Id(PropertyList.Links), LinkPairs), (Id("CanIncludeInClipboardHistory"), new byte[4]));
        Check(Read().Entries.Length == 0, "respect clipboard privacy marker on browser links");
    }
}
