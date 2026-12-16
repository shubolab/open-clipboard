using System;
using System.Linq;

namespace OpenClipboard.Core;

internal static class WebAddress
{
    internal static Uri? Parse(string? value)
    {
        if (value == null || !Bookmark.ValidAddress(value)) return null;
        var uri = new Uri(value);
        // Some syntactically valid Unicode host names cannot be converted
        // to an ASCII origin. Fail before showing or opening the address.
        try { if (uri.IdnHost.Length == 0) return null; }
        catch (Exception e) when (e is UriFormatException or ArgumentException) { return null; }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps ||
            uri.HostNameType == UriHostNameType.Basic || uri.Port == 0 ||
            uri.Authority.Length == 0 || uri.UserInfo.Length != 0) return null;
        // WebView2 navigates the escaped form. Do not silently change the
        // destination or open a partial record after normalizing a long IDN.
        return Bookmark.ValidAddress(uri.AbsoluteUri) ? uri : null;
    }

    // Opt-in background loading is limited to ordinary HTTPS site names.
    // Intranet names, literal IPs, local names and custom ports require F4.
    internal static bool Automatic(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.IsLoopback ||
            uri.HostNameType != UriHostNameType.Dns) return false;
        string host = uri.IdnHost.TrimEnd('.');
        if (!host.Contains(".") || host.Split('.').Any(piece => piece.Length == 0)) return false;
        string suffix = host.Substring(host.LastIndexOf('.') + 1);
        if (!suffix.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') ||
            suffix.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && suffix.Skip(2).All(Uri.IsHexDigit)) return false;
        return !new[] { "localhost", "local", "internal", "lan", "home", "corp", "arpa", "test", "example", "invalid", "onion" }
            .Contains(suffix, StringComparer.OrdinalIgnoreCase);
    }
}
