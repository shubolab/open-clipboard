using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenClipboard.Core;

// Private format names are rule suggestions only. They are not representations
// to ask a clipboard owner for, include in a search, or send to a paste target.
internal static class FormatHints
{
    internal const int Limit = 3, MaxLength = 255;
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "Text", "UnicodeText", "OEMText", "Locale", "HTML Format", "Rich Text Format", "Rich Text Format Without Objects",
        "text/uri-list", "CSV", "XML Spreadsheet", "DataObject",
        "Bitmap", SvgDocument.Mime, "SVG", "image/svg", SvgDocument.Apple, "PNG", "JPEG", "JFIF", "GIF", "TIFF", "DIB", "DeviceIndependentBitmap", "image/png", "image/jpeg",
        "FileDrop", "UniformResourceLocator", "UniformResourceLocatorW", PropertyList.Links, PropertyList.WebKit,
        PasteboardReference.Link, PasteboardReference.File, PropertyList.FileNames, BrowserLinks.Title,
        "FileName", "FileNameW", "FileContents",
        "FileGroupDescriptor", "FileGroupDescriptorW", "Shell IDList Array", "Shell Object Offsets", "Shell IDList Offset",
        "Preferred DropEffect", "Performed DropEffect", "Logical Performed DropEffect", "Paste Succeeded",
        "DragImageBits", "DropDescription", "IsShowingLayered", "IsShowingText", "DragWindow",
        "Ole Private Data", "Object Descriptor", "Link Source", "Link Source Descriptor", "Embed Source",
        "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "Clipboard Viewer Ignore",
        "CanUploadToCloudClipboard", "Cloud Clipboard", "InShellDragLoop", "UsingDefaultDragImage"
    };

    static FormatHints()
    {
        Common.UnionWith(TextRepresentations.Plain);
        Common.UnionWith(TextRepresentations.Html);
        Common.UnionWith(TextRepresentations.Rtf);
        Common.UnionWith(PrivacyMarkers.Names);
        Common.Add(Raster.ImageType);
    }

    private static bool Valid(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxLength || name.IndexOfAny(['\\', '?', '#', '@']) >= 0 ||
            name.Contains("://")) return false;
        for (int i = 0; i < name.Length; ++i)
        {
            if (char.GetUnicodeCategory(name, i) is System.Globalization.UnicodeCategory.Control or
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate) return false;
            if (char.IsHighSurrogate(name[i])) ++i;
        }
        return Encoding.UTF8.GetByteCount(name) <= Exclusion.PatternLimit;
    }

    internal static string[] From(IEnumerable<string> formats) =>
        formats.Where(name => Valid(name) && !name.StartsWith("CF_", StringComparison.OrdinalIgnoreCase) &&
                !Common.Contains(name) && PdfData.Format(name) == null && Raster.Named(name) == RasterKind.Unknown)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();

    internal static string[] Validate(string[] names)
    {
        if (names.Length > Limit || !names.All(Valid) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidDataException(Words.InvalidFormatName);
        return names;
    }
}
