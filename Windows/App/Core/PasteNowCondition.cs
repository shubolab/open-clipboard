using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenClipboard.Core;

// A PasteNow condition has a different input domain than a local rule.
// Keep it explicit when editing, checking the clipboard and exporting again.
internal static class PasteNowCondition
{
    private const int TextBudget = 64 * 1024;
    private static readonly (string Name, ExclusionField Field, Comparison Op)[] Conditions =
    [
        ("filePathPrefix", ExclusionField.Path, Comparison.StartsWith),
        ("filePathContains", ExclusionField.Path, Comparison.Contains),
        ("fileNamePattern", ExclusionField.FileName, Comparison.Glob),
        ("pasteboardType", ExclusionField.Format, Comparison.Exact),
        ("textContains", ExclusionField.Text, Comparison.Contains),
        ("textPrefix", ExclusionField.Text, Comparison.StartsWith),
        ("textRegex", ExclusionField.Text, Comparison.Regex)
    ];

    internal static string? Kind(ExclusionField field, Comparison op) =>
        Array.Find(Conditions, c => c.Field == field && c.Op == op).Name;

    internal static (ExclusionField Field, Comparison Op)? From(string? name)
    {
        foreach (var c in Conditions) if (c.Name == name) return (c.Field, c.Op);
        return null;
    }

    // Created afresh for each menu. The portable preset ID survives renaming,
    // while the per-installation ID is never shared with a previous selection.
    internal static Exclusion[] Presets()
    {
        static Exclusion Template(string name, string id, string kind, string pattern)
        {
            var (field, op) = From(kind) ?? throw new ArgumentException(nameof(kind));
            return new(field, op, pattern, name, pasteNowKind: kind, presetId: "builtin." + id);
        }
        return
        [
            Template(Words.TemporaryFiles, "tmp-files", "fileNamePattern", "*.tmp"),
            Template(Words.File, "public-file-url", "pasteboardType", "public.file-url"),
            Template(Words.Image, "public-image", "pasteboardType", "public.image"),
            Template(Words.PemFiles, "pem-private-key", "textPrefix", "-----BEGIN "),
            Template(Words.UUApp, "netease-uuremote", "filePathPrefix",
                "~/Library/Application Support/com.netease.uuremote.server/Clipboard"),
            Template(Words.XiaomiApp, "xiaomi-interconnect", "pasteboardType", "com.xiaomi.dist_clipboard")
        ];
    }

