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
    // Settings deserialization can load Exclusion before the user language
    // is known. Never cache translated labels at type initialization.
    public static string[] Fields => [Words.Text, Words.FileName, Words.Path, Words.ClipboardFormat, Words.SourceApp];
    public static string[] Comparisons => [Words.Contains, Words.EqualsText, Words.StartsWith, Words.EndsWith, Words.Wildcard, Words.Regex];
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
        Comparisons[(int)Comparison] + (CaseSensitive ? Words.CaseSuffix : "");

    private Regex? expression;
    private Regex Expression => expression ??= new Regex(Comparison == Comparison.Glob ?
        @"\A" + Regex.Escape(Pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z" : Pattern,
        RegexOptions.CultureInvariant | (CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
        TimeSpan.FromMilliseconds(40));

    public void Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || Name == null || Name.Length > 48 || Name.Any(char.IsControl) ||
            !Enum.IsDefined(typeof(ExclusionField), Field) || !Enum.IsDefined(typeof(Comparison), Comparison))
            throw new InvalidDataException(Words.InvalidRule);
        if (string.IsNullOrEmpty(Pattern) || Pattern.IndexOf('\0') >= 0 || Encoding.UTF8.GetByteCount(Pattern) > PatternLimit)
            throw new InvalidDataException(Words.ConditionLimit);
        if (Comparison == Comparison.Glob && Field != ExclusionField.FileName)
            throw new InvalidDataException(Words.FileWildcards);
        if (PasteNowKind != null)
        {
            if (PasteNowCondition.Kind(Field, Comparison) != PasteNowKind ||
                PresetId != null && Encoding.UTF8.GetByteCount(PresetId) > PatternLimit)
                throw new InvalidDataException(Words.InvalidPortableRule);
            if (Field == ExclusionField.Format && !PasteNowCondition.SupportedType(Pattern, CaseSensitive))
                throw new InvalidDataException(Words.UnsupportedType);
        }
        if (Comparison is Comparison.Regex or Comparison.Glob)
        {
            try { _ = Expression; }
            catch (ArgumentException) { throw new InvalidDataException(Words.BadRegex); }
        }
    }

    public static void CheckAll(Exclusion[] rules)
    {
        if (rules.Length > Limit) throw new InvalidDataException(Words.MaxRules);
        var seen = new HashSet<string>();
        foreach (var rule in rules)
        {
            if (rule == null || !seen.Add(rule.Id)) throw new InvalidDataException(Words.RuleIdConflict);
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
        ExclusionField.Format => input.RuleFormats.Any(Matches),
        ExclusionField.Application => input.Source == "" || Matches(input.Source) || Matches(input.Source + ".exe"),
        _ => false
    });

    internal bool Matches(Bookmark link) => Enabled && Field == ExclusionField.Text && PasteNowKind == null &&
        (Matches(link.Address) || link.Title.Length > 0 && Matches(link.Title) ||
            link.Description.Length > 0 && Matches(link.Description));

    public static Exclusion[] Presets() =>
    [
        new(ExclusionField.Text, Comparison.Regex, @"\A\s*[0-9]{4,8}\s*\z", Words.NumericCodes),
        new(ExclusionField.Text, Comparison.Regex, @"(?:验证码|一次性密码|one.time code|OTP)\D{0,20}[0-9]{4,8}", Words.VerificationCodes),
        new(ExclusionField.FileName, Comparison.Regex, @"^\.env(?:\..+)?$", Words.EnvironmentFiles),
        new(ExclusionField.FileName, Comparison.Glob, "*.key", Words.KeyFiles),
        new(ExclusionField.Format, Comparison.Exact, "HTML Format", Words.HtmlCopies),
        new(ExclusionField.Text, Comparison.Contains, "PRIVATE KEY-----", Words.PrivateKeyBlock),
        new(ExclusionField.Text, Comparison.Regex, @"(?m)^[ \t]*authorization[ \t]*:[ \t]*bearer[ \t]+\S", Words.BearerAuth),
        new(ExclusionField.Text, Comparison.Contains, "otpauth://", Words.OneTimeSetup)
    ];
}

// Inputs never leave the process or survive as part of a rule hit. For a
// rejected item the result holds only a reason, format names and rule id.
internal sealed class CaptureInput(string source, string[] formats)
{
    public string Source { get; } = source;
    public string[] Formats { get; } = formats;
    // Include the derived pixel formats for privacy checks only. The
    // inspector and format suggestions still report the provider's names.
    private EmbeddedPictures? Embedded { get; set; }
    internal IEnumerable<string> RuleFormats => Embedded == null ? Formats : Formats.Concat(Embedded.FormatNames);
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
    internal PasteboardReference? Reference { get; set; }
    private string[]? ReferencePaths { get; set; }
    internal (string Name, byte[] Bytes)? ColorData { get; set; }
    public byte[]? Html { get; set; }
    internal bool HtmlFragment { get; set; }
    public byte[]? Rtf { get; set; }
    public (string Name, byte[] Bytes)? Pdf { get; set; }
    public byte[]? Bitmap { get; set; }
    public (string Name, byte[] Bytes)? Vector { get; set; }
    public RasterKind RasterType { get; set; } = RasterKind.Png;
    public long Size => (Reference?.Size ?? 0) + (ColorData?.Bytes.Length ?? 0) + (LinkList?.Bytes.Length ?? 0) +
        (Alternative?.Size ?? 0) + (long)(Text?.Length ?? 0) * 2 +
        (Html?.Length ?? 0) + (Rtf?.Length ?? 0) +
        (Bitmap?.Length ?? 0) + (Vector?.Bytes.Length ?? 0) + (Pdf?.Bytes.Length ?? 0) + Clip.PathLength(Paths) * 2;

