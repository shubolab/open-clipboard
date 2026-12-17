using System;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    private static readonly uint PlainMime = RegisterClipboardFormat("text/plain");
    private static readonly uint Utf8String = RegisterClipboardFormat("UTF8_STRING");
    private static readonly uint HtmlMime = RegisterClipboardFormat("text/html");
    private static readonly uint RtfMime = RegisterClipboardFormat("text/rtf");
    private static readonly uint RtfApplication = RegisterClipboardFormat("application/rtf");
    private static readonly uint WebKitUrls = RegisterClipboardFormat(PropertyList.Links);
    private static readonly uint DynamicUrls = RegisterClipboardFormat(PropertyList.WebKit);
    private static readonly uint UriList = RegisterClipboardFormat("text/uri-list");
    private static readonly uint GtkColor = RegisterClipboardFormat(NativeColor.Gtk);
    private static readonly ClipFormat[] ColorFormats =
    [
        new(GtkColor, NativeColor.Gtk),
        new(RegisterClipboardFormat(NativeColor.Apple), NativeColor.Apple)
    ];

    private static ClipFormat? OfferedColor(Func<uint, bool> has) =>
        Array.Find(ColorFormats, f => f.Id != 0 && has(f.Id));

    // Only provide the companion format when sending a marked color to
    // another app. Stored formats and raw exports describe the actual clip.
    internal static (uint Format, byte[] Data)? TransferColor(Clip item) =>
        GtkColor != 0 && item.Kind == Kind.Color && !item.HasFormatting && item.MarkedColor &&
        ColorValue.Read(item.Text) is { } color ? (GtkColor, NativeColor.Encode(color)) : null;

    private static uint WebKitType(Func<uint, bool> has) =>
        has(WebKitUrls) ? WebKitUrls : has(DynamicUrls) ? DynamicUrls : 0;

    private static bool OffersTextAlternative(Func<uint, bool> has) =>
        has(Html) || has(Rtf) || has(PlainMime) || has(Utf8String) || has(HtmlMime) || has(RtfMime) || has(RtfApplication);

    private static AlternativeText? ReadTextAlternative(Func<uint, bool> has, Func<uint, byte[]?> read,
        bool picturesOnly = false)
    {
        // An explicitly empty, broken or over-limit plain value is never
        // permission to recover other, potentially unrelated, markup.
        uint plain = has(PlainMime) ? PlainMime : has(Utf8String) ? Utf8String : 0;
        byte[]? text = plain == 0 ? null : read(plain);
        if (plain != 0 && text == null) return null;
        bool native = has(Html), fragment = !native && has(HtmlMime);
        var html = native ? read(Html) : fragment ? read(HtmlMime) : null;
        var rich = read(Rtf) ?? read(RtfMime) ?? read(RtfApplication);
        return text == null && html == null && rich == null
            ? null : new AlternativeText(text, html, fragment, rich, native || fragment, picturesOnly);
    }

    // Do not treat a truncated or internally NUL-separated text value as
    // a blank companion to HTML. A few trailing zero bytes are normal.
    private static bool BlankCompanion(string text, byte[] bytes, int stride)
    {
        if (bytes.Length > 4096 || !string.IsNullOrWhiteSpace(text)) return false;
        for (int i = text.Length * stride; i < bytes.Length; ++i)
            if (bytes[i] != 0) return false;
        return true;
    }
}
