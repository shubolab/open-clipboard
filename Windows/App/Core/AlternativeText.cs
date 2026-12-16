using System;
using System.Text;

namespace OpenClipboard.Core;

// Managed bytes from a clipboard/drop without CF_UNICODETEXT. Convert only
// after releasing the clipboard or returning from OLE Drop on the UI thread.
internal sealed class AlternativeText(byte[]? utf8, byte[]? html, bool fragment, byte[]? rtf, bool htmlOffered)
{
    internal long Size => (long)(utf8?.Length ?? 0) + (html?.Length ?? 0) + (rtf?.Length ?? 0);
    internal bool LargeSheet => htmlOffered && (html == null || html.Length > 100000);

    private static string? Decode(byte[] data)
    {
        int end = data.Length;
        while (end > 0 && data[end - 1] == 0) --end;
        if (end == 0 || Array.IndexOf(data, (byte)0, 0, end) >= 0) return null;
        try { return new UTF8Encoding(false, true).GetString(data, 0, end).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return null; }
    }

    internal (string Text, byte[]? Html, byte[]? Rtf)? Resolve(bool plainOnly = false)
    {
        if (plainOnly && utf8 == null) return null;
        byte[]? markup = html;
        if (html != null && fragment)
        {
            // Some sources offer CF_HTML under a MIME alias too. Never use
            // the byte-offset header (including SourceURL) as copied text.
            markup = TextFormats.NormalizeHtml(html);
            if (markup == null && Decode(html) is string slice &&
                !slice.StartsWith("Version:", StringComparison.OrdinalIgnoreCase))
                markup = TextFormats.Html(Encoding.UTF8.GetBytes(slice));
        }
        if (utf8 == null) return StyledText.Recover(markup, rtf);
        var text = Decode(utf8);
        if (string.IsNullOrWhiteSpace(text) || text!.Length > Clip.MaxText) return null;
        return plainOnly ? (text, null, null) : (text, markup, rtf);
    }
}
