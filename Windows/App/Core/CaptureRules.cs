using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenClipboard.Core;

internal enum ExclusionField { Text, FileName, Path, Format, Application }
internal enum Comparison { Contains, Exact, StartsWith, EndsWith, Glob, Regex }

[DataContract]
internal sealed class Exclusion
{
    public const int Limit = 128, PatternLimit = 1024;
    public static readonly string[] Fields = ["文本", "文件名", "文件路径", "剪贴板格式", "来源应用"];
    public static readonly string[] Comparisons = ["包含", "完全等于", "开头是", "结尾是", "通配符", "正则表达式"];
    [DataMember] public string Id { get; private set; }
    [DataMember] public string Name { get; private set; }
    [DataMember] public string Pattern { get; private set; }
    [DataMember] public ExclusionField Field { get; private set; }
    [DataMember] public Comparison Comparison { get; private set; }
    [DataMember] public bool CaseSensitive { get; private set; }
    [DataMember] public bool Enabled { get; private set; }
    [DataMember(EmitDefaultValue = false)] public string? PasteNowKind { get; private set; }
    [DataMember(EmitDefaultValue = false)] public string? PresetId { get; private set; }

    public Exclusion(ExclusionField field, Comparison comparison, string pattern, string name = "",
        bool sensitive = false, bool enabled = true, string? id = null, string? pasteNowKind = null, string? presetId = null)
    {
        Id = id ?? Guid.NewGuid().ToString("N");
        Name = name.Trim();
        Pattern = pasteNowKind == null || field == ExclusionField.Text ? pattern : pattern?.Trim() ?? "";
        Field = field;
        Comparison = comparison;
        CaseSensitive = sensitive;
        Enabled = enabled;
        PasteNowKind = pasteNowKind;
        PresetId = presetId;
    }

    public Exclusion Toggle() => new(Field, Comparison, Pattern, Name, CaseSensitive, !Enabled, Id, PasteNowKind, PresetId);
    internal Exclusion NewId() => new(Field, Comparison, Pattern, Name, CaseSensitive, Enabled, null, PasteNowKind, PresetId);
    public string Label => Name.Length > 0 ? Name : Fields[(int)Field] + " · " + Comparisons[(int)Comparison];
    public string Summary => (PasteNowKind == null ? "" : "PasteNow · ") + Fields[(int)Field] + " · " +
        Comparisons[(int)Comparison] + (CaseSensitive ? " · 区分大小写" : "");

    private Regex? expression;
    private Regex Expression => expression ??= new Regex(Comparison == Comparison.Glob ?
        @"\A" + Regex.Escape(Pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z" : Pattern,
        RegexOptions.CultureInvariant | (CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
        TimeSpan.FromMilliseconds(40));

    public void Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || Name == null || Name.Length > 48 || Name.Any(char.IsControl) ||
            !Enum.IsDefined(typeof(ExclusionField), Field) || !Enum.IsDefined(typeof(Comparison), Comparison))
            throw new InvalidDataException("请检查规则名称和条件。");
        if (string.IsNullOrEmpty(Pattern) || Pattern.IndexOf('\0') >= 0 || Encoding.UTF8.GetByteCount(Pattern) > PatternLimit)
            throw new InvalidDataException("匹配内容不能为空，最多 1,024 个 UTF-8 字节。");
        if (Comparison == Comparison.Glob && Field != ExclusionField.FileName)
            throw new InvalidDataException("通配符仅支持文件名，请选择其他匹配方式。");
        if (PasteNowKind != null)
        {
            if (PasteNowCondition.Kind(Field, Comparison) != PasteNowKind ||
                PresetId != null && Encoding.UTF8.GetByteCount(PresetId) > PatternLimit)
                throw new InvalidDataException("请检查 PasteNow 规则类型和条件。");
            if (Field == ExclusionField.Format && !PasteNowCondition.SupportedType(Pattern, CaseSensitive))
                throw new InvalidDataException("无法对应此类型，请使用 public.image、public.html 等支持的标识。");
        }
        if (Comparison is Comparison.Regex or Comparison.Glob)
        {
            try { _ = Expression; }
            catch (ArgumentException) { throw new InvalidDataException("正则表达式无效，请检查括号和转义。"); }
        }
    }

    public static void CheckAll(Exclusion[] rules)
    {
        if (rules.Length > Limit) throw new InvalidDataException("内容排除规则最多 128 条。");
        var seen = new HashSet<string>();
        foreach (var rule in rules)
        {
            if (rule == null || !seen.Add(rule.Id)) throw new InvalidDataException("排除规则标识重复或缺失。");
            rule.Validate();
        }
    }

