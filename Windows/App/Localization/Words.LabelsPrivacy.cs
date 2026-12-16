namespace OpenClipboard;

public static partial class Words
{
    public static string Add => IsChinese ? "添加" : "Add";
    public static string AddProcesses => IsChinese ? "添加进程名" : "Add process names";
    public static string AddRule => IsChinese ? "添加规则" : "New rule";
    public static string AddToExclusionsTip => IsChinese ? "添加到排除列表  Ctrl+Enter" : "Add to exclusions  Ctrl+Enter";
    public static string AnyCondition => IsChinese ? "匹配任一条件就跳过记录" : "Skip clips matching any condition";
    public static string AnyConditionHelp => IsChinese
        ? "从下次复制开始生效，已有历史会保留。每项单独保存，可在「设置 → 隐私」调整。"
        : "Applies from the next copy. Existing clips stay in history. Manage each rule in Settings → Privacy.";
    public static string BrowseApps => IsChinese ? "选择程序…" : "Browse…";
    public static string BrowseAppsHint => IsChinese
        ? "一次选择一个或多个 .exe 文件，只保留进程名"
        : "Select one or more .exe files. Only process names are stored.";
    public static string CaseSensitive => IsChinese ? "区分大小写" : "Match case";
    public static string CheckClipboard => IsChinese ? "检查当前内容" : "Check current content";
    public static string ConditionPrivacy => IsChinese
        ? "匹配条件在本机加密保存。建议使用简短的特征词，避免直接填入密码。"
        : "Conditions are encrypted locally. Use a short, distinctive term and keep passwords out of your rules.";
    public static string ContentRules => IsChinese ? "内容排除规则" : "Content rules";
    public static string EditRule => IsChinese ? "编辑规则" : "Edit rule";
    public static string EnableRule => IsChinese ? "启用这条规则" : "Enable this rule";
    public static string EnterProcesses => IsChinese ? "输入进程名" : "Enter process names";
    public static string ExcludedApps => IsChinese ? "不记录这些应用" : "Excluded apps";
    public static string ExclusionConditions => IsChinese ? "排除条件" : "Exclusion conditions";
    public static string FilterExcluded => IsChinese ? "筛选排除列表…" : "Filter excluded apps…";
    public static string FromHistory => IsChinese ? "从历史选择" : "From history";
    public static string LocalRule => IsChinese ? "本机规则" : "Windows";
    public static string MatchContent => IsChinese ? "匹配内容" : "Match text";
    public static string MatchMode => IsChinese ? "匹配模式" : "Match mode";
    public static string NoRules => IsChinese ? "还没有内容排除规则" : "No content rules yet";
    public static string NoRulesHelp => IsChinese
        ? "从验证码或文件名预设开始，\n也可以右键一条记录添加规则。"
        : "Try a code or filename preset,\nor right-click a clip to add a rule.";
    public static string OptionalRuleName => IsChinese ? "规则名称（可选）" : "Rule name (optional)";
    public static string PortableRule => IsChinese ? "兼容 PasteNow" : "PasteNow";
    public static string PortableRuleHelp => IsChinese
        ? "使用 PasteNow 的匹配方式，可随全库 JSON 选择导出"
        : "Use PasteNow matching to allow export with a full database JSON file";
    public static string PresetHelp => IsChinese
        ? "从本机或 PasteNow 预设开始，保存后生效"
        : "Start with a Windows or PasteNow preset. Save to activate it.";
    public static string Presets => IsChinese ? "预设" : "Presets";
    public static string ProcessHelp => IsChinese
        ? "每行一个，也可以用逗号或分号分隔。可带 .exe，不区分大小写。使用进程名，例如 notepad、msedge，不能使用程序路径。"
        : "Enter process names such as notepad or msedge, one per line or separated by commas or semicolons. Names ignore case. The .exe suffix is optional. Leave out paths.";
    public static string ProcessPlaceholder => IsChinese ? "输入要排除的进程名" : "Enter process names to exclude";
    public static string ReadOnlyTest => IsChinese
        ? "只读测试，不保存内容或增加命中次数。"
        : "Read-only. Content and match counts stay unchanged.";
    public static string Remove => IsChinese ? "移除" : "Remove";
    public static string RemoveAppsTip => IsChinese ? "移除所选的应用  Delete" : "Remove selected apps  Delete";
    public static string RuleActions => IsChinese ? "规则操作" : "Rule actions";
    public static string RuleName => IsChinese ? "规则名称" : "Rule name";
    public static string RuleOrder => IsChinese
        ? "命中首条启用规则时跳过新复制的内容，已有历史会保留。"
        : "The first enabled match skips a new clip. Your existing history stays intact.";
    public static string RulePresets => IsChinese ? "排除规则预设" : "Exclusion presets";
    public static string RulePrivacy => IsChinese
        ? "规则从下次复制起生效。匹配条件在本机加密保存，建议用简短的特征词，避免直接填入密码。"
        : "Applies from the next copy. Conditions are encrypted locally. Use a short, distinctive term and keep passwords out of your rules.";
    public static string SaveChord => IsChinese ? "Ctrl + Enter 保存" : "Ctrl + Enter to save";
    public static string SaveConditionsTip => IsChinese
        ? "保存所选条件  Ctrl + Enter"
        : "Save selected conditions  Ctrl + Enter";
    public static string SaveRule => IsChinese ? "保存规则" : "Save rule";
    public static string SearchExcluded => IsChinese ? "搜索排除的应用" : "Search excluded apps";
    public static string TestClipboard => IsChinese ? "测试剪贴板" : "Test clipboard";
    public static string ToggleRuleTip => IsChinese ? "启用或停用这条规则" : "Enable or disable this rule";
    public static string TransferExclusions => IsChinese ? "导入或导出内容排除规则" : "Import or export content rules";
    public static string UndoAppsTip => IsChinese ? "撤销最近一次增删  Ctrl+Z" : "Undo last change  Ctrl+Z";
}
