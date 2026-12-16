using System;
using System.Linq;
using System.Net;
using System.Text;

namespace OpenClipboard.Core;

// Automatic fetching at capture is intentionally narrower than interactive
// browsing. Never strip a query, fragment, user name or port and guess a URL.
internal sealed class TitleRequest
{
    internal string Host { get; }
    internal string Path { get; }

    private TitleRequest(string host, string path) { Host = host; Path = path; }

    internal static TitleRequest? For(Clip clip)
    {
        if (clip.Kind != Kind.Link || clip.Sample || clip.Hidden || clip.Title != "" ||
            clip.Text.Length > 8192 || clip.Bookmarks.Length > 1) return null;
        string original = clip.Text.Trim();
        if (clip.Bookmarks.Length == 1 && (clip.Bookmarks[0].Address != original || clip.Bookmarks[0].Title != "")) return null;
        return Parse(original);
    }

    internal static TitleRequest? Parse(string value)
    {
        if (value.Length > 768 || Encoding.UTF8.GetByteCount(value) > 768 ||
            value.IndexOfAny(['?', '#']) >= 0 || WebAddress.Parse(value) is not Uri uri || !WebAddress.Automatic(uri))
            return null;
        string host = uri.IdnHost.ToLowerInvariant();
        if (host.Length > 253 || host.EndsWith(".", StringComparison.Ordinal)) return null;
        var labels = host.Split('.');
        var suffix = labels[labels.Length - 1];
        if (suffix.Length < 2 || suffix[0] is < 'a' or > 'z' ||
            labels.Any(label => label.Length is < 1 or > 63 || label[0] == '-' || label[label.Length - 1] == '-' ||
                label.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')))) return null;
        const int start = 8; // https:// is required above, including both slashes
        int slash = value.IndexOf('/', start);
        string raw = value.Substring(start, (slash == -1 ? value.Length : slash) - start);
        if (!raw.Equals(host, StringComparison.OrdinalIgnoreCase) && !raw.Equals(host + ":443", StringComparison.OrdinalIgnoreCase)) return null;

        string path = uri.AbsolutePath;
        if (path.Length > 2304 || !path.StartsWith("/", StringComparison.Ordinal) || path.Any(c => c < 33 || c > 126)) return null;
        if (slash >= 0 && !SafePath(value.Substring(slash)) || !SafePath(path)) return null;
        return new TitleRequest(host, path);
    }

    private static bool SafePath(string path)
    {
        for (int i = 0; i < path.Length; ++i)
            if (path[i] == '%' && (i + 2 >= path.Length || !Uri.IsHexDigit(path[i + 1]) || !Uri.IsHexDigit(path[i + 2])))
                return false;
        string decoded = Uri.UnescapeDataString(path);
        return !decoded.StartsWith("//", StringComparison.Ordinal) && !decoded.Any(c => char.IsControl(c) || c == '\\');
    }

    internal byte[] Headers() => Encoding.ASCII.GetBytes(
        $"GET {Path} HTTP/1.0\r\nHost: {Host}\r\nAccept: text/html, application/xhtml+xml\r\n" +
        "Accept-Encoding: identity\r\nConnection: close\r\n\r\n");

    // Treat a mixed public/private DNS answer as entirely ineligible. Keep
    // the address object that was checked for the ensuing TCP connection.
    internal static IPAddress? Select(IPAddress[] addresses)
    {
        if (addresses.Length == 0 || !addresses.All(Public)) return null;
        return addresses[0];
    }

    private static bool Public(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        int a = bytes[0], b = bytes[1], c = bytes[2];
        if (bytes.Length == 4)
        {
            if (a is 0 or 10 or 127 or >= 224) return false;
            return a switch
            {
                100 => b is < 64 or > 127,
                169 => b != 254,
                172 => b is < 16 or > 31,
                192 => !(b == 168 || b == 0 && c is 0 or 2 || b == 88 && c == 99),
                198 => !(b is 18 or 19 || b == 51 && c == 100),
                203 => !(b == 0 && c == 113),
                _ => true
            };
        }
        if (bytes.Length != 16 || (a & 0xe0) != 0x20 || address.ScopeId != 0) return false;
        if (a == 0x20 && b == 2) return false;
        if (a == 0x20 && b == 1) return c >= 2 && !(c == 0x0d && bytes[3] == 0xb8);
        return !(a == 0x3f && b >= 0xf0);
    }
}
