using System;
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
        html = Normalize(html, "Version:");
        rtf = Normalize(rtf, @"{\rtf");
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
            int first = Offset(header, "StartFragment:");
            int last = Offset(header, "EndFragment:");
            if (first < 0 || last <= first || last > end) return null;
        }
        Array.Resize(ref bytes, end + 1);
        return bytes;
    }

    private static int Offset(string header, string field)
    {
        int index = header.IndexOf(field, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return -1;
        int start = index + field.Length;
        int end = header.IndexOfAny(['\r', '\n'], start);
        if (end <= start) return -1;
        return int.TryParse(header.Substring(start, end - start), out int n) ? n : -1;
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
