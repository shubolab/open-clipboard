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
        int best = -1;
        string word = "";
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
                    if (match == best && word.Length >= term.Length) continue;
                    best = match;
                    word = term;
                }
            }
            int edge = previous ? text.Length - 1 : 0;
            if (origin == edge) break;
            origin = edge;
        }
        return (best, best < 0 ? 0 : SmartRule.MatchedLength(text, best, word));
    }

    public static Row[] Find(IEnumerable<Clip> items, string key, string query, DateTime now) =>
        Find(items, ClipGroup.Defaults().Single(g => g.Key == key), query, now);

    internal static string[] Terms(string query) => HistorySearch.Terms(query);
    internal static bool Matches(Clip c, string[] terms) => HistorySearch.Matches(c, terms);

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
        Kind.Image when Clip.IsImageGroup => string.Format(Words.ImageGroupCaption, Clip.ImageCount) + "  ·  " +
            string.Format(Words.ImageGroupCover, Clip.Width, Clip.Height),
        Kind.Image => string.Format(Words.Pixels, Clip.Width, Clip.Height),
        Kind.Pdf => Words.PdfPrefix + DatabaseRow.Size(Clip.Cost),
        Kind.Files or Kind.Link when Targets is { Count: > 0 } => Snippet(Targets.Caption(Terms), Terms),
        _ => Snippet(Clip.Text, Terms)
    };
    public TargetList? Targets => Clip.Kind is Kind.Files or Kind.Link ? targets ??= new TargetList(Clip, Terms) : null;
    public string[] Terms { get; }
    public string Type => Clip.Kind.ToString();
    public bool PreviewTile => Clip.Kind is Kind.Color or Kind.Image || HasFileThumbnail;
    internal BitmapSource? FileThumbnail { get; private set; }
    public bool HasFileThumbnail => FileThumbnail != null;
    public ImageBrush? FileImage { get; private set; }

    internal void SetFileThumbnail(BitmapSource? source)
    {
        if (FileThumbnail == source) return;
        FileThumbnail = source;
        if (FileImage is { IsFrozen: false }) FileImage.ImageSource = null;
        FileImage = null;
        if (source != null)
        {
            var brush = new ImageBrush(source) { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            FileImage = brush;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileImage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFileThumbnail)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewTile)));
    }
    public SourceBadge Icon { get; internal set; } = SourceBadge.Empty;
    public string Meta => meta ??= Describe();
    public string CardInfo => Clip.Kind != Kind.Files ? Meta : Describe(fileCard: true);
    public string TileInfo => Clip.IsImageGroup ? string.Format(Words.ImageGroupCaption, Clip.ImageCount) +
        (Clip.Title.Length > 0 ? "  ·  " + Clip.Title : Clip.Source.Length > 0 ? "  ·  " + DisplaySource(Clip.Source) : "") :
        Clip.Title.Length > 0 && Clip.Kind is Kind.Color or Kind.Image ? Clip.Title : CardInfo;
    public string When => when ??= FormatDate(Clip.CopiedUtc.ToLocalTime());
    internal static string LocalTimestamp(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Date => LocalTimestamp(Clip.CopiedUtc);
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
    public string Name => Words.IsChinese ? $"{Clip.KindName}，{Caption}，{Meta}，{When}" :
        $"{Clip.KindName}, {Caption}, {Meta}, {When}";
    public Visibility PinVisible => Clip.Pinned ? Visibility.Visible : Visibility.Collapsed;
    public Brush? Swatch => Clip.Kind == Kind.Color
        ? ColorSwatch.Paint(ColorValue.FromText(Clip.Text)) : null;
    // A full preview or a drag may request the poster explicitly before
    // the card has loaded. Do not retain that read on every visited row.
    public BitmapSource? Thumbnail => CardImage?.ImageSource as BitmapSource ??
        (Clip.Thumbnail is { } data ? Pictures.Decode(data, 240) : null);
    public ImageBrush? CardImage { get; private set; }
    public bool HasCardThumbnail => CardImage != null;

    internal void SetCardThumbnail(BitmapSource? image)
    {
        if (CardImage?.ImageSource == image) return;
        // The decoder shares frozen pixels, not brushes. A recycled WPF
        // visual can hold its last brush after the binding is gone. Sever
        // that reference while allowing an independent reader to keep it.
        if (CardImage is { IsFrozen: false }) CardImage.ImageSource = null;
        CardImage = null;
        if (image != null)
        {
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            CardImage = brush;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardImage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCardThumbnail)));
    }

    internal void ReleaseThumbnail()
    {
        SetCardThumbnail(null);
        SetFileThumbnail(null);
    }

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
            : date.Date == now.Date.AddDays(-1) ? Words.YesterdayPrefix + date.ToString("HH:mm")
            : date.ToString(date.Year == now.Year ? Words.ShortDate : "yyyy/MM/dd",
                Words.IsChinese ? System.Globalization.CultureInfo.CurrentCulture : System.Globalization.CultureInfo.InvariantCulture);

    private string Describe(bool fileCard = false)
    {
        string source = DisplaySource(Clip.Source);
        string kind = Targets is { Count: > 1 } ? string.Format(Words.TargetCount, Targets.Count, Clip.KindName) : Clip.KindName;
        if (Clip.HasFormatting && Clip.Kind != Kind.Text) kind += Words.RichSuffix;
        if (Clip.FileImages.Length > 0) kind += Clip.FileImages.Length == 1 ? Words.SnapshotMark : string.Format(Words.SnapshotTotal, Clip.FileImages.Length);
        string description = string.IsNullOrEmpty(source) ? kind : $"{source}  ·  {kind}";
        if (fileCard)
        {
            if (Targets is { Count: > 1 })
                description = kind + (Clip.Title != "" ? "  ·  " + Clip.Title : "") + (source != "" ? "  ·  " + source : "");
            else if (Clip.Title != "") description = Clip.Title + "  ·  " + description;
        }
        return Clip.Hidden ? description + Words.HiddenSuffix : description;
    }

    public static string DisplaySource(string process) => SmartRule.SourceName(process);

    // Bound the pre-layout excerpt, even if the terms occur hundreds of
    // thousands of characters apart. Rich and plain captions share offsets.
    internal static IEnumerable<(int Start, int Length)> Snippets(string value, string[] terms)
    {
        const int max = 250;
        if (value.Length <= max) { yield return (0, value.Length); yield break; }
        var hits = terms.Take(CaptionLayout.MaxTerms).Select(word => (At: Results.Index(value, word), word.Length))
            .Where(hit => hit.At >= 0 && hit.At < value.Length).OrderBy(hit => hit.At).ToArray();
        int first = hits.Length == 0 ? 0 : hits[0].At;
        int start = first > 24 ? first - 10 : 0;
        (int, int) Range(int a, int b)
        {
            int earliest = Math.Max(0, a - 24), latest = Math.Min(value.Length, b + 24);
            while (a > earliest && !CaptionLayout.SafeBreak(value, a)) --a;
            while (b < latest && !CaptionLayout.SafeBreak(value, b)) ++b;
            if (a > 0 && char.IsLowSurrogate(value[a])) --a;
            if (b < value.Length && char.IsLowSurrogate(value[b])) ++b;
            return (a, b - a);
        }
        int end = Math.Min(start + max, value.Length);
        if (hits.All(hit => hit.At + hit.Length <= end))
        {
            yield return Range(start, end);
            yield break;
        }

        int budget = Math.Max(0, max - hits.Sum(hit => Math.Min(max, hit.Length))) / hits.Length;
        int left = -1, right = 0;
        foreach (var hit in hits)
        {
            int a = Math.Max(0, hit.At - Math.Min(10, budget / 3));
            int b = Math.Min(value.Length, a + Math.Min(max, hit.Length) + budget);
            if (left < 0 || a > right)
            {
                if (left >= 0) yield return Range(left, right);
                left = a;
            }
            right = Math.Max(right, b);
        }
        if (left >= 0) yield return Range(left, right);
    }

    private static string Snippet(string value, string[] terms)
    {
        var result = new System.Text.StringBuilder();
        int end = 0;
        foreach (var (start, length) in Snippets(value, terms))
        {
            if (start != 0) result.Append("…");
            result.Append(White.Replace(value.Substring(start, length), " ").Trim());
            end = start + length;
        }
        if (end < value.Length) result.Append("…");
        return result.ToString();
    }
}

