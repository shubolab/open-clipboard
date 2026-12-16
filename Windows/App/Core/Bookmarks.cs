using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Text;

namespace OpenClipboard.Core;

[DataContract]
internal sealed class Bookmark(string address, string title, string? description = "")
{
    [DataMember] public string Address { get; private set; } = address;
    [DataMember] public string Title { get; private set; } = title;
    // An absent field marks pre-description groups for one local reindex.
    [DataMember(EmitDefaultValue = false)] private string? Note { get; set; } = description;
    internal bool Indexed => Note != null;
    internal string Description => Note ?? "";
    internal string Plain => (Title != "" && Title != Address ? Title + "\r\n" : "") +
        (Description != "" ? Description + "\r\n" : "") + Address;
    private const int MaxIndex = 32 * 1024;

    internal static bool ValidAddress(string value) => value.Length is > 0 and <= 8192 &&
        (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
         value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
        !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '"' or '<' or '>' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) &&
        Encoding.UTF8.GetByteCount(value) <= 8192 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.UserInfo == "" && uri.Host != "";

    internal static Bookmark[] Validated(Bookmark[] values)
    {
        if (values.Length > 128) return [];
        int size = 0;
        static bool Bad(string label) => label.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        foreach (var item in values)
        {
            if (item?.Address == null || item.Title == null || !ValidAddress(item.Address) ||
                Bad(item.Title) || Bad(item.Description)) return [];
            size += Encoding.UTF8.GetByteCount(item.Address) + Encoding.UTF8.GetByteCount(item.Title) +
                Encoding.UTF8.GetByteCount(item.Description);
            if (size > MaxIndex) return [];
        }
        return values;
    }

    internal static Bookmark[] For(Clip clip) => clip.BlockedLink ? [] : clip.Bookmarks.Length != 0 ? clip.Bookmarks :
        TextOutput.Links(clip.Text).Select(address => new Bookmark(address, "")).ToArray();
}

internal sealed partial class StyledText
{
    // Never inspect the CF_HTML document around the copied fragment. A
    // bookmark group must account for the entire plain-text selection, in
    // order, without unrelated prose, unsafe URLs or missing anchors.
    internal static Bookmark[] ReadBookmarks(string plain, byte[] data, out bool conflict)
    {
        conflict = false;
        if (data.Length < 6 || data.Length > TextFormats.Limit + 5) return [];
        try
        {
            int bytes = BitConverter.ToInt32(data, 1);
            if (bytes <= 0) return [];
            // A compatibility string can be just the first URL of a larger
            // selection. Do not open or fetch it if we cannot verify the group.
            conflict = true;
            if (bytes > 128 * 1024 || plain.Length > 32768) return [];
            var (html, _) = TextFormats.Unpack(data);
            if (TextFormats.Fragment(html) is not byte[] raw) return [];
            string fragment = new UTF8Encoding(false, true).GetString(raw);
            int anchors = 0;
            for (int pos = 0; (pos = fragment.IndexOf("<a", pos, StringComparison.OrdinalIgnoreCase)) >= 0;)
            {
                pos += 2;
                if (pos < fragment.Length && (char.IsWhiteSpace(fragment[pos]) || fragment[pos] is '>' or '/') && ++anchors > 1)
                    break;
            }
            conflict = anchors > 1;
            if (anchors == 0) return [];
            var probe = new BookmarkProbe();
            string text = ParseHtml(fragment, probe).Text;
            var links = probe.Finish(plain, text);
            if (links.Length > 1) conflict = false;
            return conflict ? [] : links;
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException) { return []; }
    }

    private sealed class BookmarkProbe
    {
        private readonly List<(int Start, int End, string Address, string Title)> anchors = [];
        private string? href;
        private string hint = "";
        private int start;

        internal void Start(int position, IEnumerable<(string Key, string Value)> attributes)
        {
            if (href != null || anchors.Count >= 128) throw new InvalidDataException();
            start = position;
            hint = "";
            foreach (var (key, value) in attributes)
            {
                if (key == "title") hint = Clean(WebUtility.HtmlDecode(value));
                if (key != "href") continue;
                if (href != null) throw new InvalidDataException();
                href = WebUtility.HtmlDecode(value);
                if (!Bookmark.ValidAddress(href)) throw new InvalidDataException();
            }
            if (href == null) throw new InvalidDataException();
        }

        internal void End(int position)
        {
            if (href == null || start == position) throw new InvalidDataException();
            anchors.Add((start, position, href, hint));
            href = null;
        }

        private static string Clean(string value) =>
            string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        internal Bookmark[] Finish(string plain, string text)
        {
            if (href != null || anchors.Count == 0) return [];
            var source = TextOutput.Links(plain);
            if (source.Length != 0 && (source.Length != anchors.Count ||
                !source.SequenceEqual(anchors.Select(a => a.Address), StringComparer.Ordinal))) return [];
            int cursor = 0;
            var links = new List<Bookmark>();
            var labels = new List<string>();
            foreach (var anchor in anchors)
            {
                if (cursor > anchor.Start || !string.IsNullOrWhiteSpace(text.Substring(cursor, anchor.Start - cursor))) return [];
                string caption = Clean(text.Substring(anchor.Start, anchor.End - anchor.Start));
                if (caption.Length == 0 || (caption.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    caption.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) && caption != anchor.Address) return [];
                labels.Add(caption);
                string label = caption == anchor.Address ? anchor.Title : caption;
                // A browser tooltip can describe a group member independently of
                // its visible caption. Never treat a conflicting URL as a comment.
                var hint = anchor.Title;
                var description = anchors.Count > 1 && hint != label && hint != anchor.Address &&
                    !hint.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !hint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? hint : "";
                links.Add(new Bookmark(anchor.Address, label, description));
                cursor = anchor.End;
            }
            if (!string.IsNullOrWhiteSpace(text.Substring(cursor))) return [];
            if (source.Length == 0 && Clean(plain) != string.Join(" ", labels) && Clean(plain) != Clean(text)) return [];
            return Bookmark.Validated(links.ToArray());
        }
    }
}
