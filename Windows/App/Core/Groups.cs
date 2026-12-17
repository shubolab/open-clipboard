using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace OpenClipboard.Core;

// Persisted numeric values in encrypted group plans and archives. Append only.
internal enum RuleField { Date, Kind, Contains, Excludes, Source, Extension, Body, FileSuffix, UniformType, PastDays, HistorySearch, PortableDate }

[DataContract]
internal sealed class SmartRule
{
    [DataMember] public RuleField Field { get; private set; }
    [DataMember] public string Value { get; private set; }
    public static readonly string[] Dates = ["今天", "昨天", "本周", "本月", "今年"];
    public static readonly string[] Kinds = ["文本", "富文本", "图片", "链接", "文件", "颜色"];
    private static readonly CompareInfo Compare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;
    private const CompareOptions Flags = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreNonSpace;
    public static int Index(string text, string term, int start = 0) => Compare.IndexOf(text, term, start, Flags);
    public static int LastIndex(string text, string term, int start) => Compare.LastIndexOf(text, term, start, Flags);

    // IndexOf ignores accents and width, so an occurrence can occupy a
    // different number of UTF-16 units than the search word (e.g. résumé).
    internal static int MatchedLength(string text, int start, string term)
    {
        int available = text.Length - start;
        int expected = Math.Min(available, term.Length);
        bool Same(int size) => Compare.Compare(text, start, size, term, 0, term.Length, Flags) == 0;
        if (Same(expected)) return expected;
        for (int delta = 1; delta <= 16; delta++)
        {
            if (delta < expected && Same(expected - delta)) return expected - delta;
            if (delta <= available - expected && Same(expected + delta)) return expected + delta;
        }
        return expected;
    }

    public SmartRule(RuleField field, string value)
    {
        Field = field;
        Value = field switch
        {
            RuleField.Body or RuleField.UniformType => value,
            RuleField.FileSuffix => NormalizeSuffix(value),
            _ => value.Trim()
        };
    }

    private static string NormalizeSuffix(string value)
    {
        int first = 0;
        while (first < value.Length && (value[first] is '*' or '.' || char.IsWhiteSpace(value[first]))) first++;
        return value.Substring(first).TrimEnd().ToLowerInvariant();
    }

    internal bool NeedsPortableArchive => Field > RuleField.Body ||
        Field == RuleField.Body && (Value.Length > 1024 || Value != Value.Trim());
    internal bool MultipleKinds => Field == RuleField.Kind && Value.Contains(',');

    internal static int ValueLimit(RuleField field) => field == RuleField.Body ? 4096 : 1024;

    internal bool Days(out int days) =>
        int.TryParse(Value, NumberStyles.None, CultureInfo.InvariantCulture, out days) && days is >= 0 and <= 365000;

    private string[]? queryTerms;
    private const CompareOptions Literal = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth;

    // Existing groups can contain either a process id or its friendly
    // name. Index both localized names even when the UI language changes.
    internal static (string Zh, string En) SourceNames(string process) => process.ToLowerInvariant() switch
    {
        "explorer" => ("文件资源管理器", "File Explorer"), "msedge" => ("Edge", "Edge"),
        "chrome" => ("Chrome", "Chrome"), "code" => ("VS Code", "VS Code"), "firefox" => ("Firefox", "Firefox"),
        "notepad" => ("记事本", "Notepad"), "mspaint" => ("画图", "Paint"), "winword" => ("Word", "Word"),
        "excel" => ("Excel", "Excel"), "powerpnt" => ("PowerPoint", "PowerPoint"), "wechat" or "weixin" => ("微信", "WeChat"),
        "windowsterminal" => ("终端", "Terminal"), "snippingtool" or "screenclippinghost" => ("截图工具", "Snipping Tool"),
        _ => (process, process)
    };

    public static string SourceName(string process)
    {
        var names = SourceNames(process);
        return Words.IsChinese ? names.Zh : names.En;
    }

