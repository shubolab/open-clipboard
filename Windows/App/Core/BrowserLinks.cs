using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    // Each list is positional. A missing title or an invalid URL invalidates
    // the representation; never turn the first compatibility URL into a group.
    internal static Bookmark[] ReadLinks(byte[] bytes, CancellationToken token = default)
    {
        if (bytes.Length > BrowserLinks.Limit || Parse(bytes, token, out bool cut) is not List<object> values ||
            cut || values.Count != 2 || values[0] is not List<object> urls || values[1] is not List<object> names ||
            urls.Count != names.Count || urls.Count is 0 or > 128) return [];
        var result = new Bookmark[urls.Count];
        int left = BrowserLinks.Limit;
        for (int i = 0; i < urls.Count; ++i)
        {
            if (urls[i] is not string url || names[i] is not string name) return [];
            left -= Utf8.GetByteCount(url) + Utf8.GetByteCount(name);
            if (left < 0 || BrowserLinks.TryLink(url, name) is not Bookmark member) return [];
            result[i] = member;
        }
        return Bookmark.Validated(result);
    }
}

internal static class BrowserLinks
{
    internal const int Limit = 32768;
    internal const string Title = "public.url-name";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static Bookmark? TryLink(string address, string title)
    {
        if (WebAddress.Parse(address) == null || title.Length > Limit || title.IndexOf('\0') >= 0) return null;
        string label = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (label == address) label = "";
        if (label.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            label.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        return new Bookmark(address, label);
    }

    internal static Bookmark[] ReadUris(byte[] bytes)
    {
        if (bytes.Length is 0 or > Limit) return [];
        try
        {
            var result = new List<Bookmark>();
            string body = Utf8.GetString(bytes).TrimStart('\uFEFF').TrimEnd('\0');
            if (body.IndexOf('\0') >= 0) return [];
            foreach (var line in body.Split(['\n', '\r']))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                if (result.Count >= 128 || TryLink(line, "") is not Bookmark link) return [];
                result.Add(link);
            }
            return Bookmark.Validated(result.ToArray());
        }
        catch (DecoderFallbackException) { return []; }
    }

    private static bool Matches(Bookmark[] left, Bookmark[] right) => left.Length == right.Length &&
        left.Zip(right, (a, b) => a.Address == b.Address && a.Title == b.Title).All(ok => ok);

    internal static (string Text, byte[]? Html)? Windows(Bookmark[] links)
    {
        if (links.Length == 0 || Bookmark.Validated(links).Length != links.Length) return null;
        string text = string.Join("\r\n", links.Select(b => b.Address));
        if (links.Length == 1 && links[0].Title.Length == 0) return (text, null);
        string fragment = string.Join("<br>", links.Select(b => "<a href=\"" + WebUtility.HtmlEncode(b.Address) + "\">" +
            WebUtility.HtmlEncode(b.Title == "" ? b.Address : b.Title) + "</a>"));
        var html = TextFormats.Html(Utf8.GetBytes(fragment));
        if (html == null || html.Length > 128 * 1024) return null;
        // Use the same link metadata that a later reload, edit or restore
        // will see. Reject any partial or ambiguous conversion now.
        if (!Matches(Entry.FromText(text, "", html, null).Item.Bookmarks, links)) return null;
        return (text, html);
    }

    internal static Entry? Imported(Bookmark[] links, string source, string? plain, byte[]? html, byte[]? rtf)
    {
        if (links.Length == 0) return null;
        // An export from Windows carries the exact selection and original
        // HTML as well. Keep both, including tooltips, if they match the list.
        if (html != null && !string.IsNullOrWhiteSpace(plain) && plain!.Length <= Clip.MaxText && !plain.Contains('\0'))
        {
            var original = Entry.FromText(plain, source, TextFormats.Html(html), rtf);
            if (Matches(original.Item.Bookmarks, links)) return original;
        }
        return Windows(links) is { } value ? Entry.FromText(value.Text, source, value.Html, null) : null;
    }

    // Use the in-box XML writer. No object archive, native framework or
    // URL dereference is needed to exchange paired arrays with WebKit.
    internal static byte[]? Encode(Bookmark[] links)
    {
        if (links.Length < 2 || Bookmark.Validated(links).Length != links.Length) return null;
        // HTML may contain Unicode noncharacters that XML 1.0 disallows.
        // Keep the ordinary HTML + text representations in that case.
        try
        {
            foreach (var link in links)
            {
                XmlConvert.VerifyXmlChars(link.Address);
                XmlConvert.VerifyXmlChars(link.Title);
            }
        }
        catch (XmlException) { return null; }
        using var stream = new MemoryStream();
        using (var xml = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = Utf8, OmitXmlDeclaration = true }))
        {
            xml.WriteStartElement("plist");
            xml.WriteAttributeString("version", "1.0");
            xml.WriteStartElement("array");
            foreach (bool titles in new[] { false, true })
            {
                xml.WriteStartElement("array");
                foreach (var link in links) xml.WriteElementString("string", titles ? link.Title : link.Address);
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return stream.Length <= Limit ? stream.ToArray() : null;
    }
}
