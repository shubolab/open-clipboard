using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTitleRequests()
    {
        foreach (string value in new[] { "", "http://example.com/", "https://192.168.0.1/", "https://[::1]",
            "https://example.com:80", "https://example.com:8000/", "https://example.com:0443/",
            "https://a.com/path?test=1", "https://a.com/#secret", "https://a.com/?", "https://a.com/#",
            "https://name:password@else.net/", "https://@else.net", "https://printer/", "https://home.local",
            "https://lab.internal", "https://test.invalid", "https://office.corp", "https://lab.home", "https://localhost",
            "https://name..com", "https://example.org.", "https://-host.com", "https://exa_mple.com",
            "https://other.org/path%0d%0a", "https://other.org/path%00", "https://other.org/%5c",
            "https://test.org/%2fother", "https://test.org//other", "https://test.org/bad%zz",
            "https://test.org/" + new string('a', 760), "https://test.org/" + new string('湖', 260) })
            Check(TitleRequest.Parse(value) == null, "skip non-public, ambiguous or parameterized URL");
        var request = TitleRequest.Parse("HTTPS://Gallery.Example.org:443/湖畔/index.html")!;
        Check(request != null && request.Host == "gallery.example.org" && request.Path == "/%E6%B9%96%E7%95%94/index.html",
            "escaped request path and canonical host");
        string headers = Encoding.ASCII.GetString(request!.Headers());
        Check(headers == $"GET {request.Path} HTTP/1.0\r\nHost: gallery.example.org\r\nAccept: text/html, application/xhtml+xml\r\n" +
            "Accept-Encoding: identity\r\nConnection: close\r\n\r\n", "only minimal headers");
        var plain = Text("https://example.com").Item;
        Check(TitleRequest.For(plain)?.Path == "/" && TitleRequest.For(plain.With(title: "我写的标题")) == null &&
            TitleRequest.For(plain.With(groups: ["notes"], hidden: true)) == null && TitleRequest.For(plain.With(sample: true)) == null &&
            TitleRequest.For(Text("https://example.com/\nhttps://example.org/").Item) == null &&
            TitleRequest.For(LinkFixture("标题", "<a href='https://example.com/'>标题</a>").Item) == null &&
            TitleRequest.For(LinkFixture("https://example.com/", "<a href='https://example.com/' title='自带标题'>https://example.com/</a>").Item) == null,
            "only single untitled standalone addresses qualify");
        var publicV4 = IPAddress.Parse("93.184.216.34");
        var publicV6 = IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946");
        Check(TitleRequest.Select([]) == null && TitleRequest.Select([publicV6, publicV4]) == publicV6, "use first checked DNS answer");
        foreach (string bad in new[] { "0.0.0.0", "10.255.70.1", "127.0.0.50", "169.254.169.254", "100.64.0.0", "100.127.255.255",
            "172.16.0.1", "172.31.255.254", "192.0.0.1", "192.0.2.2", "192.88.99.9", "192.168.0.2", "198.18.1.1", "198.19.1.2",
            "198.51.100.1", "203.0.113.1", "224.0.1.1", "240.0.0.1", "255.255.255.255", "::", "::1", "::ffff:10.0.0.1",
            "64:ff9b::1", "fe80::2", "fc00::1", "2001:db8::2", "2001:2::a", "3fff::1", "2001:1::1", "2002:c000:0204::1", "ff02::1" })
            Check(TitleRequest.Select([publicV4, IPAddress.Parse(bad)]) == null, "reject entire mixed answer including " + bad);
        int queries = 0, connects = 0;
        Task<IPAddress[]> Dns(string name)
        {
            ++queries;
            Check(name == request.Host + ".", "absolute DNS name");
            return Task.FromResult(new[] { publicV4, publicV6 });
        }
        Task<string?> Fetch(TitleRequest source, IPAddress ip, CancellationToken token)
        {
            ++connects;
            Check(ReferenceEquals(source, request) && ReferenceEquals(ip, publicV4) && token.CanBeCanceled, "pin validated literal address");
            return Task.FromResult<string?>("湖畔");
        }
        Check(TitleResolver.Resolve(request, Dns, Fetch, default).GetAwaiter().GetResult() == "湖畔" && connects == 1 && queries == 1,
            "single resolution and single request");
        Check(TitleResolver.Resolve(request, _ => Task.FromResult(new[] { publicV4, IPAddress.Loopback }), Fetch, default)
            .GetAwaiter().GetResult() == null && connects == 1, "fail closed before connect");
        Check(TitleResolver.Resolve(request, Dns, Fetch, new CancellationToken(true)).GetAwaiter().GetResult() == null &&
            queries == 1, "cancel before DNS");
        using var cancel = new CancellationTokenSource();
        var pending = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = TitleResolver.Resolve(request, _ => pending.Task, Fetch, cancel.Token);
        cancel.Cancel();
        pending.SetResult([publicV4]);
        Check(work.GetAwaiter().GetResult() == null && connects == 1, "cancel between DNS and TLS");

        CheckTitleResponses();
    }

    private static void CheckTitleStorage(string folder)
    {
        const string url = "https://gallery.example.org/pen";
        const string title = "OC-WIN-Title-Private 湖畔";
        using (var store = new History(folder))
        {
            var original = store.Add(Text(url));
            Check(!store.Settings.FetchLinkTitles && !store.ApplyLinkTitle(original, title, default), "title lookup disabled on first launch");
            var prefs = store.Settings.Clone();
            prefs.FetchLinkTitles = true;
            store.Save(prefs);
            Check(!store.ApplyLinkTitle(original, title, new CancellationToken(true)), "queued lookup can be cancelled");
            prefs.Paused = true;
            store.Save(prefs);
            Check(!store.ApplyLinkTitle(original, title, default), "pause before completion");
            prefs.Paused = false;
            prefs.Rules = [new Exclusion(ExclusionField.Text, Comparison.Contains, "湖畔")];
            store.Save(prefs);
            Check(!store.ApplyLinkTitle(original, title, default), "remote metadata honors local text exclusions");
            prefs.Rules = [];
            store.Save(prefs);
            store.Rename(original.Id, "我的标题");
            Check(!store.ApplyLinkTitle(original, title, default) && store.Items.Single().Title == "我的标题", "manual title wins");
            Fails<InvalidOperationException>(() => store.Rename(original, "过时的标题"), "reject concurrent manual rename");
            store.Rename(original.Id, "");
            var updated = store.Add(new Entry(original.With(time: original.CopiedUtc.AddSeconds(1))));
            Check(updated.Id == original.Id && !store.ApplyLinkTitle(original, title, default), "stale capture time rejected");
            store.Pin(updated.Id);
            Check(store.ApplyLinkTitle(updated, "  " + title + "  ", default), "metadata applied to matching capture");
            var result = store.Items.Single();
            Check(result.Title == title && result.Text == url && result.Pinned && result.Digest == updated.Digest &&
                result.CopiedUtc == updated.CopiedUtc && result.Cost == updated.Cost, "only title changes");
            Check(store.ConvertSelection([original.Id], OutputFormat.WebTitles, default) == title + "\r\n" + url &&
                store.ConvertSelection([original.Id], OutputFormat.Markdown, default).Contains("湖畔"), "title available in output formats");
            var removed = store.Add(Text("https://example.com/deleted"));
            store.Delete(removed.Id);
            Check(!store.ApplyLinkTitle(removed, title, default) && store.Items.Length == 1, "pending result cannot resurrect deleted link");
        }
        using (var reopened = new History(folder))
            Check(reopened.Settings.FetchLinkTitles && !reopened.Settings.LoadWebPages && reopened.Items.Single().Title == title,
                "encrypted lookup preference independent of preview loading");
        var bytes = File.ReadAllBytes(Path.Combine(folder, "history.sqlite"));
        Check(!Encoding.ASCII.GetString(bytes).Contains("OC-WIN-Title-Private") &&
            !Encoding.Unicode.GetString(bytes).Contains("OC-WIN-Title-Private"), "no plaintext title in database");
    }

    private sealed class SmallReads(byte[] contents) : MemoryStream(contents)
    {
        public override Task<int> ReadAsync(byte[] data, int index, int amount, CancellationToken token) =>
            base.ReadAsync(data, index, Math.Min(amount, 7), token);
    }

    private static void CheckTitleResponses()
    {
        const string html = "HTTP/1.0 200 OK\r\nContent-Type: text/html; charset=UTF-8\r\n\r\n";
        const string good = "<title>远山 &amp; 湖畔</title>";
        static string? Read(string data, Encoding? encoding = null)
        {
            using var input = new SmallReads((encoding ?? Encoding.UTF8).GetBytes(data));
            var result = TitleResponse.Read(input, default).GetAwaiter().GetResult();
            if (input.Position > TitleResponse.Limit) throw new InvalidDataException("unbounded body read");
            return result;
        }
        Check(Read(html + "<html><head><!-- <title>bad</title> --><script>'<title>JS</title>';</script>" +
            "<noscript><title>bad</title></noscript><template><title>bad</title></template><style>.x{}</style>" +
            "<meta data-test='x > <title>sample</title>'><TiTlE data-x='>'>\n  湖畔&#32;&mdash;  远山 &amp; \u202e 🌿  </TitLE></head>") ==
            "湖畔 — 远山 & 🌿", "only decode the real head title and remove bidi controls");
        Check(Read(html + good) == "远山 & 湖畔" && Read(html + good + new string('x', 80000)) == "远山 & 湖畔",
            "accept prefix before EOF");
        Check(Read(html.Replace("UTF-8", "'GB2312'") + good, Encoding.GetEncoding(936)) == "远山 & 湖畔",
            "declared Chinese encoding");
        string chunks = "HTTP/1.1 200 OK\r\nContent-Type: application/xhtml+xml\r\nTransfer-Encoding: chunked\r\n\r\n";
        Check(Read(chunks + "4\r\n<tit\r\nb;meta=1\r\nle>Lake</ti\r\n4\r\ntle>\r\n0\r\n\r\n") == "Lake", "chunked head split inside a tag");
        foreach (string sample in new[] {
            html.Replace("200", "302") + good, html.Replace("200", "404") + good, html.Replace("text/html", "text/plain") + good,
            html.Replace("UTF-8", "UTF-7") + good, html.Replace("UTF-8", "unknown-charset") + good,
            html.Replace("OK", "OK\r\nContent-Encoding: gzip") + good, html.Replace("OK", "OK\r\nContent-Length: 1") + good,
            html.Replace("OK", "OK\r\nContent-Type: text/plain") + good, html.Replace("OK", "OK\r\nX: " + new string('a', 8200)) + good,
            chunks + "ZZ\r\n" + good, chunks + "2\r\nbad" + good, html + "<body>" + good, html + "</head>" + good, html + "<" ,
            html + "<!--" + good, html + "<script>" + good, html + "<style>" + good, html + "<title> \t\u202e\u0001</title>",
            html + "<title>" + new string('x', 4097) + "</title>", html + new string('a', 65536) + good })
            Check(Read(sample) == null, "reject malformed, non-HTML or excessive responses");
        Check(TitleResponse.Clean(new string('湖', 119) + "🌿后缀") == new string('湖', 119) &&
            TitleResponse.Clean("  云 \t\u061c\u0001\n 山 \u200f  ") == "云 山", "120-unit limit without splitting surrogate pairs");
    }
}
