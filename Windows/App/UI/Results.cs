using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal static class Filter
{
    internal const string All = "All", Pinned = "Pinned", Text = "Text", Link = "Link";
}

internal static class Results
{
    internal static int Index(string text, string term, int start = 0) => SmartRule.Index(text, term, start);

    // Return the closest occurrence across all query terms, wrapping once.
    internal static (int Start, int Length) Match(string text, string[] terms, int origin, bool previous)
    {
        if (text.Length == 0 || terms.Length == 0) return (-1, 0);
        int best = -1, length = 0;
        for (int pass = 0; pass < 2 && best < 0; ++pass)
        {
            if (origin >= 0 && origin < text.Length)
            {
                foreach (string term in terms)
                {
                    if (term.Length == 0) continue;
                    int match = previous
                        ? SmartRule.LastIndex(text, term, origin)
                        : Index(text, term, origin);
                    if (match < 0 || match >= text.Length || (best >= 0 && (previous ? match < best : match > best)))
                        continue;
                    if (match == best && length >= term.Length) continue;
                    best = match;
                    length = Math.Min(term.Length, text.Length - match);
                }
            }
            origin = previous ? text.Length - 1 : 0;
        }
        return (best, length);
    }

    public static Row[] Find(IEnumerable<Clip> items, string key, string query, DateTime now) =>
        Find(items, ClipGroup.Defaults().Single(g => g.Key == key), query, now);

