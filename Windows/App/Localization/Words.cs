using System.Globalization;
using OpenClipboard.Core;

namespace OpenClipboard;

// Select the presentation language once per process before WPF loads the
// first window. Do not change CurrentCulture, parse labels back into values,
// translate user text, or use localized strings as identifiers.
public static partial class Words
{
    internal static bool IsChinese { get; private set; } = IsChineseUI(CultureInfo.CurrentUICulture);

    internal static bool IsChineseUI(CultureInfo ui) => ui.TwoLetterISOLanguageName == "zh";

    internal static void Configure(UiLanguage preference) => IsChinese = preference switch
    {
        UiLanguage.Chinese => true,
        UiLanguage.English => false,
        _ => IsChineseUI(CultureInfo.CurrentUICulture)
    };

    public static string DisplayLanguage => IsChinese ? "界面语言" : "Language";
    public static string UseSystem => IsChinese ? "跟随系统" : "System";
    public static string RestartForLanguage => IsChinese ? "下次启动时生效" : "Applies on next launch";
    public static string DemoLanguage => IsChinese ? "示例空间不保存语言设置" : "Fixed for this sample session";
    public static string LanguageTip => IsChinese ? "选择界面语言，下次启动时生效" : "Select the language for the next launch";
    public static string FieldFormat => IsChinese ? "匹配字段 · {0}" : "Field · {0}";
    public static string OperationFormat => IsChinese ? "匹配方式 · {0}" : "Match · {0}";
    public static string PortableFormat => IsChinese ? "PasteNow 条件 · {0}" : "PasteNow condition · {0}";
    public static string RuleActionsFormat => IsChinese ? "规则操作 · {0}" : "Rule actions · {0}";
    public static string EditRuleFormat => IsChinese ? "编辑规则 · {0}" : "Edit rule · {0}";
    public static string Close => IsChinese ? "关闭" : "Close";
    public static string KeyConflictEnd => IsChinese ? "」。" : "”.";
    public static string EditSmart => IsChinese ? "编辑智能分组" : "Edit smart group";
    public static string RemovedNamed => IsChinese ? "{0} 条记录已移出「{1}」" : "Removed {0} from “{1}”";
    public static string ListSeparator => IsChinese ? "、" : ", ";
    public static string Comma => IsChinese ? "，" : ", ";
    public static string ExportExclusions => IsChinese ? "导出排除规则" : "Export exclusion rules";
    public static string PlainTextLabel => IsChinese ? "纯文本" : "Plain text";
    internal static string Quoted(string label) => IsChinese ? $"「{label}」" : $"“{label}”";
    internal static string CountClips(int n) => IsChinese ? $"{n:N0} 条" : n == 1 ? "1 clip" : $"{n:N0} clips";

    // Only predefined options from SmartRule.Dates / Kinds pass here.
    internal static string RuleValue(string token) => IsChinese ? token : token switch
    {
        "今天" => Today, "昨天" => Yesterday, "本周" => ThisWeek,
        "本月" => ThisMonth, "今年" => ThisYear, "文本" => Text,
        "富文本" => RichText, "图片" => Image, "链接" => Link,
        "文件" => File, "颜色" => Color, _ => token
    };
}