public sealed partial class CaptionBlock : TextBlock
{
    public static readonly DependencyProperty PaperProperty = DependencyProperty.Register(nameof(Paper),
        typeof(Brush), typeof(CaptionBlock));
    public Brush? Paper { get => (Brush?)GetValue(PaperProperty); internal set => SetValue(PaperProperty, value); }

    private StyledText? styles;
    public bool FitSearch { get; set; }

    public CaptionBlock()
    {
        DataContextChanged += (_, e) =>
        {
            styles = null;
            var row = e.NewValue as Row;
            Render(row);
            if (IsLoaded) LoadStyles(row);
        };
        Loaded += (_, _) =>
        {
            if (DataContext is not Row row) return;
            if (Adaptive(row)) Render(row);
            LoadStyles(row);
        };
        SizeChanged += (_, e) =>
        {
            if (DataContext is Row row && Adaptive(row) &&
                (e.WidthChanged || e.HeightChanged && row.Clip.Kind == Kind.Files)) Render(row);
        };
    }

    private bool Adaptive(Row row) => HistoryCard && row.Clip.Kind == Kind.Files ||
        (HistoryCard || FitSearch) && row.Terms.Length > 0;

    internal void ResumeStyles()
    {
        if (styles == null && IsVisible && DataContext is Row row) LoadStyles(row);
    }