    public CaptureResult Filter(Preferences settings)
    {
        CaptureResult Skip(string message) => new(message, Formats);
        if (settings.Paused) return Skip(Words.CaptureStopped);
        if (settings.IsExcluded(Source)) return Skip(Source == "" ? Words.UnknownSource : Words.ExcludedSource);
        if (Reference != null)
        {
            if (Reference.IsFile && !settings.Files) return Skip(Words.NoFiles);
            if (Reference.Resolve() is not { } value) return Skip(Reference.IsFile ? Words.BadFileList : Words.InvalidLinkList);
            return new CaptureInput(Source, Formats)
                { Text = value.Text, Html = value.Html, ReferencePaths = value.Paths }.Filter(settings);
        }
        bool compactSheet = !settings.KeepLargeExcel && Source.Equals("EXCEL", StringComparison.OrdinalIgnoreCase) &&
            (Html?.Length > 100000 || Html == null && Formats.Any(f => f.Equals("HTML Format", StringComparison.OrdinalIgnoreCase) ||
                TextRepresentations.Matches(TextRepresentations.Html, f)));
        // Convert companion HTML only after releasing the clipboard / OLE source.
        if (!compactSheet && HtmlFragment && Html != null && Text != null)
            return new CaptureInput(Source, Formats)
                { Text = Text, Html = AlternativeText.WrapHtml(Html, Text), Rtf = Rtf }.Filter(settings);
        if (LinkList is { } list && Paths.Length == 0)
        {
            var links = list.WebKit ? PropertyList.ReadLinks(list.Bytes) : BrowserLinks.ReadUris(list.Bytes);
            if (BrowserLinks.Windows(links) is not { } group) return Skip(Words.InvalidLinkList);
            return new CaptureInput(Source, Formats) { Text = group.Text, Html = group.Html }.Filter(settings);
        }
        if (Alternative != null && Text == null && Paths.Length == 0 && Pdf == null && Bitmap == null && Vector == null)
        {
            bool compact = !settings.KeepLargeExcel && Source.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)
                && Alternative.LargeSheet;
            if (Alternative.Resolve(compact) is not { } value)
            {
                if (compact) return Skip(Words.ExcelNoText);
                if (Alternative.Images() is not { } pictures) return Skip(Words.NoReadableText);
                if (!settings.Images) return Skip(Words.NoImages);
                return new CaptureInput(Source, Formats) { Embedded = pictures }.Filter(settings);
            }
            // Keep the queued byte count and original format names stable.
            // Apply the same rules (including bookmark destinations), size
            // limits and duplicate handling as a normal Unicode copy.
            return new CaptureInput(Source, Formats)
                { Text = value.Text, Html = value.Html, Rtf = value.Rtf }.Filter(settings);
        }
        if (ColorData is { } color && Text == null && Paths.Length == 0 && Pdf == null && Bitmap == null && Vector == null)
        {
            if (NativeColor.Read(color.Name, color.Bytes) is not ColorValue value) return Skip(Words.BadColor);
            // Keep the provider format for exclusion rules. Only a normalized
            // string can go to history, never the source's object archive.
            return new CaptureInput(Source, Formats) { Text = value.Hex }.Filter(settings);
        }
        if ((Paths.Length != 0 || Pdf != null) && !settings.Files) return Skip(Words.NoFiles);
        if (string.IsNullOrWhiteSpace(Text) && Paths.Length == 0 && Pdf == null && (Bitmap != null || Vector != null) && !settings.Images)
            return Skip(Words.NoImages);
        if (Paths.Length > Clip.MaxFiles) return Skip(Words.FileLimit);
        if (Clip.PathLength(Paths) > Clip.MaxPathText) return Skip(Words.PathLimit);
        if (Text?.Length > Clip.MaxCapturedText) return Skip(Words.TextTooLong);
        bool longText = Text?.Length > Clip.MaxText;
        if (!longText && !compactSheet && Paths.Length == 0 && !string.IsNullOrWhiteSpace(Text) && Html != null &&
            EmbeddedPictures.HasImageTag(Html) && StyledText.PicturesOnly(Html, null) is { } selected &&
            selected.MatchesLabels(Text!))
        {
            if (!settings.Images) return Skip(Words.NoImages);
            // Keep original plain text for exclusion checks and a searchable
            // title. Recopying a known group preserves its user-supplied title.
            return new CaptureInput(Source, Formats) { Embedded = selected, Text = Text }.Filter(settings);
        }

