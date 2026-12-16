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
    public string Path => Values[Best];
    public string Name => Names[Best];
    public string Folder { get; } = "";

    public TargetList(Clip clip, string[] terms)
    {
        Files = clip.Kind == Kind.Files;
        var links = clip.Kind == Kind.Link ? Bookmark.For(clip) : [];
        Values = Files ? clip.Paths : links.Select(link => link.Address).ToArray();
        Names = Files ? Values.Select(FileName).ToArray() : links.Select(link =>
            link.Title.Length == 0 ? new Uri(link.Address).Host : link.Title).ToArray();
        if (links.Length > 0) captions = links.Select(link => link.Title).ToArray();
        if (Count > 1 && terms.Length > 0)
            Best = Enumerable.Range(0, Count)
                .OrderByDescending(i => terms.Count(t => Results.Index(Values[i], t) >= 0 ||
                    !Files && Results.Index(Names[i], t) >= 0))
                .ThenByDescending(i => terms.Count(t => Results.Index(Names[i], t) >= 0)).First();
        if (Files && Count > 0) Folder = Parent(Path, Name);
    }

    public static string FileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        int last = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        return last >= 0 && last + 1 < trimmed.Length ? trimmed.Substring(last + 1) : path;
    }

    internal static string Parent(string path, string name)
    {
        int split = path.LastIndexOf(name, StringComparison.Ordinal);
        if (split < 1) return "";
        var parent = path.Substring(0, split).TrimEnd('\\', '/');
        if (parent.Length == 0) return path.Substring(0, split);
        return parent.Length == 2 && parent[1] == ':' ? path.Substring(0, split) : parent;
    }

    private readonly string[] captions = [];
    internal string[] Preview() => Files || captions.All(c => c == "") ? Values :
        Values.Select((url, index) => captions[index] == "" ? url : captions[index] + "\r\n" + url).ToArray();

    public string Caption(string[] terms)
    {
        if (!Files) return captions[Best] == "" ? Path : captions[Best] + "   ·   " + Path;
        if (Folder == "") return Name;
        return Name + "   ·   " + FileLabel.Trim(Folder, terms, 60, tail: true);
    }
}
