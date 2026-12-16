using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal enum OutputFormat { Numbered, Dash, Star, RemoveMarkers, Markdown, Paths, Hex, Rgb, RecordLink, WebAddresses, WebTitles, FilePictures, SnapshotPictures }

// Selection order comes from the visible results. Never write an intermediate
// format to history or the clipboard. Each conversion either succeeds in full
// or stops before acquiring the clipboard.
internal static class TextOutput
{
    public const int MaxBytes = 32 * 1024 * 1024;
    private static readonly char[] Breaks = ['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029'];

    public static string Label(OutputFormat format) => format switch
    {
        OutputFormat.Numbered => Words.Numbers,
        OutputFormat.Dash => Words.Dashes,
        OutputFormat.Star => Words.Asterisks,
        OutputFormat.RemoveMarkers => Words.RemoveBullets,
        OutputFormat.Markdown => "Markdown",
        OutputFormat.WebAddresses => Words.UrlsOnly,
        OutputFormat.WebTitles => Words.TitlesAndUrls,
        OutputFormat.Paths => Words.FullPaths,
        OutputFormat.FilePictures => Words.EmbedFiles,
        OutputFormat.SnapshotPictures => Words.EmbedSnapshots,
        OutputFormat.RecordLink => Words.ClipLink,
        OutputFormat.Hex => Words.HexColor,
        OutputFormat.Rgb => Words.RgbColor,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    // Most browser CF_UNICODETEXT alternatives contain only the visible
    // captions. Preserve destinations when flattening a verified group, while
    // leaving the original Unicode, HTML and RTF formats entirely untouched.
    internal static string Plain(Clip item) => item.Bookmarks.Length > 1
        ? string.Join("\r\n", item.Bookmarks.Select(b => b.Plain)) : item.Text;

    // Measure the actual output in UTF-8, including CRLF and any URLs
    // introduced by a plain-text bookmark expansion. Do not allocate the
    // joined buffer until the entire selection is known to fit.
    internal static string Combine(Clip[] selected, Func<Clip, string> render,
        CancellationToken token = default, int limit = MaxBytes)
    {
        var parts = new string[selected.Length];
        long remaining = Math.Min(MaxBytes, limit) - 2L * Math.Max(0, selected.Length - 1);
        for (int i = 0; i < parts.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            string part = render(selected[i]);
            remaining -= Encoding.UTF8.GetByteCount(part);
            if (remaining < 0) throw new InvalidOperationException(Words.MergedTextLimit);
            parts[i] = part;
        }
        token.ThrowIfCancellationRequested();
        return string.Join("\r\n", parts);
    }

    internal static string CombinePlain(Clip[] selected, CancellationToken token = default) =>
        Combine(selected, Plain, token);

    public static string[] Links(string text)
    {
        string value = text.Trim();
        if (!value.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return [];
        var urls = new List<string>();
        foreach (var line in Lines(value))
        {
            if (urls.Count == 128 || line.Length == 0 || Encoding.UTF8.GetByteCount(line) > 8192 ||
                WebAddress.Parse(line) == null) return [];
            urls.Add(line);
        }
        return urls.ToArray();
    }

    public static string Hex(string color)
    {
        string code = color.Trim().TrimStart('#').ToUpperInvariant();
        if (code.Length == 3) code = string.Concat(code.Select(c => new string(c, 2)));
        if (code.Length != 6 || !code.All(Uri.IsHexDigit)) throw new InvalidDataException(Words.BadColor);
        return "#" + code;
    }

    public static string Rgb(string color)
    {
        string hex = Hex(color);
        int Part(int i) => Convert.ToInt32(hex.Substring(i, 2), 16);
        return $"rgb({Part(1)}, {Part(3)}, {Part(5)})";
    }

    private static IEnumerable<string> Lines(string value)
    {
        int start = 0;
        while (start < value.Length)
        {
            int end = value.IndexOfAny(Breaks, start);
            if (end < 0) end = value.Length;
            yield return value.Substring(start, end - start).Trim();
            start = end + 1;
            if (start < value.Length && value[end] == '\r' && value[start] == '\n') start++;
        }
    }

    private static int Prefix(string line, int number)
    {
        if (line.Length < 2) return 0;
        if (line[0] is '-' or '*' && line[1] == ' ') return 2;
        if (line[0] is < '0' or > '9') return 0;
        var expected = number.ToString(CultureInfo.InvariantCulture) + ". ";
        return line.StartsWith(expected, StringComparison.Ordinal) ? expected.Length : 0;
    }

    public static bool Marked(Clip[] items, CancellationToken token = default)
    {
        int number = 0;
        foreach (var item in items)
        foreach (var line in Lines(item.Text))
        {
            token.ThrowIfCancellationRequested();
            if (Prefix(line, ++number) != 0) return true;
        }
        return false;
    }

    private static string Markdown(string title, string url)
    {
        var label = new StringBuilder("[");
        foreach (char c in title.Length == 0 ? url : title)
        {
            if ("\\[]!*_~<>&\u0060".IndexOf(c) >= 0) label.Append('\\');
            label.Append(c);
        }
        string destination = new Uri(url, UriKind.Absolute).AbsoluteUri.Replace("(", "%28").Replace(")", "%29");
        return label.Append("](").Append(destination).Append(')').ToString();
    }

    public static string Format(Clip[] selected, OutputFormat format, CancellationToken token = default, int limit = MaxBytes,
        bool demo = false)
    {
        if (format == OutputFormat.RecordLink && selected.Length != 1)
            throw new InvalidOperationException(Words.OneClipLink);
        int remaining = Math.Min(MaxBytes, limit);
        var output = new StringBuilder();
        int number = 0;
        void Append(string value)
        {
            token.ThrowIfCancellationRequested();
            int size = Encoding.UTF8.GetByteCount(value);
            if (size > remaining) throw new InvalidOperationException(Words.ConversionLimit);
            remaining -= size;
            output.Append(value);
        }
        void Join(string value)
        {
            if (output.Length > 0) Append("\r\n");
            Append(value);
        }
        foreach (var item in selected)
        {
            token.ThrowIfCancellationRequested();
            switch (format)
            {
                case OutputFormat.RecordLink:
                    Append(new ClipLink(item.Id, demo).Address);
                    break;
                case OutputFormat.WebAddresses:
                case OutputFormat.WebTitles:
                case OutputFormat.Markdown:
                    var links = Bookmark.For(item);
                    if (!item.Editable || links.Length == 0) throw new InvalidOperationException(Words.SelectValidUrl);
                    foreach (var link in links)
                    {
                        string title = links.Length == 1 && item.Title.Length > 0 ? item.Title : link.Title;
                        if (format == OutputFormat.Markdown) Join(Markdown(title, link.Address));
                        else
                        {
                            if (format == OutputFormat.WebTitles && title != "" && title != link.Address) Join(title);
                            Join(link.Address);
                        }
                    }
                    break;
                case OutputFormat.Paths:
                    if (item.Kind != Kind.Files) throw new InvalidOperationException(Words.SelectFiles);
                    foreach (string path in item.Paths) Join(path);
                    break;
                case OutputFormat.Hex:
                case OutputFormat.Rgb:
                    if (item.Kind != Kind.Color) throw new InvalidOperationException(Words.SelectColors);
                    Join(format == OutputFormat.Hex ? Hex(item.Text) : Rgb(item.Text));
                    break;
                default:
                    if (!item.Editable) throw new InvalidOperationException(Words.SelectText);
                    foreach (var line in Lines(item.Text))
                    {
                        token.ThrowIfCancellationRequested();
                        ++number;
                        if (line.Length == 0 && format != OutputFormat.RemoveMarkers) continue;
                        Append(format switch
                        {
                            OutputFormat.RemoveMarkers => line.Substring(Prefix(line, number)),
                            OutputFormat.Numbered => number.ToString(CultureInfo.InvariantCulture) + ". " + line,
                            OutputFormat.Dash => "- " + line,
                            OutputFormat.Star => "* " + line,
                            _ => throw new ArgumentOutOfRangeException(nameof(format))
                        });
                        Append("\r\n");
                    }
                    break;
            }
        }
        if (output.Length == 0) throw new InvalidOperationException(Words.NothingToConvert);
        return output.ToString();
    }
}
