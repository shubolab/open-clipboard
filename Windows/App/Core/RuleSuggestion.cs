using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenClipboard.Core;

// Suggestions are derived from captured values, never a user title or a
// shortened display label. No path lookups, clipboard reads or app launches.
internal sealed class RuleSuggestion(string id, string label, Exclusion rule, bool editable = false, bool preselect = false)
{
    internal string Id { get; } = id;
    internal string Label { get; } = label;
    internal Exclusion Rule { get; } = rule;
    internal bool Editable { get; } = editable;
    internal bool Preselect { get; } = preselect;

    private const string PreviousImageRule = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|JFIF|JPEG|image/(?:png|jpeg|bmp))\z";
    private const string RasterRule = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|CF_TIFF|JFIF|JPEG|GIF|TIFF|image/(?:png|jpe?g|bmp|gif|tiff))\z";
    private const string VectorRule = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|CF_TIFF|JFIF|JPEG|GIF|TIFF|SVG|public\.svg-image|image/(?:png|jpe?g|bmp|gif|tiff|svg(?:\+xml)?))\z";
    private const string ImageRule = @"\A(?:PNG|CF_BITMAP|CF_DIB(?:V5)?|CF_TIFF|JFIF|JPEG|GIF|TIFF|SVG|public\.svg-image|ICO|com\.microsoft\.ico|image/(?:png|jpe?g|bmp|gif|tiff|svg(?:\+xml)?|x-icon|vnd\.microsoft\.icon))\z";
    internal static Exclusion Images() => new(ExclusionField.Format, Comparison.Regex, ImageRule, "图片格式");

    // Keep the previous "all bitmap formats" preset effective when the
    // reader gains new formats. Never broaden hand-edited expressions.
    internal static Exclusion UpgradeImages(Exclusion rule) =>
        rule is { Field: ExclusionField.Format, Comparison: Comparison.Regex, Name: "图片格式",
            CaseSensitive: false, Pattern: PreviousImageRule or RasterRule or VectorRule }
            ? new Exclusion(rule.Field, rule.Comparison, ImageRule, rule.Name, enabled: rule.Enabled, id: rule.Id)
            : rule;

    private static bool Fits(string text) => !string.IsNullOrWhiteSpace(text) &&
        Encoding.UTF8.GetByteCount(text) <= Exclusion.PatternLimit;

    internal static string Sample(string text)
    {
        int start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        int end = start;
        while (end < text.Length && end - start < 120 && text[end] is not ('\n' or '\r' or '\u2028' or '\u2029')) end++;
        if (end > start && char.IsHighSurrogate(text[end - 1])) end--;
        return text.Substring(start, end - start).TrimEnd();
    }

    internal static RuleSuggestion[] For(Clip item, int file = 0)
    {
        var result = new List<RuleSuggestion>();
        void Add(string id, string label, ExclusionField field, Comparison operation, string value,
            bool editable = false, bool selected = false)
        {
            if (Fits(value))
                result.Add(new RuleSuggestion(id, label, new Exclusion(field, operation, value), editable, selected));
        }

        if (item.Kind == Kind.Files)
        {
            var path = item.Paths[file];
            int separator = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            string name = path.Substring(separator + 1);
            Add("File", "文件名完全相同", ExclusionField.FileName, Comparison.Exact, name, selected: true);
            if (name.LastIndexOf('.') is int dot && dot > 0 && dot < name.Length - 1)
                Add("Extension", "同一扩展名", ExclusionField.FileName, Comparison.EndsWith, name.Substring(dot));
            if (separator > 0 && !(separator == 2 && path[1] == ':'))
                Add("Folder", "所在目录及其子目录", ExclusionField.Path, Comparison.StartsWith, path.Substring(0, separator + 1));
            Add("Path", "路径包含", ExclusionField.Path, Comparison.Contains, Fits(path) ? path : Sample(name), editable: true);
        }
        else if (item.Kind == Kind.Image)
        {
            if (item.Vector)
                Add("Vectors", "所有含 SVG 的复制", ExclusionField.Format, Comparison.Regex,
                    @"\A(?:SVG|public\.svg-image|image/svg(?:\+xml)?)\z", selected: true);
            result.Add(new RuleSuggestion("Images", "所有含图片的复制", Images()));
        }
        else if (item.Kind == Kind.Pdf)
            Add("Pdf", "所有含 PDF 的复制", ExclusionField.Format, Comparison.Regex,
                @"\A(?:Portable Document Format|PDF|application/pdf|Adobe PDF|com\.adobe\.pdf)\z", selected: true);
        else
        {
            string sample = Sample(item.Text);
            Add("Text", "文本包含", ExclusionField.Text, Comparison.Contains, sample, editable: true, selected: sample.Length >= 3);
            Add("Exact", "文本完全相同", ExclusionField.Text, Comparison.Exact, item.Text);
        }

        for (int i = 0; i < item.SuggestedFormats.Length; ++i)
            Add("Format" + i, "应用自定义格式", ExclusionField.Format, Comparison.Exact, item.SuggestedFormats[i]);

        string app = item.Source;
        if (ProcessNames.Valid(app) && !app.Equals("Open Clipboard", StringComparison.OrdinalIgnoreCase) &&
            !app.Equals("OpenClipboard", StringComparison.OrdinalIgnoreCase))
            Add("App", "来自 " + SmartRule.SourceName(app), ExclusionField.Application, Comparison.Exact, app);
        return result.ToArray();
    }

    // A single validation pass produces the complete replacement. An existing
    // disabled rule remains disabled until deliberately enabled in settings.
    internal static Exclusion[] Combine(Exclusion[] existing, IEnumerable<Exclusion> selected, out int duplicates)
    {
        var choices = selected.ToArray();
        var combined = RuleArchive.Merge(existing, choices);
        duplicates = existing.Length + choices.Length - combined.Length;
        return combined;
    }
}