        // Selection-only history still stores the provider's rich formats.
        // When image capture is off, keep only the original Unicode text of
        // mixed content. Never change the queued input or diagnostic names.
        bool stripImages = false;
        var ruleInput = this;
        if (!compactSheet && Embedded == null && Paths.Length == 0 && !string.IsNullOrWhiteSpace(Text) &&
            (Html != null || Rtf != null) &&
            (!settings.Images || settings.Rules.Any(r => r.Enabled && r.Field == ExclusionField.Format)))
        {
            var (hasImages, types) = EmbeddedPictures.Indicators(Html, Rtf);
            stripImages = !settings.Images && hasImages;
            if (types.Length != 0)
                ruleInput = new CaptureInput(Source, [.. Formats, .. types]) { Text = Text };
        }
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
                if (!rule.Matches(ruleInput, paths)) continue;
                first ??= rule;
                skipped++;
                return true;
            }
            return false;
        }

        Entry ImageEntry()
        {
            if (RasterType == RasterKind.Tiff && TiffPages.Count(Bitmap!) > 1)
                return ArtworkProcess.ReadTiffGroup(Bitmap!, Source, default);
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
            // Check each foreign path against file rules, but always store
            // and paste the entire list as text, including repeated paths.
            else if (!Excluded(ReferencePaths ?? Paths))
            {
                Entry entry;
                if (Paths.Length != 0) entry = new Entry(Clip.FromFiles(Paths, Source));
                else if (Embedded != null)
                {
                    if (Embedded.ToEntry(Source) is not { } pictures) return Skip(Words.InvalidImage);
                    entry = Text != null && TitleResponse.Clean(Text) is { } title
                        ? new Entry(pictures.Item.With(title: title), pictures.Attachment) : pictures;
                }
                else if (!string.IsNullOrWhiteSpace(Text))
                {
                    if (settings.ItemMiB > 0 && Text!.Length * 2L > settings.ItemMiB * 1024L * 1024L)
                        return Skip(Words.OverClipLimit);
                    entry = ReferencePaths != null || longText || compactSheet || stripImages ? new Entry(Clip.FromPlainText(Text!, Source)) :
                        Entry.FromText(Text!, Source, Html, Rtf);
                }
                else if (Pdf is { } document)
                {
                    var bytes = PdfData.FromClipboard(document.Bytes);
                    if (!PdfData.Complete(bytes) || PdfData.Format(document.Name) == null)
                        return Skip(Words.BadPdf);
                    entry = Entry.FromPdf(bytes, Source, document.Name);
                }
                else if (Vector is { } svg)
                {
                    try { entry = VectorImage.Capture(svg.Bytes, Source, svg.Name); }
                    catch (InvalidDataException) when (Bitmap != null) { entry = ImageEntry(); }
                    catch (InvalidDataException) { return Skip(Words.SvgLimit); }
                }
                else if (Bitmap != null) entry = ImageEntry();
                else return Skip(Words.NoContent);
                if (!Fits(entry)) return Skip(Words.OverClipLimit);
                if (entry.Item.Bookmarks.Length > 0)
                {
                    foreach (var rule in settings.Rules)
                    {
                        if (!rule.Enabled || rule.Field != ExclusionField.Text) continue;
                        foreach (var link in entry.Item.Bookmarks)
                        {
                            if (timer.ElapsedMilliseconds > 500) throw new TimeoutException();
                            if (rule.Matches(link))
                                return new CaptureResult(Words.MatchedPrefix + Words.Quoted(rule.Label), Formats, [], rule.Id, 1);
                        }
                    }
                }
                saved.Add(entry);
            }
        }
        catch (Exception error) when (error is RegexMatchTimeoutException or TimeoutException)
        {
            return Skip(Words.RuleTimeout);
        }
        if (saved.Count != 0 && FormatHints.From(Formats) is { Length: > 0 } hints)
            for (int i = 0; i < saved.Count; i++)
                saved[i] = new Entry(saved[i].Item.With(suggestedFormats: hints), saved[i].Attachment);
        return new CaptureResult(first == null ? "" : Words.MatchedPrefix + Words.Quoted(first.Label), Formats, saved.ToArray(), first?.Id, skipped);
    }
}

internal sealed class CaptureResult(string reason, string[] formats, Entry[]? entries = null, string? match = null, int skipped = 0)
{
    public string Reason { get; } = reason;
    public string[] Formats { get; } = formats;
    public Entry[] Entries { get; } = entries ?? [];
    public string? Match { get; } = match;
    public int Skipped { get; } = skipped;
    public string Outcome => Entries.Length == 0 ? Words.SkippedPrefix + Reason :
        string.Format(Words.WouldCapture, Entries.Length) + (Skipped == 0 ? "" : string.Format(Words.WouldSkip, Skipped, Reason));
}
