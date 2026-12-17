using System;
using System.Text;
using System.IO;
using System.Xml;

namespace OpenClipboard.Core;

// Explicit clipboard names only. The original format list remains available
// to the inspector and exclusion rules. Never sniff arbitrary private blobs.
internal static class TextRepresentations
{
    private static readonly string[] OtherPlain =
        ["public.text", "public.utf16-plain-text", "public.utf16-external-plain-text", "public.plain-text"];
    internal static readonly string[] MacPlain = ["public.utf8-plain-text", .. OtherPlain];
    internal static readonly string[] Utf8Names =
        ["text/plain", "UTF8_STRING", "text/plain;charset=utf-8", "text/plain; charset=utf-8", "public.utf8-plain-text"];
    internal static readonly string[] Plain =
        [.. Utf8Names, .. OtherPlain];
    internal static readonly string[] Html = ["text/html", "text/html;charset=utf-8", "text/html; charset=utf-8", "public.html"];
    internal static readonly string[] Rtf = ["text/rtf", "application/rtf", "public.rtf"];

    internal static bool Matches(string[] names, string name) =>
        Array.Exists(names, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static readonly UnicodeEncoding Little = new(false, false, true), Big = new(true, false, true);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static Encoding Codec(string type, byte[] data, bool preview = false)
    {
        const StringComparison match = StringComparison.OrdinalIgnoreCase;
        bool utf16 = type.Equals("public.utf16-plain-text", match) || type.Equals("public.utf16-external-plain-text", match);
        bool be = data.Length >= 2 && data[0] == 0xfe && data[1] == 0xff;
        bool bom = be || data.Length >= 2 && data[0] == 0xff && data[1] == 0xfe;
        if (utf16 || bom && (type.Equals("public.plain-text", match) || type.Equals("public.text", match) ||
            type.Equals(BrowserLinks.Title, match)))
            return preview ? (be ? Encoding.BigEndianUnicode : Encoding.Unicode) : be ? Big : Little;
        return preview ? Encoding.UTF8 : Utf8;
    }

    // A bare paragraph pasted into the middle of a contenteditable selection
    // can leave a trailing <br> in Chromium, despite looking like one line.
    // Only unwrap one unstyled block with inline children and a matching
    // plain representation. Preserve the exact bytes of its contents.
    internal static byte[] InlineFragment(byte[] fragment, string? plain)
    {
        if (string.IsNullOrEmpty(plain) || plain!.IndexOfAny(['\r', '\n']) >= 0 ||
            fragment.Length is < 8 or > TextFormats.Limit) return fragment;
        try
        {
            const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
            var utf8 = new UTF8Encoding(false, true);
            string html = utf8.GetString(fragment).Trim();
            int tag = html.StartsWith("<p>", cmp) && html.EndsWith("</p>", cmp) ? 3 :
                html.StartsWith("<div>", cmp) && html.EndsWith("</div>", cmp) ? 5 : 0;
            if (tag == 0 || html.Length <= 2 * tag + 1) return fragment;
            using var reader = XmlReader.Create(new StringReader(html), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = TextFormats.Limit
            });
            int offset = 0, nodes = 0;
            while (reader.Read())
            {
                if (reader.Depth > 32 || ++nodes > 65536) return fragment;
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.Depth > 0 && reader.Name.ToLowerInvariant() is not ("a" or "span" or "b" or
                        "strong" or "i" or "em" or "u" or "s" or "strike" or "del" or "code" or "font" or
                        "small" or "mark" or "sup" or "sub")) return fragment;
                }
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    string value = reader.Value;
                    if (offset + value.Length > plain.Length ||
                        string.CompareOrdinal(plain, offset, value, 0, value.Length) != 0) return fragment;
                    offset += value.Length;
                }
                else if (reader.NodeType != XmlNodeType.EndElement) return fragment;
            }
            return offset == plain.Length ? utf8.GetBytes(html.Substring(tag, html.Length - 2 * tag - 1)) : fragment;
        }
        catch (Exception e) when (e is XmlException or DecoderFallbackException) { return fragment; }
    }

    internal static string? Decode(string type, byte[] data)
    {
        try
        {
            string text = Codec(type, data).GetString(data).TrimStart('\uFEFF').TrimEnd('\0');
            return text.IndexOf('\0') < 0 ? text : null;
        }
        catch (DecoderFallbackException) { return null; }
    }
}