    internal static string[] Terms(string query) =>
        query.Split([' ', '\t', '\r', '\n', '\u3000'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();

    internal static bool Matches(Clip c, string[] terms)
    {
        string? source = null;
        foreach (var term in terms)
        {
            if (c.Text.Length <= 1024 && Index(c.Text, term) >= 0) continue;
            if (Index(c.Source, term) >= 0 || Index(c.KindName, term) >= 0 || Index(c.Title, term) >= 0) continue;
            if (c.Bookmarks.Length != 0 && c.Bookmarks.Any(link =>
                Index(link.Title, term) >= 0 || Index(link.Address, term) >= 0 || Index(link.Description, term) >= 0)) continue;
            source ??= Row.DisplaySource(c.Source);
            if (source != c.Source && Index(source, term) >= 0) continue;
            if (c.Text.Length <= 1024 || Index(c.Text, term) < 0) return false;
        }
        return true;
    }

    public static Row[] Find(IEnumerable<Clip> items, ClipGroup group, string query, DateTime now, CancellationToken token = default,
        bool demo = false)
    {
        var terms = Terms(query);
        var highlight = terms.Length == 1 && ClipLink.Exact(terms[0], demo) != null ? [] : terms;
        return Query(items, group, terms, now, token, demo).Select(c => new Row(c, highlight, now)).ToArray();
    }

    internal static IEnumerable<Clip> Query(IEnumerable<Clip> items, ClipGroup group, string[] terms,
        DateTime now, CancellationToken token, bool demo = false)
    {
        if (terms.Length == 1 && ClipLink.Exact(terms[0], demo) is long id)
            return items.Where(c =>
            {
                token.ThrowIfCancellationRequested();
                return id > 0 && c.Id == id && group.Matches(c, now);
            });
        var matches = items.Where(c =>
        {
            token.ThrowIfCancellationRequested();
            if (group.Key == Filter.All && terms.Length == 0 && c.Hidden) return false;
            return group.Matches(c, now) && Matches(c, terms);
        });
        return terms.Length == 0 ? group.Arrange(matches) : matches;
    }
}

internal sealed class Row : INotifyPropertyChanged
{
    public Clip Clip { get; }
    private readonly DateTime now;
    private string? caption, original, meta, when;
    private TargetList? targets;
    public string Caption => caption ??= Clip.Title.Length == 0 ? Original : Clip.Title + "  ·  " + Original;
    public string Original => original ??= Clip.Kind switch
    {
        Kind.Image => $"{Clip.Width} × {Clip.Height} 像素",
        Kind.Pdf => "PDF 文档  ·  " + DatabaseRow.Size(Clip.Cost),
        Kind.Files or Kind.Link when Targets is { Count: > 0 } => Snippet(Targets.Caption(Terms), Terms),
        _ => Snippet(Clip.Text, Terms)
    };
    public TargetList? Targets => Clip.Kind is Kind.Files or Kind.Link ? targets ??= new TargetList(Clip, Terms) : null;
    public string[] Terms { get; }
    public string Type => Clip.Kind.ToString();
    public bool PreviewTile => Clip.Kind is Kind.Color or Kind.Image;
    public SourceBadge Icon { get; internal set; } = SourceBadge.Empty;
    public string Meta => meta ??= Describe();
    public string CardInfo => Clip.Kind != Kind.Files ? Meta : Describe(fileCard: true);
    public string TileInfo => Clip.Title.Length > 0 && Clip.Kind is Kind.Color or Kind.Image ? Clip.Title : CardInfo;
    public string When => when ??= FormatDate(Clip.CopiedUtc.ToLocalTime());
    public string Date => Clip.CopiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    private bool moving;
    public bool Moving
    {
        get => moving;
        internal set
        {
            if (moving == value) return;
            moving = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Moving)));
        }
    }
    private string position = "";
    private double numberOffset;
    public double NumberOffset
    {
        get => numberOffset;
        set
        {
            if (numberOffset == value) return;
            numberOffset = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NumberOffset)));
        }
    }
    public string Position
    {
        get => position;
        set
        {
            if (position == value) return;
            position = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Position)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => $"{Clip.KindName}，{Caption}，{Meta}，{When}";
    public Visibility PinVisible => Clip.Pinned ? Visibility.Visible : Visibility.Collapsed;
    public Brush? Swatch => Clip.Kind == Kind.Color
        ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(TextOutput.Hex(Clip.Text))) : null;
    private BitmapSource? thumbnail;
    public BitmapSource? Thumbnail => Clip.Thumbnail == null ? null : thumbnail ??= Pictures.Decode(Clip.Thumbnail);
    private static readonly Regex White = new(@"\s+");

    public Row(Clip clip, string[] terms, DateTime now)
    {
        Clip = clip;
        Terms = terms;
        this.now = now;
        // Most result rows are never displayed. Keep expensive long-text
        // matching and large file lists off the UI thread when filtering.
        if (clip.Text.Length > 4096 && (terms.Length > 0 || clip.Kind is Kind.Link or Kind.Files))
            _ = Original;
    }

    private string FormatDate(DateTime date) =>
        date.Date == now.Date ? date.ToString("HH:mm")
            : date.Date == now.Date.AddDays(-1) ? "昨天 " + date.ToString("HH:mm")
            : date.ToString(date.Year == now.Year ? "M 月 d 日" : "yyyy/MM/dd");

    private string Describe(bool fileCard = false)
    {
        string source = DisplaySource(Clip.Source);
        string kind = Targets is { Count: > 1 } ? $"{Targets.Count} 个{Clip.KindName}" : Clip.KindName;
        if (Clip.HasFormatting && Clip.Kind != Kind.Text) kind += " · 富文本";
        if (Clip.FileImages.Length > 0) kind += Clip.FileImages.Length == 1 ? " · 有快照" : $" · {Clip.FileImages.Length} 张快照";
        string description = string.IsNullOrEmpty(source) ? kind : $"{source}  ·  {kind}";
        if (fileCard)
        {
            if (Targets is { Count: > 1 })
                description = kind + (Clip.Title != "" ? "  ·  " + Clip.Title : "") + (source != "" ? "  ·  " + source : "");
            else if (Clip.Title != "") description = Clip.Title + "  ·  " + description;
        }
        return Clip.Hidden ? description + "  ·  首页已隐藏" : description;
    }

    public static string DisplaySource(string process) => SmartRule.SourceName(process);

    internal static (int Start, int Length) SnippetRange(string value, string[] terms)
    {
        int first = terms.Select(term => Results.Index(value, term)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        int start = first > 24 ? first - 10 : 0;
        if (start > 0 && char.IsLowSurrogate(value[start])) start--;
        int length = Math.Min(value.Length - start, 250);
        if (length > 0 && char.IsHighSurrogate(value[start + length - 1])) length--;
        return (start, length);
    }

    private static string Snippet(string value, string[] terms)
    {
        var (start, length) = SnippetRange(value, terms);
        string text = White.Replace(value.Substring(start, length), " ").Trim();
        return (start == 0 ? "" : "…") + text + (start + length < value.Length ? "…" : "");
    }
}

public sealed partial class CaptionBlock : TextBlock
{
    public static readonly DependencyProperty PaperProperty = DependencyProperty.Register(nameof(Paper),
        typeof(Brush), typeof(CaptionBlock));
    public Brush? Paper { get => (Brush?)GetValue(PaperProperty); internal set => SetValue(PaperProperty, value); }

