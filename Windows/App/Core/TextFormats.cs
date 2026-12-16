using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenClipboard.Core;

// Keep the original clipboard bytes. CF_HTML offsets count bytes, and an RTF
// producer may specify a different code page. Neither format is rendered here.
internal static class TextFormats
{
    public const int Limit = 2 * 1024 * 1024;

    public static byte[]? Pack(byte[]? html, byte[]? rtf)
    {
        html = NormalizeHtml(html);
        rtf = NormalizeRtf(rtf);
        if ((html?.Length ?? 0) + (rtf?.Length ?? 0) > Limit) rtf = null;
        if (html == null && rtf == null) return null;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)1);
        writer.Write(html?.Length ?? 0);
        if (html != null) writer.Write(html);
        if (rtf != null) writer.Write(rtf);
        return stream.ToArray();
    }

    internal static byte[]? NormalizeHtml(byte[]? html) => Normalize(html, "Version:");
    internal static byte[]? NormalizeRtf(byte[]? rtf) => Normalize(rtf, @"{\rtf");

    private static byte[]? Normalize(byte[]? bytes, string prefix)
    {
        if (bytes == null || bytes.Length > Limit + 16 || bytes.Length <= prefix.Length ||
            !Encoding.ASCII.GetString(bytes, 0, prefix.Length).Equals(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        // Discard allocator padding. Unsupported binary RTF with embedded
        // nulls must fall back to text, never replay a truncated document.
        int end = Array.IndexOf(bytes, (byte)0);
        if (end < 0) end = bytes.Length;
        if (end <= prefix.Length || end >= Limit) return null;
        if (prefix[0] == '{')
        {
            int last = end - 1;
            while (last > 0 && bytes[last] is 9 or 10 or 13 or 32) last--;
            if (bytes[last] != '}') return null;
        }
        else
        {
            string header = Encoding.ASCII.GetString(bytes, 0, Math.Min(end, 1024));
            int first = Offset(header, "StartFragment:", out int firstLine);
            int last = Offset(header, "EndFragment:", out int lastLine);
            int content = Offset(header, "StartHTML:");
            if (first <= Math.Max(firstLine, lastLine) || first < content || last <= first || last > end) return null;
        }
        Array.Resize(ref bytes, end + 1);
        return bytes;
    }

    private static int Offset(string header, string field) => Offset(header, field, out _);

    private static int Offset(string header, string field, out int lineEnd)
    {
        lineEnd = -1;
        int index = header.IndexOf(field, StringComparison.OrdinalIgnoreCase);
        if (index < 0 || index > 0 && header[index - 1] is not ('\r' or '\n')) return -1;
        int start = index + field.Length;
        lineEnd = header.IndexOfAny(['\r', '\n'], start);
        if (lineEnd <= start) return -1;
        return int.TryParse(header.Substring(start, lineEnd - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;
    }

    // Windows uses byte indices in a CF_HTML header. AppKit exchanges the
    // HTML itself. Keep the selection separate from any browser SourceURL.
    public static byte[]? Fragment(byte[]? html)
    {
        if (html == null || html.Length > Limit) return null;
        string header = Encoding.ASCII.GetString(html, 0, Math.Min(1024, html.Length));
        int first = Offset(header, "StartFragment:"), last = Offset(header, "EndFragment:");
        if (first < 0 || last <= first || last > html.Length) return null;
        byte[] result = new byte[last - first];
        Buffer.BlockCopy(html, first, result, 0, result.Length);
        return result;
    }

    public static byte[]? Html(byte[]? fragment)
    {
        if (fragment == null || fragment.Length == 0 || fragment.Length > Limit || Array.IndexOf(fragment, (byte)0) >= 0)
            return null;
        try { new UTF8Encoding(false, true).GetCharCount(fragment); }
        catch (DecoderFallbackException) { return null; }
        return WriteHtml(fragment.Length, (buffer, start) => fragment.CopyTo(buffer, start), Limit);
    }

    // Outbound-only CF_HTML. Fill the final buffer directly, including when
    // embedded pictures exceed the 2 MiB inbound text-format budget.
    internal static byte[]? WriteHtml(int length, Action<byte[], int> write, int limit)
    {
        if (length <= 0 || length > limit) return null;
        const string template = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string before = "<html><body><!--StartFragment-->", after = "<!--EndFragment--></body></html>";
        int start = string.Format(CultureInfo.InvariantCulture, template, 0, 0, 0, 0).Length;
        int first = start + before.Length, last = first + length, end = last + after.Length;
        if (end >= limit) return null;
        string header = string.Format(CultureInfo.InvariantCulture, template, start, end, first, last);
        var bytes = new byte[end + 1];
        Encoding.ASCII.GetBytes(header + before).CopyTo(bytes, 0);
        write(bytes, first);
        Encoding.ASCII.GetBytes(after).CopyTo(bytes, last);
        return bytes;
    }

    public static (byte[]? Html, byte[]? Rtf) Unpack(byte[] data)
    {
        if (data.Length is <= 5 or > Limit + 5 || data[0] != 1) throw new InvalidDataException();
        int html = BitConverter.ToInt32(data, 1);
        if (html < 0 || html > data.Length - 5) throw new InvalidDataException();
        int rtf = data.Length - 5 - html;
        using var stream = new MemoryStream(data, 5, data.Length - 5);
        using var reader = new BinaryReader(stream);
        return (html == 0 ? null : reader.ReadBytes(html), rtf == 0 ? null : reader.ReadBytes(rtf));
    }
}
