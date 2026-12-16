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
        "UTF8_STRING", "text/plain", "text/html", "text/rtf", "text/uri-list", "CSV", "XML Spreadsheet", "DataObject",
        "Bitmap", "PNG", "JPEG", "JFIF", "GIF", "TIFF", "DIB", "DeviceIndependentBitmap", "image/png", "image/jpeg",
        "FileDrop", "UniformResourceLocator", "UniformResourceLocatorW", "FileName", "FileNameW", "FileContents",
        "FileGroupDescriptor", "FileGroupDescriptorW", "Shell IDList Array", "Shell Object Offsets", "Shell IDList Offset",
        "Preferred DropEffect", "Performed DropEffect", "Logical Performed DropEffect", "Paste Succeeded",
        "DragImageBits", "DropDescription", "IsShowingLayered", "IsShowingText", "DragWindow",
        "Ole Private Data", "Object Descriptor", "Link Source", "Link Source Descriptor", "Embed Source",
        "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "Clipboard Viewer Ignore",
        "CanUploadToCloudClipboard", "Cloud Clipboard", "InShellDragLoop", "UsingDefaultDragImage"
    };

    private static bool Valid(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxLength && name.IndexOfAny(['\\', '?', '#', '@']) < 0 &&
        !name.Contains("://") && !name.Any(char.IsControl) && !name.Any(c => char.GetUnicodeCategory(c) ==
            System.Globalization.UnicodeCategory.Format) && Encoding.UTF8.GetByteCount(name) <= Exclusion.PatternLimit;

    internal static string[] From(IEnumerable<string> formats) =>
        formats.Where(name => Valid(name) && !name.StartsWith("CF_", StringComparison.OrdinalIgnoreCase) && !Common.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();

    internal static string[] Validate(string[] names)
    {
        if (names.Length > Limit || !names.All(Valid) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidDataException("排除建议中的格式名无效。");
        return names;
    }
}