    public CaptionBlock()
    {
        DataContextChanged += (_, e) => Render(e.NewValue as Row);
        Loaded += (_, _) =>
        {
            if (HistoryCard && DataContext is Row { Clip.Kind: Kind.Files } file) Render(file);
            else LoadStyles(DataContext as Row);
        };
        SizeChanged += (_, e) =>
        {
            if (HistoryCard && e.WidthChanged && DataContext is Row { Clip.Kind: Kind.Files } file) Render(file);
        };
    }

    private async void LoadStyles(Row? row)
    {
        if (row == null || !row.Clip.HasFormatting || row.Clip.Kind != Kind.Text ||
            row.Clip.Text.Length > 65536 || Application.Current.MainWindow is not MainWindow panel) return;
        // Let layout recycle cells first. Never queue work for off-screen rows.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if (!IsVisible || DataContext != row) return;
        try
        {
            var value = await panel.ReadStyles(row.Clip);
            if (DataContext != row || !IsVisible || !value.Styled) return;
            var preview = new StyledText.Builder();
            if (row.Clip.Title != "") preview.Add(row.Clip.Title + "  ·  ");
            bool space = false, first = true;
            var (start, length) = Row.SnippetRange(value.Text, row.Terms);
            if (start > 0) preview.Add("…");
            foreach (var (part, style) in value.Slice(start, length).Pieces)
            {
                foreach (char c in part)
                {
                    if (char.IsWhiteSpace(c)) { space = !first; continue; }
                    if (space) preview.Add(" ");
                    space = first = false;
                    preview.Add(c, style);
                }
            }
            if (start + length < value.Text.Length) preview.Add("…");
            var snippet = preview.Build();
            if (snippet.Text != row.Caption || snippet.Pieces.Count > 96) return;
            if (row.Terms.Length > 0) snippet = HighlightSnippet(snippet, row.Terms);
            Inlines.Clear();
            PreviewColors.Bind(this, Inlines, snippet);
        }
        catch (Exception) { /* A stale attachment must leave the ordinary caption usable. */ }
    }

    internal static StyledText HighlightSnippet(StyledText snippet, string[] terms)
    {
        var result = new StyledText.Builder();
        int next = 0;
        while (next < snippet.Text.Length)
        {
            var (start, length) = Results.Match(snippet.Text, terms, next, false);
            if (start < next || length == 0) break;
            if (start + length < snippet.Text.Length && char.IsLowSurrogate(snippet.Text[start + length])) length++;
            result.Add(snippet.Slice(next, start - next));
            foreach (var (part, style) in snippet.Slice(start, length).Pieces)
            {
                var marked = style;
                marked.Paper = 0xFFE8A0;
                marked.Ink = 0x54360A;
                result.Add(part, marked);
            }
            next = start + length;
        }
        if (next == 0) return snippet;
        result.Add(snippet.Slice(next, snippet.Text.Length - next));
        return result.Build();
    }

    private void Render(Row? row)
    {
        PreviewColors.Clear(this);
        Inlines.Clear();
        if (HistoryCard && ToolTip is TextBlock) ClearValue(ToolTipProperty);
        if (row == null || RenderFile(row)) return;
        if (IsLoaded) LoadStyles(row);
        AppendMatches(row.Caption, row.Terms);
    }

    private void AppendMatches(string text, string[] terms, bool secondary = false) =>
        HighlightText(this, text, terms, secondary);

    internal static void HighlightText(TextBlock target, string text, string[] terms, bool secondary = false)
    {
        void Part(string label, bool highlighted = false)
        {
            var run = new Run(label);
            if (secondary && !highlighted) run.SetResourceReference(ForegroundProperty, "Secondary");
            if (highlighted) run.SetResourceReference(BackgroundProperty, "Highlight");
            target.Inlines.Add(run);
        }
        while (text.Length > 0)
        {
            var next = terms.Select(term => (Index: Results.Index(text, term), term.Length))
                .Where(match => match.Index >= 0 && match.Index < text.Length).OrderBy(match => match.Index).FirstOrDefault();
            if (next.Length == 0)
            {
                Part(text);
                break;
            }
            if (next.Index > 0) Part(text.Substring(0, next.Index));
            int length = Math.Min(next.Length, text.Length - next.Index);
            if (length < text.Length - next.Index && char.IsHighSurrogate(text[next.Index + length - 1])) length++;
            Part(text.Substring(next.Index, length), true);
            text = text.Substring(next.Index + length);
        }
    }
}
