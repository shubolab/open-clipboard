using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenClipboard.Core;

// Read only bullet text from the Windows release notes shipped in this EXE.
// No network checks or executable markup. Only the explicit release button
// can navigate to a URL and its destination is built from the app version.
internal sealed class ReleaseNotes(Version number, string[] changes)
{
    private const string Prefix = "OpenClipboard.Notes.";
    private static readonly Lazy<ReleaseNotes[]> catalog = new(Read);
    internal static IReadOnlyList<ReleaseNotes> All => catalog.Value;
    internal static readonly string Current = typeof(ReleaseNotes).Assembly.GetName().Version.ToString(3);
    internal static string PublicUrl => "https://github.com/shubolab/open-clipboard/releases/tag/windows-" + Current + "-preview";
    internal Version Number { get; } = number;
    internal string[] Changes { get; } = changes;

    private static ReleaseNotes[] Read()
    {
        var assembly = typeof(ReleaseNotes).Assembly;
        var notes = new List<ReleaseNotes>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(".md", StringComparison.Ordinal) ||
                !Version.TryParse(name.Substring(Prefix.Length, name.Length - Prefix.Length - 3), out var version)) continue;
            using var stream = assembly.GetManifestResourceStream(name);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            while (reader.ReadLine() is string line)
            {
                if (!line.StartsWith("- ", StringComparison.Ordinal)) continue;
                string text = Regex.Replace(line.Substring(2), @"\[([^\]]+)\]\([^)]+\)", "$1");
                lines.Add(text.Replace("**", "").Replace("\x60", "").Trim());
            }
            if (lines.Count > 0) notes.Add(new ReleaseNotes(version, lines.ToArray()));
        }
        return notes.OrderByDescending(item => item.Number).ToArray();
    }
}