    // Explicit format families only. No inference from a filename, an
    // unfamiliar identifier or the contents of a custom binary format.
    private static readonly Dictionary<string, string[]> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["public.utf8-plain-text"] = ["CF_UNICODETEXT", "CF_TEXT", "CF_OEMTEXT", .. TextRepresentations.Utf8Names],
        ["public.utf16-plain-text"] = ["CF_UNICODETEXT", "public.utf16-plain-text", "public.utf16-external-plain-text"],
        ["public.utf16-external-plain-text"] = ["public.utf16-external-plain-text"],
        ["public.plain-text"] = ["CF_UNICODETEXT", "CF_TEXT", "CF_OEMTEXT", .. TextRepresentations.Plain],
        ["public.text"] = ["CF_UNICODETEXT", "CF_TEXT", "CF_OEMTEXT", .. TextRepresentations.Plain,
            "Rich Text Format", "HTML Format", .. TextRepresentations.Html, .. TextRepresentations.Rtf],
        ["public.html"] = ["HTML Format", .. TextRepresentations.Html],
        ["public.rtf"] = ["Rich Text Format", .. TextRepresentations.Rtf],
        [PasteboardReference.File] = ["CF_HDROP", PasteboardReference.File, PropertyList.FileNames],
        [PasteboardReference.Link] = ["UniformResourceLocator", "UniformResourceLocatorW", "text/uri-list",
            PropertyList.Links, PropertyList.WebKit, PasteboardReference.Link, "CF_HDROP", PasteboardReference.File, PropertyList.FileNames],
        ["public.png"] = RasterNames(RasterKind.Png),
        [SvgDocument.Apple] = SvgDocument.Formats,
        [Raster.IconType] = Raster.IconNames,
        ["public.jpeg"] = RasterNames(RasterKind.Jpeg),
        ["public.tiff"] = ["CF_TIFF", .. RasterNames(RasterKind.Tiff)],
        ["com.compuserve.gif"] = RasterNames(RasterKind.Gif),
        ["com.microsoft.bmp"] = ["CF_BITMAP", "CF_DIB", "CF_DIBV5", .. RasterNames(RasterKind.Bmp)],
        [Raster.ImageType] = [.. SvgDocument.Formats, Raster.ImageType, .. Raster.Registered.Select(r => r.Name),
            "CF_TIFF", "CF_BITMAP", "CF_DIB", "CF_DIBV5"],
        // Only the literal registered name. Never infer this marker from
        // ordinary text, a device name or the foreground application.
        ["com.xiaomi.dist_clipboard"] = ["com.xiaomi.dist_clipboard"],
        [PdfData.Apple] = PdfData.Names
    };

    private static string[] RasterNames(RasterKind kind) =>
        Raster.Registered.Where(entry => entry.Kind == kind).Select(entry => entry.Name).ToArray();

    internal static bool SupportedType(string pattern, bool sensitive) =>
        Types.ContainsKey(pattern) && (!sensitive || Types.Keys.Any(key => key == pattern));

    // Stop at the last complete Unicode scalar fitting the UTF-8 budget.
    // Avoid allocating an encoded copy of a large clipboard string.
    internal static string Prefix(string text)
    {
        if (text.Length <= TextBudget / 3) return text;
        int left = TextBudget, pos = 0;
        while (pos < text.Length && left != 0)
        {
            char c = text[pos];
            int count = c < 128 ? 1 : c < 2048 ? 2 : char.IsSurrogatePair(text, pos) ? 4 : 3;
            if (count > left) break;
            pos += count == 4 ? 2 : 1;
            left -= count;
        }
        return pos == text.Length ? text : text.Substring(0, pos);
    }

    private static bool Absolute(string path) => path.StartsWith("/", StringComparison.Ordinal) ||
        path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("~/", StringComparison.Ordinal) ||
        path.StartsWith(@"~\", StringComparison.Ordinal) || path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
        path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';

    internal static string[] TextPaths(string? text) => text == null ? [] :
        text.Split(['\r', '\n', '\u2028', '\u2029'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim()).Where(Absolute).ToArray();

    private static readonly string Home = (Environment.GetEnvironmentVariable("USERPROFILE") ?? "")
        .Replace('\\', '/').TrimEnd('/');

    // String comparison only. Do not expand shell variables, read attributes
    // or try to open a file, even for UNC paths supplied as plain text.
    private static string Normalize(string value)
    {
        string path = value.Trim().Replace('\\', '/');
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(path, UriKind.Absolute, out var url) && url.IsFile)
            path = url.LocalPath.Replace('\\', '/');
        if (Home.Length > 0 && (path == "~" || path.StartsWith("~/", StringComparison.Ordinal)))
            path = Home + path.Substring(1);
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    internal static bool Matches(Exclusion rule, CaptureInput input, string[] files, Func<string, bool> match)
    {
        if (rule.Field == ExclusionField.Text) return input.PortableText is string plain && match(plain);
        if (rule.Field == ExclusionField.Format)
            return Types.TryGetValue(rule.Pattern, out var names) &&
                input.RuleFormats.Any(f => names.Contains(f, StringComparer.OrdinalIgnoreCase));

        var comparison = rule.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string pattern = rule.Field != ExclusionField.Path ? rule.Pattern :
            rule.Comparison == Comparison.Contains && !Absolute(rule.Pattern) && rule.Pattern != "~"
                ? rule.Pattern.Replace('\\', '/') : Normalize(rule.Pattern);
        if (pattern.Length == 0) return false;
        bool Test(string value)
        {
            string path = Normalize(value);
            if (rule.Field == ExclusionField.FileName)
            {
                string name = path.Substring(path.LastIndexOf('/') + 1);
                return pattern.StartsWith(".", StringComparison.Ordinal) && pattern.IndexOfAny(['*', '?']) < 0
                    ? name.EndsWith(pattern, comparison) : match(name);
            }
            if (rule.Comparison == Comparison.Contains) return path.IndexOf(pattern, comparison) >= 0;
            return path.Equals(pattern, comparison) ||
                path.StartsWith(pattern == "/" ? "/" : pattern + "/", comparison);
        }
        return files.Any(Test) || input.PortablePaths.Any(Test);
    }
}
