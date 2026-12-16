using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpenClipboard.Core;

// Small prefix reader for a single, uncompressed HTTP/1.x response. No
// redirects, cookie jar, cache, scripting, browser profile or subresources.
internal static class TitleResponse
{
    internal const int Limit = 65536;
    private const int MaxHeader = 8192;

    internal static async Task<string?> Read(Stream stream, CancellationToken token)
    {
        var buffer = new byte[Limit];
        int count = 0, next = 0;
        while (count < buffer.Length)
        {
            token.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer, count, Math.Min(4096, buffer.Length - count), token).ConfigureAwait(false);
            count += read;
            // Bound rescanning even with a stream returning one byte at a time.
            if (read > 0 && count < next && count < Limit) continue;
            string? title = Parse(buffer, count, out bool done);
            if (title != null || done || read == 0) return title;
            next = count + 512;
        }
        return null;
    }

    private static string? Parse(byte[] bytes, int count, out bool done)
    {
        done = false;
        string header = Encoding.ASCII.GetString(bytes, 0, Math.Min(count, MaxHeader));
        int end = header.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0) { done = count >= MaxHeader; return null; }
        done = true;
        var lines = header.Substring(0, end).Split(["\r\n"], StringSplitOptions.None);
        string[] status = lines[0].Split(' ');
        if (status.Length < 2 || status[0] is not ("HTTP/1.1" or "HTTP/1.0") || status[1] != "200") return null;
        string? content = null, transfer = null, compression = null;
        long? length = null;
        foreach (string line in lines.Skip(1))
        {
            int split = line.IndexOf(':');
            if (split < 1 || line.Take(split).Any(c => c <= ' ' || c >= 127)) return null;
            string value = line.Substring(split + 1).Trim().ToLowerInvariant();
            switch (line.Substring(0, split).ToLowerInvariant())
            {
                case "content-type": if (content != null) return null; content = value; break;
                case "transfer-encoding": if (transfer != null) return null; transfer = value; break;
                case "content-encoding": if (compression != null) return null; compression = value; break;
                case "content-length":
                    if (length != null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long size)) return null;
                    length = size;
                    break;
            }
        }
        if (content == null || compression is not (null or "identity") || transfer is not (null or "identity" or "chunked") ||
            transfer == "chunked" && length != null) return null;
        string[] types = content.Split(';');
        if (types[0].Trim() is not ("text/html" or "application/xhtml+xml")) return null;
        Encoding encoding = Encoding.UTF8;
        foreach (string parameter in types.Skip(1))
        {
            int equals = parameter.IndexOf('=');
            if (equals < 0 || parameter.Substring(0, equals).Trim() != "charset") continue;
            string name = parameter.Substring(equals + 1).Trim(' ', '\'', '"', '\t');
            if (name.Length is 0 or > 48) return null;
            try { encoding = Encoding.GetEncoding(name); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { return null; }
            if (encoding.CodePage == 65000) return null; // UTF-7
            break;
        }
        int start = end + 4;
        int available = count - start;
        if (transfer == "chunked")
        {
            var chunks = Chunks(bytes, start, count, out done);
            if (chunks == null) return null;
            bytes = chunks;
            start = 0;
            available = bytes.Length;
        }
        else
        {
            done = length != null && available >= length;
            if (done) available = (int)length!.Value;
        }
        string body = encoding.GetString(bytes, start, available);
        return Html(body, ref done);
    }

    private static byte[]? Chunks(byte[] data, int start, int end, out bool done)
    {
        done = true;
        using var output = new MemoryStream();
        int i = start;
        while (i < end)
        {
            int stop = Array.IndexOf(data, (byte)'\r', i, end - i);
            if (stop < 0 || stop + 1 >= end) break;
            if (stop <= i || stop - i > 256 || data[stop + 1] != '\n') return null;
            string line = Encoding.ASCII.GetString(data, i, stop - i);
            int extension = line.IndexOf(';');
            if (extension >= 0) line = line.Substring(0, extension);
            if (!long.TryParse(line, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long size) || size < 0)
                return null;
            if (size == 0) return output.ToArray();
            i = stop + 2;
            int take = (int)Math.Min(size, end - i);
            output.Write(data, i, take);
            i += take;
            if (take < size || i + 1 >= end) break;
            if (data[i] != '\r' || data[i + 1] != '\n') return null;
            i += 2;
        }
        done = false;
        return output.ToArray();
    }

    // Read only the title in the document head. Skip comments, quoted
    // attributes and inert/raw elements without constructing a DOM.
    private static string? Html(string html, ref bool done)
    {
        int cursor = 0;
        while (cursor < html.Length)
        {
            int open = html.IndexOf('<', cursor);
            if (open < 0) break;
            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                if (end < 0) return null;
                cursor = end + 3;
                continue;
            }
            int index = open + 1;
            if (index < html.Length && html[index] == '/') ++index;
            while (index < html.Length && !char.IsWhiteSpace(html[index]) && html[index] is not ('>' or '/')) ++index;
            string tag = html.Substring(open + 1, index - open - 1).ToLowerInvariant();
            if (tag is "body" or "/head") { done = true; return null; }
            char quote = '\0';
            for (; index < html.Length; ++index)
            {
                char c = html[index];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c is '\'' or '"') quote = c;
                else if (c == '>') break;
            }
            if (index >= html.Length) return null;
            cursor = index + 1;
            if (tag is not ("title" or "script" or "style" or "template" or "noscript" or "textarea" or "svg")) continue;
            int next = cursor;
            while (true)
            {
                int close = html.IndexOf("</" + tag, next, StringComparison.OrdinalIgnoreCase);
                if (close < 0) return null;
                next = close + tag.Length + 2;
                while (next < html.Length && char.IsWhiteSpace(html[next])) next++;
                if (next >= html.Length) return null;
                if (html[next] != '>') continue;
                if (tag == "title")
                {
                    done = true;
                    return close - cursor > 4096 ? null : Clean(WebUtility.HtmlDecode(html.Substring(cursor, close - cursor)));
                }
                cursor = next + 1;
                break;
            }
        }
        return null;
    }

    internal static string? Clean(string title)
    {
        var output = new StringBuilder(120);
        bool space = false;
        for (int i = 0; i < title.Length && i < 4096; ++i)
        {
            char c = title[i];
            if (char.IsWhiteSpace(c)) { space = output.Length > 0; continue; }
            if (char.IsControl(c) || c == '\ufffd' || c is '\u061c' or '\u200e' or '\u200f' or
                >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') continue;
            int size = char.IsSurrogatePair(title, i) ? 2 : 1;
            if (size == 1 && char.IsSurrogate(c)) continue;
            if (output.Length + size + (space ? 1 : 0) > 120) break;
            if (space) output.Append(' ');
            space = false;
            output.Append(title, i, size);
            i += size - 1;
        }
        return output.Length == 0 ? null : output.ToString();
    }
}
