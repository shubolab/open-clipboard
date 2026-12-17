using System;
using System.Text;

namespace OpenClipboard.Core;

// Managed bytes from a clipboard/drop without CF_UNICODETEXT. Convert only
// after releasing the clipboard or returning from OLE Drop on the UI thread.
internal sealed class AlternativeText(byte[]? plain, byte[]? html, bool fragment, byte[]? rtf, bool htmlOffered,
    bool picturesOnly = false, string plainType = "UTF8_STRING")
{
    internal long Size => (long)(plain?.Length ?? 0) + (html?.Length ?? 0) + (rtf?.Length ?? 0);
    internal bool LargeSheet => htmlOffered && (html == null || html.Length > 100000);

    internal static byte[]? WrapHtml(byte[] data, string? text)
    {
        // Some sources offer CF_HTML under a MIME alias too. Never use
        // the byte-offset header (including SourceURL) as copied text.
        if (TextFormats.NormalizeHtml(data) is { } native) return native;
        if (TextRepresentations.Decode("text/html", data) is not { Length: > 0 } slice ||
            slice.TrimStart().StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) return null;
        return TextFormats.Html(TextRepresentations.InlineFragment(Encoding.UTF8.GetBytes(slice), text));
    }

    private byte[]? Markup(string? text = null) => html != null && fragment ? WrapHtml(html, text) : html;

    internal EmbeddedPictures? Images()
    {
        // Browsers can supply a blank plain representation when the whole
        // selection is made of images. Never infer text from that value.
        if (plain != null && (plain.Length > 4096 || TextRepresentations.Decode(plainType, plain) is not string value ||
            !string.IsNullOrWhiteSpace(value))) return null;
        return StyledText.PicturesOnly(Markup(), rtf);
    }

    internal (string Text, byte[]? Html, byte[]? Rtf)? Resolve(bool plainOnly = false)
    {
        if (picturesOnly || plainOnly && plain == null) return null;
        if (plain == null) return StyledText.Recover(Markup(), rtf);
        var text = TextRepresentations.Decode(plainType, plain);
        if (string.IsNullOrWhiteSpace(text) || text!.Length > Clip.MaxCapturedText) return null;
        return plainOnly ? (text, null, null) : (text, Markup(text), rtf);
    }
}
