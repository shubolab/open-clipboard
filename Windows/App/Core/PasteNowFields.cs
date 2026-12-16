using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace OpenClipboard.Core;

// A portable list queries the item's declared type pair and optional 'text'
// field. None of these is a clipboard format, a shell path or a replacement
// for the bytes the user actually copies. Keep the two domains separate.
[DataContract]
internal sealed class PasteNowFields
{
    [DataMember(IsRequired = true)] internal string Primary { get; private set; }
    [DataMember(EmitDefaultValue = false)] internal string? Secondary { get; private set; }
    [DataMember(EmitDefaultValue = false)] internal bool UseText { get; private set; }
    [DataMember(EmitDefaultValue = false)] internal string? Alternate { get; private set; }

    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal int Bytes => 2 * (Primary.Length + (Secondary?.Length ?? 0) + (Alternate?.Length ?? 0));

    internal static bool ValidType(string? value) => !string.IsNullOrEmpty(value) && value!.Length <= 512 &&
        !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) &&
        Utf8.GetByteCount(value) <= 512;

    internal PasteNowFields(string primary, string? secondary, bool useText, string? alternate)
    {
        Primary = primary;
        Secondary = secondary;
        UseText = useText;
        Alternate = alternate;
        Validate();
    }

    internal PasteNowFields Validate()
    {
        if (!ValidType(Primary) || Secondary != null && !ValidType(Secondary) ||
            Alternate != null && (UseText || Alternate.Length > Clip.MaxText || Alternate.Contains('\0')))
            throw new InvalidDataException(Words.BadPortableMetadata);
        if (Alternate != null) Utf8.GetByteCount(Alternate);
        return this;
    }

    internal static PasteNowFields Import(Clip clip, string primary, string? secondary, string? body)
    {
        if (!ValidType(primary)) (primary, secondary) = Types(clip);
        if (!ValidType(secondary)) secondary = null;
        // The native text matcher stops at the first NUL. Never expose a
        // hidden suffix in another export, or double-store an identical body.
        int nul = body?.IndexOf('\0') ?? -1;
        if (nul >= 0) body = body!.Substring(0, nul);
        bool same = body == clip.Text;
        return new PasteNowFields(primary, secondary, same, same ? null : body);
    }

    internal static string? Body(Clip clip)
    {
        if (clip.Portable is { } fields) return fields.UseText ? clip.Text : fields.Alternate;
        if (clip.Binary) return null;
        if (clip.Bookmarks.Length > 1) return TextOutput.Plain(clip);
        // A multi-file capture has one match subject, the first file. The
        // full CRLF-separated list is still present in the plain representation.
        if (clip.Kind == Kind.Files && clip.FileCount > 1)
            return clip.Text.Substring(0, clip.Text.IndexOf('\r'));
        return clip.Text;
    }

    internal static (string Primary, string? Secondary) Types(Clip clip)
    {
        if (clip.Portable is { } fields) return (fields.Primary, fields.Secondary);
        return clip.ArchiveKind switch
        {
            Kind.Files => ("public.file-url", FileType(clip)),
            Kind.Pdf => (PdfData.Apple, null),
            Kind.Image => ("public.image", clip.Vector ? SvgDocument.Apple : "public.png"),
            Kind.Color or Kind.Text when clip.MarkedColor => ("public.text", "com.apple.cocoa.pasteboard.color"),
            Kind.Link when clip.Bookmarks.Length > 1 => ("public.url", "public.text"),
            Kind.Link when clip.Bookmarks.Length == 1 => ("public.url", clip.Text == clip.Bookmarks[0].Address ? null : "public.text"),
            Kind.Link when WebAddress.Parse(clip.Text) != null => ("public.url", null),
            _ => ("public.text", null)
        };
    }

    // Use only in-memory evidence. Avoid even asking the shell for the
    // extension of an untrusted path, including a network share.
    private static string? FileType(Clip clip)
    {
        if (clip.FileImages.Length > 0 && clip.FileImages[0].Index == 0) return "public.image";
        string path = Body(clip)!;
        int dot = path.LastIndexOf('.');
        if (dot < 0 || path.Length - dot > 10) return null;
        return path.Substring(dot).ToLowerInvariant() switch
        {
            ".pdf" => PdfData.Apple, ".txt" => "public.plain-text", ".json" => "public.json",
            ".rtf" => "public.rtf", ".html" or ".htm" => "public.html", ".png" => "public.png",
            ".jpg" or ".jpeg" => "public.jpeg", ".tif" or ".tiff" => "public.tiff", ".ico" => Raster.IconType,
            ".gif" => "com.compuserve.gif", ".bmp" => "com.microsoft.bmp", ".heic" => "public.heic", ".svg" => SvgDocument.Apple,
            _ => null
        };
    }
}
