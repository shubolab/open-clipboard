using System;
using System.Linq;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Parsing paths is deliberately lexical. Hovering, searching or previewing a
// clipboard entry must not access a share, a website or a cloud placeholder.
internal sealed class TargetList
{
    public string[] Values { get; }
    public int Count => Values.Length;
    public bool Files { get; }
    public int Best { get; }
    public string[] Names { get; }

    public TargetList(Clip clip, string[] terms)
    {
        Files = clip.Kind == Kind.Files;
        Values = Files ? clip.Paths : clip.Kind == Kind.Link ? TextOutput.Links(clip.Text) : [];
        Names = Values.Select(value => Files ? FileName(value) : new Uri(value).Host).ToArray();
        if (Count <= 1 || terms.Length == 0) return;
        Best = Enumerable.Range(0, Count)
            .OrderByDescending(i => terms.Count(t => Results.Index(Values[i], t) >= 0))
            .ThenByDescending(i => terms.Count(t => Results.Index(Names[i], t) >= 0)).First();
    }

    public static string FileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        int last = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        return last >= 0 && last + 1 < trimmed.Length ? trimmed.Substring(last + 1) : path;
    }

    public string Caption(string[] terms)
    {
        string name = Names[Best];
        string path = Values[Best];
        if (!Files) return path;
        int split = path.LastIndexOf(name, StringComparison.Ordinal);
        if (split < 1) return name;
        string directory = path.Substring(0, split).TrimEnd('\\', '/');
        if (directory.Length == 2 && directory[1] == ':') directory += "\\";
        if (directory.Length > 60)
        {
            int index = terms.Select(t => Results.Index(directory, t)).Where(i => i >= 0).DefaultIfEmpty(directory.Length).Min();
            int start = Math.Min(Math.Max(0, index - 12), directory.Length - 60);
            if (start > 0 && char.IsLowSurrogate(directory[start])) start--;
            directory = (start > 0 ? "…" : "") + directory.Substring(start);
        }
        return string.IsNullOrEmpty(directory) ? name : name + "   ·   " + directory;
    }
}