    public bool SameAs(Exclusion other) => other.Field == Field && other.Comparison == Comparison && other.PasteNowKind == PasteNowKind &&
        other.CaseSensitive == CaseSensitive && string.Equals(other.Pattern, Pattern,
            CaseSensitive || Comparison == Comparison.Regex ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private bool Matches(string value)
    {
        var mode = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Comparison switch
        {
            Comparison.Contains => value.IndexOf(Pattern, mode) >= 0,
            Comparison.Exact => value.Equals(Pattern, mode),
            Comparison.StartsWith => value.StartsWith(Pattern, mode),
            Comparison.EndsWith => value.EndsWith(Pattern, mode),
            _ => Expression.IsMatch(value)
        };
    }

    private static string FileName(string path)
    {
        int split = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return path.Substring(split + 1);
    }

    // Evaluate file rules per path, never by concatenating two paths.
    public bool Matches(CaptureInput input, string[] paths) => Enabled && (PasteNowKind != null
        ? PasteNowCondition.Matches(this, input, paths, Matches) : Field switch
    {
        ExclusionField.Text => input.Text != null && Matches(input.Text),
        ExclusionField.FileName => paths.Any(p => Matches(FileName(p))),
        ExclusionField.Path => paths.Any(Matches),
        ExclusionField.Format => input.Formats.Any(Matches),
        ExclusionField.Application => input.Source == "" || Matches(input.Source) || Matches(input.Source + ".exe"),
        _ => false
    });

    internal bool Matches(Bookmark link) => Enabled && Field == ExclusionField.Text && PasteNowKind == null &&
        (Matches(link.Address) || link.Title.Length > 0 && Matches(link.Title) ||
            link.Description.Length > 0 && Matches(link.Description));

    public static Exclusion[] Presets() =>
    [
        new(ExclusionField.Text, Comparison.Regex, @"\A\s*[0-9]{4,8}\s*\z", "4–8 位纯数字验证码"),
        new(ExclusionField.Text, Comparison.Regex, @"(?:验证码|一次性密码|one.time code|OTP)\D{0,20}[0-9]{4,8}", "含验证码提示的文本"),
        new(ExclusionField.FileName, Comparison.Regex, @"^\.env(?:\..+)?$", "环境配置文件"),
        new(ExclusionField.FileName, Comparison.Glob, "*.key", "密钥文件"),
        new(ExclusionField.Format, Comparison.Exact, "HTML Format", "带 HTML 的剪贴板内容"),
        new(ExclusionField.Text, Comparison.Contains, "PRIVATE KEY-----", "私钥区块"),
        new(ExclusionField.Text, Comparison.Regex, @"(?m)^[ \t]*authorization[ \t]*:[ \t]*bearer[ \t]+\S", "Bearer 授权请求头"),
        new(ExclusionField.Text, Comparison.Contains, "otpauth://", "一次性密码设置链接")
    ];
}

// Inputs never leave the process or survive as part of a rule hit. For a
// rejected item the result holds only a reason, format names and rule id.
internal sealed class CaptureInput(string source, string[] formats)
{
    public string Source { get; } = source;
    public string[] Formats { get; } = formats;
    public string[] Paths { get; set; } = [];
    private string? text, portableText;
    private string[]? portablePaths;
    public string? Text
    {
        get => text;
        set { text = value; portableText = null; portablePaths = null; }
    }
    internal string? PortableText => text == null ? null : portableText ??= PasteNowCondition.Prefix(text);
    internal string[] PortablePaths => portablePaths ??= PasteNowCondition.TextPaths(PortableText);
    internal AlternativeText? Alternative { get; set; }
    internal (byte[] Bytes, bool WebKit)? LinkList { get; set; }
    public byte[]? Html { get; set; }
    public byte[]? Rtf { get; set; }
    public (string Name, byte[] Bytes)? Pdf { get; set; }
    public byte[]? Bitmap { get; set; }
    public (string Name, byte[] Bytes)? Vector { get; set; }
    public RasterKind RasterType { get; set; } = RasterKind.Png;
    public long Size => (LinkList?.Bytes.Length ?? 0) + (Alternative?.Size ?? 0) + (long)(Text?.Length ?? 0) * 2 +
        (Html?.Length ?? 0) + (Rtf?.Length ?? 0) +
        (Bitmap?.Length ?? 0) + (Vector?.Bytes.Length ?? 0) + (Pdf?.Bytes.Length ?? 0) + Clip.PathLength(Paths) * 2;

    public CaptureResult Filter(Preferences settings)
    {
        CaptureResult Skip(string message) => new(message, Formats);
        if (settings.Paused) return Skip("记录已暂停");
        if (settings.IsExcluded(Source)) return Skip(Source == "" ? "无法确认来源应用" : "已排除来源应用");
        if (LinkList is { } list && Paths.Length == 0)
        {
            var links = list.WebKit ? PropertyList.ReadLinks(list.Bytes) : BrowserLinks.ReadUris(list.Bytes);
            if (BrowserLinks.Windows(links) is not { } group) return Skip("网址列表不完整、超限或包含不支持的地址");
            return new CaptureInput(Source, Formats) { Text = group.Text, Html = group.Html }.Filter(settings);
        }
        if (Alternative != null && Text == null && Paths.Length == 0 && Pdf == null && Bitmap == null && Vector == null)
        {
            bool compact = !settings.KeepLargeExcel && Source.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)
                && Alternative.LargeSheet;
            if (Alternative.Resolve(compact) is not { } value)
                return Skip(compact ? "Excel 表格过大且未提供纯文本" : "无法从剪贴板格式提取有效文字");
            // Keep the queued byte count and original format names stable.
            // Apply the same rules (including bookmark destinations), size
            // limits and duplicate handling as a normal Unicode copy.
            return new CaptureInput(Source, Formats)
                { Text = value.Text, Html = value.Html, Rtf = value.Rtf }.Filter(settings);
        }
        if ((Paths.Length != 0 || Pdf != null) && !settings.Files) return Skip("未开启文件记录");
        if (string.IsNullOrWhiteSpace(Text) && Paths.Length == 0 && Pdf == null && (Bitmap != null || Vector != null) && !settings.Images)
            return Skip("未开启图片记录");
        if (Paths.Length > Clip.MaxFiles) return Skip("文件超过 10,000 项");
        if (Clip.PathLength(Paths) > Clip.MaxPathText) return Skip("文件路径合计超过 4 MiB");
        if (Text?.Length > Clip.MaxText) return Skip("文本长度超出限制");