    internal static bool MatchesSource(string source, string value)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (string.Equals(source, value, comparison) || string.Equals(source + ".exe", value, comparison)) return true;
        var names = SourceNames(source);
        return string.Equals(value, names.Zh, comparison) || string.Equals(value, names.En, comparison);
    }

    private bool SpecificDate(out DateTime value) =>
        DateTime.TryParseExact(Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    private string[]? values;
    private string[] Values() => values ??= Value.Split([',', '，', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();

    internal string[] SourceValues => Field == RuleField.Source ? Values() : [];

    public void Validate()
    {
        if (!Enum.IsDefined(typeof(RuleField), Field) || string.IsNullOrEmpty(Value) ||
            Field != RuleField.Body && string.IsNullOrWhiteSpace(Value) || Value.Contains('\0') || Value.Length > ValueLimit(Field))
            throw new InvalidDataException(Words.EnterAllConditions);
        if (Field is RuleField.Date or RuleField.PortableDate && !Dates.Contains(Value) && !SpecificDate(out _))
            throw new InvalidDataException(Words.InvalidDate);
        if (Field == RuleField.PastDays && !Days(out _))
            throw new InvalidDataException(Words.DayRange);
        if (Field == RuleField.Body && Encoding.UTF8.GetByteCount(Value) > 4096)
            throw new InvalidDataException(Words.BodySize);
        if (Field == RuleField.FileSuffix && (NormalizeSuffix(Value) != Value || Encoding.UTF8.GetByteCount(Value) > 1024))
            throw new InvalidDataException(Words.ExtensionSize);
        if (Field == RuleField.UniformType && !PasteNowFields.ValidType(Value))
            throw new InvalidDataException(Words.TypeSize);
        if (Field == RuleField.Kind && (Values().Length is < 1 or > 6 || Values().Any(v => !Kinds.Contains(v)) ||
            string.Join(",", Values().Distinct()) != Value)) throw new InvalidDataException(Words.ChooseKind);
        if (Field is RuleField.Source or RuleField.Extension && Values().Length == 0)
            throw new InvalidDataException(Words.ChooseAppOrSuffix);
    }

    public bool Matches(Clip item, DateTime today)
    {
        switch (Field)
        {
            case RuleField.Body:
                return PasteNowFields.Body(item) is string body && Compare.IndexOf(body, Value, Literal) >= 0;
            case RuleField.FileSuffix:
                return (item.Portable is { } imported ? imported.Primary == "public.file-url" : item.Kind == Kind.Files) &&
                    PasteNowFields.Body(item) is string path && Compare.IsSuffix(path, "." + Value, Literal);
            case RuleField.UniformType:
                var (primary, secondary) = PasteNowFields.Types(item);
                return Value == primary || Value == secondary;
            case RuleField.HistorySearch:
                return HistorySearch.Matches(item, queryTerms ??= HistorySearch.Terms(Value));
            case RuleField.PastDays:
                return Days(out int days) && today.ToUniversalTime() - item.CopiedUtc <= TimeSpan.FromDays(days);
            case RuleField.PortableDate:
                return PortableDate(item.CopiedUtc, today.Date);
            case RuleField.Contains:
            case RuleField.Excludes:
                bool found = Index(item.Title, Value) >= 0 || Index(item.Text, Value) >= 0 ||
                    item.Bookmarks.Any(link => Index(link.Title, Value) >= 0 || Index(link.Address, Value) >= 0 ||
                        Index(link.Description, Value) >= 0);
                return Field == RuleField.Contains ? found : !found;
            case RuleField.Source:
                return Values().Any(v => MatchesSource(item.Source, v));
            case RuleField.Kind:
                return Values().Any(kind => kind switch
                {
                    "文本" => item.Kind is Kind.Text or Kind.Color,
                    "富文本" => item.HasFormatting,
                    "文件" => item.Kind is Kind.Files or Kind.Pdf || item.Portable?.Primary == "public.file-url",
                    // Values are persisted tokens. Localized display names
                    // and more specific labels such as SVG must not decide
                    // whether a clip belongs to a smart group.
                    "图片" => item.Kind == Kind.Image,
                    "链接" => item.Kind == Kind.Link,
                    "颜色" => item.Kind == Kind.Color,
                    _ => false
                });
            case RuleField.Extension:
                if (item.Kind == Kind.Pdf)
                    return Values().Any(v => v.TrimStart('*', '.').Equals("pdf", StringComparison.OrdinalIgnoreCase));
                if (item.Kind != Kind.Files && item.Portable?.Primary != "public.file-url") return false;
                var extensions = Values().Select(v => "." + v.TrimStart('*', '.')).ToArray();
                var paths = item.Kind == Kind.Files ? item.Paths : item.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                return paths.Any(p => extensions.Any(ext => ext.Length > 1 && p.EndsWith(ext, StringComparison.OrdinalIgnoreCase)));
            case RuleField.Date:
                DateTime date = item.CopiedUtc.ToLocalTime().Date;
                today = today.Date;
                return Value switch
                {
                    "今天" => date == today,
                    "昨天" => date == today.AddDays(-1),
                    "本周" => (date - today).Days + ((int)today.DayOfWeek + 6) % 7 is >= 0 and < 7,
                    "本月" => date.Year == today.Year && date.Month == today.Month,
                    "今年" => date.Year == today.Year,
                    _ => SpecificDate(out var wanted) && date == wanted
                };
            default: return false;
        }
    }

    // The imported intervals on main use an inclusive upper boundary.
    // Yesterday is a fixed 24-hour span. Weeks start on Monday.
    private bool PortableDate(DateTime copied, DateTime day)
    {
        if (Value == "昨天")
        {
            TimeSpan elapsed = day.ToUniversalTime() - copied;
            return elapsed >= TimeSpan.Zero && elapsed <= TimeSpan.FromDays(1);
        }
        var local = copied.ToLocalTime();
        if (SpecificDate(out var date)) return local >= date && local - date <= TimeSpan.FromDays(1);
        return Value switch
        {
            "今天" => local >= day,
            "本周" => (local.Date - day).Days >= -(((int)day.DayOfWeek + 6) % 7),
            "本月" => local.Year > day.Year || local.Year == day.Year && local.Month >= day.Month,
            "今年" => local.Year >= day.Year,
            _ => false
        };
    }
}

// Keys are independent of display names and locale. These immutable objects
// can be used in a pending background query while a new rule is committed.
[DataContract]
internal sealed class ClipGroup
{
    [DataMember] public string Key { get; private set; }
    [DataMember] public string Name { get; private set; }
    [DataMember] public SmartRule[] Rules { get; private set; }
    [DataMember] public bool Any { get; private set; }
    [DataMember] public long[] Order { get; private set; }
    // Keep the reserved key for older databases and for pin commands in
    // other views. Only its navigation entry is absent until the next pin.
    [DataMember(EmitDefaultValue = false)] public bool Removed { get; private set; }
    // A user may deliberately switch a migrated list back to its earlier
    // condition. Only pre-0.84 library rows lack this distinction.
    [DataMember(EmitDefaultValue = false)] private bool keepClassicRule;
    public bool SystemGroup => Key is "All" or "Pinned";
    public bool Smart => Rules.Length > 0;
    internal bool Rolling => Rules.Any(rule => rule.Field == RuleField.PastDays);
    public bool Regular => !Smart && !SystemGroup;
    public bool CanAdd => Regular || Key == "Pinned";

    // Never translate arbitrary names. A renamed group retains its user's
    // title, even if it is identical to another built-in group's label.
    public string Label => Words.IsChinese ? Name : (Key, Name) switch
    {
        ("All", "全部") => "All", ("Pinned", "置顶") => "Pinned",
        ("Today", "今天") => "Today", ("Text", "文本") => "Text", ("Image", "图片") => "Images",
        ("Link", "链接") => "Links", ("Files", "文件") => "Files", ("Rich", "富文本") => "Rich text",
        ("Color", "颜色") => "Colors", (PasteNow.HoldingKey, "从 PasteNow 导入的条目") => "Imported from PasteNow",
        (MacArchive.HoldingKey, "从 Mac 导入的条目") => "Imported from Mac",
        _ => Name
    };

    // On Windows built-in smart groups can be renamed or repurposed. Only
    // untouched optional filters participate in the navigation preference.
    public bool ExtraFilter => Rules.Length == 1 && Rules[0].Field == RuleField.Kind && Rules[0].Value == Name &&
        (Key, Name) is ("Files", "文件") or ("Rich", "富文本") or ("Color", "颜色");

    public ClipGroup(string name, SmartRule[]? rules = null, bool any = false, string? key = null, long[]? order = null)
    {
        Key = key ?? Guid.NewGuid().ToString("N");
        Name = name.Trim();
        Rules = rules?.ToArray() ?? [];
        Any = any;
        Order = order?.ToArray() ?? [];
        keepClassicRule = ClassicTemplate;
    }

    private bool ClassicTemplate => !Any && Rules.Length == 1 && Rules[0].Value == Name &&
        (Key, Name, Rules[0].Field) is ("Today", "今天", RuleField.Date) or ("Text", "文本", RuleField.Kind)
            or ("Image", "图片", RuleField.Kind) or ("Link", "链接", RuleField.Kind);

    internal static void UpgradeBuiltIns(ClipGroup[] groups)
    {
        var current = Defaults();
        for (int i = 0; i < groups.Length; i++)
            if (!groups[i].keepClassicRule && groups[i].ClassicTemplate && groups[i].Order.Length == 0)
                groups[i] = current.Single(g => g.Key == groups[i].Key);
    }

    internal bool SameDefinition(ClipGroup other) => Name == other.Name && Any == other.Any &&
        Rules.Select(r => (r.Field, r.Value)).SequenceEqual(other.Rules.Select(r => (r.Field, r.Value)));

    public static ClipGroup[] Defaults() =>
    [
        new("全部", key: "All"), new("置顶", key: "Pinned"),
        new("今天", [new(RuleField.PortableDate, "今天")], key: "Today"),
        new("文本", [new(RuleField.UniformType, "public.text")], key: "Text"),
        new("图片", [new(RuleField.UniformType, "public.image")], key: "Image"),
        new("链接", [new(RuleField.UniformType, "public.url")], key: "Link"),
        new("文件", [new(RuleField.Kind, "文件")], key: "Files"),
        new("富文本", [new(RuleField.Kind, "富文本")], key: "Rich"),
        new("颜色", [new(RuleField.Kind, "颜色")], key: "Color")
    ];

    internal static ClipGroup MissingPins(string name) => new(name, key: "Pinned") { Removed = true };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Key) || string.IsNullOrWhiteSpace(Name) || Name.Length > 40 || Name.Any(char.IsControl))
            throw new InvalidDataException(Words.GroupNameLength);
        if (Rules == null || Order == null || SystemGroup && Smart || Rules.Length > 32 ||
            Removed && (Key != "Pinned" || Order.Length != 0))
            throw new InvalidDataException(Words.InvalidGroup);
        foreach (var rule in Rules) rule.Validate();
    }

    public bool Matches(Clip item, DateTime now)
    {
        if (Key == "All") return true;
        if (Key == "Pinned") return item.Pinned;
        if (Regular) return item.Groups.Contains(Key);
        return Any ? Rules.Any(rule => rule.Matches(item, now)) : Rules.All(rule => rule.Matches(item, now));
    }

    public IEnumerable<Clip> Arrange(IEnumerable<Clip> source)
    {
        if (!CanAdd || Order.Length == 0) return source;
        var ranks = new Dictionary<long, int>();
        foreach (var id in Order) ranks[id] = ranks.Count;
        return source.OrderBy(c => ranks.TryGetValue(c.Id, out var rank) ? rank : -1);
    }
}
