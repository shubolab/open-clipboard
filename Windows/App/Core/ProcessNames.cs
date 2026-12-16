using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenClipboard.Core;

// Process names, never file locations. Existing text preferences can include
// an optional .exe and localized delimiters. Do not reinterpret display
// aliases such as "微信" as particular executable names in the privacy list.
internal static class ProcessNames
{
    internal const int MaxItems = 1024, MaxText = 16384;
    private static readonly char[] Separators = [',', '，', ';', '；', '\r', '\n'];
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars().Concat(Separators).Distinct().ToArray();
    private static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
    private static bool Executable(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    internal static string Stem(string name) => Executable(name) ? name.Substring(0, name.Length - 4) : name;

    internal static string[] Read(string text) => text.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
        .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(Compare).ToArray();

    internal sealed class Index(string text)
    {
        internal string Text { get; } = text;
        private readonly bool active = !string.IsNullOrWhiteSpace(text);
        private readonly HashSet<string> names = new(Read(text), Compare);
        internal bool Matches(string process) =>
            active && (string.IsNullOrEmpty(process) || names.Contains(process) || names.Contains(process + ".exe"));
    }

    internal static bool Valid(string process) =>
        process.Length is > 0 and <= 255 && process.IndexOfAny(Invalid) < 0 && process.Trim() == process &&
        process != "." && process != ".." && process.Length > (Executable(process) ? 4 : 0);

    internal static string[] FromFiles(string[] safeNames)
    {
        if (safeNames.Length == 0 || safeNames.Any(s => !Executable(s) || !Valid(s) || !Valid(Stem(s))))
            throw new InvalidDataException(Words.ExeName);
        return safeNames.Select(Stem).Distinct(Compare).ToArray();
    }

    internal static string Add(string current, string[] additions)
    {
        if (additions.Length == 0) throw new InvalidDataException(Words.EnterProcess);
        if (additions.Any(s => !Valid(s) || !Valid(Stem(s))))
            throw new InvalidDataException(Words.ProcessNameOnly);
        var names = Read(current).ToList();
        var known = new HashSet<string>(names.Select(Stem), Compare);
        foreach (var name in additions)
            if (known.Add(Stem(name))) names.Add(name);
        var result = string.Join(", ", names);
        if (names.Count > MaxItems || result.Length > MaxText)
            throw new InvalidDataException(Words.ProcessLimit);
        return result;
    }

    internal static string Remove(string current, string[] remove)
    {
        var ids = new HashSet<string>(remove, Compare);
        return string.Join(", ", Read(current).Where(s => !ids.Contains(s)));
    }
}
