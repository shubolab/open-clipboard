using System;
using System.Linq;
using System.Text;

namespace OpenClipboard.Core;

// Copy the bytes while the provider is available. Parse them only after
// closing the clipboard or returning from Drop. File references from another
// system never become shell objects, local file paths or preview requests.
internal sealed class PasteboardReference(string type, byte[] data, byte[]? title)
{
    internal const string Link = "public.url", File = "public.file-url";
    internal bool IsFile => type != Link;
    internal long Size => data.Length + (long)(title?.Length ?? 0);

    internal (string Text, byte[]? Html, string[]? Paths)? Resolve()
    {
        if (type == Link)
        {
            if (TextRepresentations.Decode(Link, data) is not { } address ||
                WebAddress.Parse(address) == null) return null;
            string? name = title == null ? null : TextRepresentations.Decode(BrowserLinks.Title, title);
            if (name != null && BrowserLinks.TryLink(address, name) is { Title.Length: > 0 } entry &&
                BrowserLinks.Windows([entry]) is { } pair)
                return (pair.Text, pair.Html, null);
            return (address, null, null);
        }

        string? plain = type switch
        {
            PropertyList.FileNames => PropertyList.FileListText(data),
            File => LocalPath(TextRepresentations.Decode(File, data)),
            _ => null
        };
        if (string.IsNullOrEmpty(plain)) return null;
        var paths = plain!.Split(["\r\n"], StringSplitOptions.None);
        if (paths.Length > Clip.MaxFiles || paths.Any(p => p.Any(char.IsControl) ||
            p.IndexOfAny(['\u2028', '\u2029']) >= 0)) return null;
        return (plain, null, paths);
    }

    private static string? LocalPath(string? url)
    {
        if (url == null || url.Length > 32768 || url.IndexOfAny(['\\', '?', '#']) >= 0) return null;
        const StringComparison mode = StringComparison.OrdinalIgnoreCase;
        int start = url.StartsWith("file:///", mode) ? "file://".Length :
            url.StartsWith("file://localhost/", mode) ? "file://localhost".Length : -1;
        if (start < 0) return null;
        // Decode once and reject invalid UTF-8. Uri.UnescapeDataString
        // silently leaves malformed escapes inside an otherwise valid path.
        var utf8 = new UTF8Encoding(false, true);
        var bytes = utf8.GetBytes(url.Substring(start));
        int length = 0;
        for (int i = 0; i < bytes.Length; ++i)
        {
            if (bytes[i] != '%') bytes[length++] = bytes[i];
            else
            {
                if (i + 2 >= bytes.Length || !Uri.IsHexDigit((char)bytes[i + 1]) || !Uri.IsHexDigit((char)bytes[i + 2])) return null;
                bytes[length++] = (byte)(Uri.FromHex((char)bytes[i + 1]) * 16 + Uri.FromHex((char)bytes[i + 2]));
                i += 2;
            }
        }
        try
        {
            string path = utf8.GetString(bytes, 0, length);
            return path.StartsWith("//", StringComparison.Ordinal) || path.IndexOf('\\') >= 0 || path.Any(char.IsControl)
                ? null : path;
        }
        catch (DecoderFallbackException) { return null; }
    }
}