    private async void LoadStyles(Row? row)
    {
        if (row == null || !row.Clip.HasFormatting || row.Clip.Kind != Kind.Text ||
            row.Clip.Text.Length > 65536) return;
        // A card belongs to the history window hosting it. Only a detached
        // drag surface needs the application window as a fallback.
        var panel = Window.GetWindow(this) as MainWindow ?? Application.Current.MainWindow as MainWindow;
        if (panel == null) return;
        // Let layout recycle cells first. Never queue work for off-screen rows.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if (!IsVisible || DataContext != row || panel.ConservingMemory == true) return;
        try
        {
            var value = await panel.ReadStyles(row.Clip);
            if (DataContext != row || !IsVisible || !value.Styled || panel.ConservingMemory == true) return;
            var preview = new StyledText.Builder();
            if (row.Clip.Title != "") preview.Add(row.Clip.Title + "  ·  ");
            int end = 0;
            foreach (var (start, length) in Row.Snippets(value.Text, row.Terms))
            {
                bool space = false, first = true;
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
                end = start + length;
            }
            if (end < value.Text.Length) preview.Add("…");
            var snippet = preview.Build();
            if (snippet.Text != row.Caption || snippet.Pieces.Count > 96) return;
            styles = snippet;
            Render(row);
        }
        catch (Exception) { /* A stale attachment must leave the ordinary caption usable. */ }
    }

    private void Render(Row? row)
    {
        PreviewColors.Clear(this);
        Inlines.Clear();
        if ((HistoryCard || FitSearch) && ToolTip is TextBlock) ClearValue(ToolTipProperty);
        if (row == null || RenderFile(row)) return;
        var terms = row.Terms.Length <= CaptionLayout.MaxTerms ? row.Terms : row.Terms.Take(CaptionLayout.MaxTerms).ToArray();
        var display = styles;
        if (Adaptive(row))
        {
            var full = styles ?? StyledText.Plain(row.Caption);
            display = CaptionLayout.Fit(this, full, terms);
            if (display != full) ToolTip = FileLabel.Tip(row.Caption);
        }
        if (styles == null) AppendMatches(display?.Text ?? row.Caption, terms);
        else if (display != null) PreviewColors.Bind(this, Inlines, display, terms);
    }

    private void AppendMatches(string text, string[] terms, bool secondary = false) =>
        HighlightText(this, text, terms, secondary);

    internal static void HighlightText(TextBlock target, string text, string[] terms, bool secondary = false)
    {
        void Part(string label, bool highlighted = false)
        {
            var run = new Run(label);
            if (secondary && !highlighted) run.SetResourceReference(ForegroundProperty, "Secondary");
            if (highlighted) PreviewColors.Highlight(run);
            target.Inlines.Add(run);
        }
        int next = 0;
        foreach (var (start, length) in CaptionLayout.Marks(text, terms))
        {
            if (start > next) Part(text.Substring(next, start - next));
            Part(text.Substring(start, length), true);
            next = start + length;
        }
        if (next < text.Length) Part(text.Substring(next));
    }
}
