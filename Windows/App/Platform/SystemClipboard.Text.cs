using System;
using System.IO;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    private static ClipFormat[] RegisterText(string[] names) =>
        Array.ConvertAll(names, name => new ClipFormat(RegisterClipboardFormat(name), name));
    private static readonly ClipFormat[] PlainAliases = RegisterText(TextRepresentations.Plain);
    private static readonly ClipFormat[] HtmlAliases = RegisterText(TextRepresentations.Html);
    private static readonly ClipFormat[] RtfAliases = RegisterText(TextRepresentations.Rtf);
    private static readonly uint WebKitUrls = RegisterClipboardFormat(PropertyList.Links);
    private static readonly uint DynamicUrls = RegisterClipboardFormat(PropertyList.WebKit);
    private static readonly uint UriList = RegisterClipboardFormat("text/uri-list");
    private static readonly ClipFormat[] AppleFiles = RegisterText([PropertyList.FileNames, PasteboardReference.File]);
    private static readonly ClipFormat AppleLink = new(RegisterClipboardFormat(PasteboardReference.Link), PasteboardReference.Link);
    private static readonly ClipFormat AppleTitle = new(RegisterClipboardFormat(BrowserLinks.Title), BrowserLinks.Title);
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

    private static ClipFormat? Preferred(ClipFormat[] aliases, Func<uint, bool> has) =>
        Array.Find(aliases, f => f.Id != 0 && has(f.Id));

    // A Finder list can be accompanied by just its first path. For a
    // standalone link keep native text and multi-link formats authoritative.
    private static ClipFormat? ReferenceType(Func<uint, bool> has) =>
        Preferred(AppleFiles, has) ?? (AppleLink.Id != 0 && has(AppleLink.Id) &&
            !has(UnicodeText) && !has(1) && !has(WebUrl) && !has(UriList) ? AppleLink : null);

    private static PasteboardReference ReadReference(ClipFormat format, Func<uint, bool> has,
        Func<uint, int, byte[]?> read)
    {
        int limit = format.Name == PropertyList.FileNames ? PropertyList.Limit : BrowserLinks.Limit;
        var bytes = read(format.Id, limit) ?? [];
        var title = format == AppleLink && AppleTitle.Id != 0 && has(AppleTitle.Id) ? read(AppleTitle.Id, 8192) : null;
        return new PasteboardReference(format.Name, bytes, title);
    }

    private static bool OffersTextAlternative(Func<uint, bool> has) =>
        has(Html) || has(Rtf) || Preferred(PlainAliases, has) != null ||
        Preferred(HtmlAliases, has) != null || Preferred(RtfAliases, has) != null;

    private static (byte[]? Html, bool Fragment, byte[]? Rtf, bool HtmlOffered) ReadStyles(
        Func<uint, bool> has, Func<uint, byte[]?> read)
    {
        bool native = has(Html);
        var fragment = native ? null : Preferred(HtmlAliases, has);
        var html = native ? read(Html) : fragment != null ? read(fragment.Id) : null;
        var rich = read(Rtf);
        foreach (var alias in RtfAliases)
            if (rich == null && alias.Id != 0) rich = read(alias.Id);
        return (html, fragment != null, rich, native || fragment != null);
    }

    private static AlternativeText? ReadTextAlternative(Func<uint, bool> has, Func<uint, byte[]?> read,
        bool picturesOnly = false, string[]? advertised = null)
    {
        // An explicitly empty, broken or over-limit plain value is never
        // permission to recover other, potentially unrelated, markup.
        var plain = Preferred(PlainAliases, has);
        // EnumFormatEtc can list plain text for which QueryGetData later
        // declines an HGLOBAL. Never infer that this is a rich-only drop.
        if (plain == null && advertised != null && Array.Exists(advertised, name =>
            name is "CF_UNICODETEXT" or "CF_TEXT" or "CF_OEMTEXT" ||
            TextRepresentations.Matches(TextRepresentations.Plain, name))) throw new InvalidDataException(Words.UnreadableDrop);
        byte[]? text = plain == null ? null : read(plain.Id);
        if (plain != null && text == null && advertised != null) throw new InvalidDataException(Words.UnreadableDrop);
        if (plain != null && text == null) return null;
        var (html, fragment, rich, offered) = ReadStyles(has, read);
        return text == null && html == null && rich == null
            ? null : new AlternativeText(text, html, fragment, rich, offered, picturesOnly, plain?.Name ?? "UTF8_STRING");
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
