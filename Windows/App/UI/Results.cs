using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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

internal enum Filter { All, Pinned, Text, Image, Link, Files }

internal static class Results
{
    internal static readonly string[] Labels = ["全部", "置顶", "文本", "图片", "链接", "文件"];
    private static readonly CompareInfo Compare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;
    private const CompareOptions Flags = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreNonSpace;

    internal static int Index(string text, string term, int start = 0) => Compare.IndexOf(text, term, start, Flags);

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
                        ? Compare.LastIndexOf(text, term, origin, Flags)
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

    public static Row[] Find(IEnumerable<Clip> items, Filter filter, string query, DateTime now, CancellationToken token = default)
    {
        var terms = query.Split([' ', '\t', '\r', '\n', '\u3000'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        return items.Where(c => filter switch
            {
                Filter.Pinned => c.Pinned,
                Filter.Text => c.Kind is Kind.Text or Kind.Color,
                Filter.Image => c.Kind == Kind.Image,
                Filter.Link => c.Kind == Kind.Link,
                Filter.Files => c.Kind == Kind.Files,
                _ => true
            })
            .Where(c =>
            {
                token.ThrowIfCancellationRequested();
                return terms.All(term => Index(c.Source, term) >= 0 || Index(Row.DisplaySource(c.Source), term) >= 0 ||
                    Index(c.KindName, term) >= 0 || Index(c.Title, term) >= 0 || Index(c.Text, term) >= 0);
            })
            .Select(c => new Row(c, terms, now))
            .ToArray();
    }
}

internal sealed class Row : INotifyPropertyChanged
{
    public Clip Clip { get; }
    public string Caption { get; }
    public string Original { get; }
    public string[] Terms { get; }
    public string Type => Clip.Kind.ToString();
    public string Meta { get; }
    public string When { get; }
    public string Date => Clip.CopiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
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
    public Brush? Swatch => Clip.Kind == Kind.Color ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(Clip.Text.Trim())) : null;
    private BitmapSource? thumbnail;
    public BitmapSource? Thumbnail => Clip.Thumbnail == null ? null : thumbnail ??= Pictures.Decode(Clip.Thumbnail);
    private static readonly Regex White = new(@"\s+");

    public Row(Clip clip, string[] terms, DateTime now)
    {
        Clip = clip;
        Terms = terms;
        string source = DisplaySource(clip.Source);
        DateTime date = clip.CopiedUtc.ToLocalTime();
        When = date.Date == now.Date ? date.ToString("HH:mm")
            : date.Date == now.Date.AddDays(-1) ? "昨天 " + date.ToString("HH:mm")
            : date.ToString(date.Year == now.Year ? "M 月 d 日" : "yyyy/MM/dd");
        Original = clip.Kind switch
        {
            Kind.Image => $"{clip.Width} × {clip.Height} 像素",
            Kind.Files when !terms.Any(t => Results.Index(clip.Text, t) >= 0) =>
                string.Join("、", clip.Paths.Take(3).Select(p => p.Substring(p.LastIndexOf('\\') + 1))),
            _ => Snippet(clip.Text, terms)
        };
        Caption = clip.Title.Length == 0 ? Original : clip.Title + "  ·  " + Original;
        string kind = clip.Kind == Kind.Files && clip.Paths.Length > 1 ? $"{clip.Paths.Length} 个文件" : clip.KindName;
        if (clip.HasFormatting && clip.Kind != Kind.Text) kind += " · 富文本";
        Meta = string.IsNullOrEmpty(source) ? kind : $"{source}  ·  {kind}";
    }

    public static string DisplaySource(string process) => process.ToLowerInvariant() switch
    {
        "explorer" => "文件资源管理器", "msedge" => "Edge", "chrome" => "Chrome", "code" => "VS Code",
        "firefox" => "Firefox", "notepad" => "记事本", "mspaint" => "画图", "winword" => "Word",
        "excel" => "Excel", "powerpnt" => "PowerPoint", "wechat" or "weixin" => "微信",
        "windowsterminal" => "终端", "snippingtool" or "screenclippinghost" => "截图工具", _ => process
    };

    private static string Snippet(string value, string[] terms)
    {
        int first = terms.Select(term => Results.Index(value, term)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        int start = first > 24 ? first - 10 : 0;
        if (start > 0 && char.IsLowSurrogate(value[start])) start--;
        int length = Math.Min(value.Length - start, 250);
        if (length > 0 && char.IsHighSurrogate(value[start + length - 1])) length--;
        string text = White.Replace(value.Substring(start, length), " ").Trim();
        return (start == 0 ? "" : "…") + text + (start + length < value.Length ? "…" : "");
    }
}

public sealed class CaptionBlock : TextBlock
{
    public CaptionBlock() => DataContextChanged += (_, e) =>
    {
        Inlines.Clear();
        if (e.NewValue is not Row row) return;
        string text = row.Caption;
        while (text.Length > 0)
        {
            var next = row.Terms.Select(term => (Index: Results.Index(text, term), term.Length))
                .Where(match => match.Index >= 0 && match.Index < text.Length).OrderBy(match => match.Index).FirstOrDefault();
            if (next.Length == 0)
            {
                Inlines.Add(text);
                break;
            }
            if (next.Index > 0) Inlines.Add(text.Substring(0, next.Index));
            int length = Math.Min(next.Length, text.Length - next.Index);
            var run = new Run(text.Substring(next.Index, length));
            run.SetResourceReference(BackgroundProperty, "Highlight");
            Inlines.Add(run);
            text = text.Substring(next.Index + length);
        }
    };
}