        int skipped = 0;
        Exclusion? first = null;
        var saved = new List<Entry>();
        var timer = Stopwatch.StartNew();
        bool Excluded(string[] paths)
        {
            foreach (var rule in settings.Rules)
            {
                if (!rule.Enabled) continue;
                if (timer.ElapsedMilliseconds > 500) throw new TimeoutException();
                if (!rule.Matches(this, paths)) continue;
                first ??= rule;
                skipped++;
                return true;
            }
            return false;
        }

        Entry ImageEntry()
        {
            var png = Raster.ToPng(Bitmap!, RasterType);
            return new Entry(Clip.FromImage(png, Source), png);
        }
        bool Fits(Entry entry) => settings.ItemMiB == 0 || entry.Item.AttachmentCost <= settings.ItemMiB * 1024L * 1024L;
        try
        {
            if (settings.SplitFiles && Paths.Length > 1)
            {
                foreach (var path in Paths.Distinct(StringComparer.Ordinal))
                    if (!Excluded([path])) saved.Add(new Entry(Clip.FromFiles([path], Source)));
            }
            else if (!Excluded(Paths))
            {
                Entry entry;
                if (Paths.Length != 0) entry = new Entry(Clip.FromFiles(Paths, Source));
                else if (!string.IsNullOrWhiteSpace(Text))
                {
                    bool compact = !settings.KeepLargeExcel && Source.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)
                        && Html?.Length > 100000;
                    entry = compact ? new Entry(Clip.FromText(Text!, Source)) : Entry.FromText(Text!, Source, Html, Rtf);
                }
                else if (Pdf is { } document)
                {
                    var bytes = PdfData.FromClipboard(document.Bytes);
                    if (!PdfData.Complete(bytes) || PdfData.Format(document.Name) == null)
                        return Skip("无法识别 PDF 或超过 12 MiB");
                    entry = Entry.FromPdf(bytes, Source, document.Name);
                }
                else if (Vector is { } svg)
                {
                    try { entry = VectorImage.Capture(svg.Bytes, Source, svg.Name); }
                    catch (InvalidDataException) when (Bitmap != null) { entry = ImageEntry(); }
                    catch (InvalidDataException) { return Skip("仅支持 512 KiB 以内的简单静态 SVG"); }
                }
                else if (Bitmap != null) entry = ImageEntry();
                else return Skip("没有支持的内容");
                if (!Fits(entry)) return Skip("超出单条内容大小上限");
                if (entry.Item.Bookmarks.Length > 0)
                {
                    foreach (var rule in settings.Rules)
                    {
                        if (!rule.Enabled || rule.Field != ExclusionField.Text) continue;
                        foreach (var link in entry.Item.Bookmarks)
                        {
                            if (timer.ElapsedMilliseconds > 500) throw new TimeoutException();
                            if (rule.Matches(link))
                                return new CaptureResult("命中「" + rule.Label + "」", Formats, [], rule.Id, 1);
                        }
                    }
                }
                saved.Add(entry);
            }
        }
        catch (Exception error) when (error is RegexMatchTimeoutException or TimeoutException)
        {
            return Skip("规则检查超时，已跳过整次记录");
        }
        if (saved.Count != 0 && FormatHints.From(Formats) is { Length: > 0 } hints)
            for (int i = 0; i < saved.Count; i++)
                saved[i] = new Entry(saved[i].Item.With(suggestedFormats: hints), saved[i].Attachment);
        return new CaptureResult(first == null ? "" : "命中「" + first.Label + "」", Formats, saved.ToArray(), first?.Id, skipped);
    }
}

internal sealed class CaptureResult(string reason, string[] formats, Entry[]? entries = null, string? match = null, int skipped = 0)
{
    public string Reason { get; } = reason;
    public string[] Formats { get; } = formats;
    public Entry[] Entries { get; } = entries ?? [];
    public string? Match { get; } = match;
    public int Skipped { get; } = skipped;
    public string Outcome => Entries.Length == 0 ? "跳过 · " + Reason :
        $"可记录 {Entries.Length} 条" + (Skipped == 0 ? "" : $"，跳过 {Skipped} 条 · {Reason}");
}
