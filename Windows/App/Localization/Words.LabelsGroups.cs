namespace OpenClipboard;

public static partial class Words
{
    public static string AddCondition => IsChinese ? "添加条件" : "Add condition";
    public static string AutoFilter => IsChinese ? "自动筛选" : "Filter automatically";
    public static string AvailableGroups => IsChinese ? "可选分组" : "Available groups";
    public static string BrowseSources => IsChinese
        ? "可一次选择多个 .exe，只使用进程名，不会启动程序"
        : "Select multiple .exe files. Only process names are used. No apps will run.";
    public static string ChooseApps => IsChinese ? "选择应用…" : "Choose apps…";
    public static string ClearResults => IsChinese
        ? "只取消当前结果  ·  列表内 Ctrl+Shift+A"
        : "Deselect only the matches  ·  Ctrl+Shift+A in the list";
    public static string ConditionValue => IsChinese ? "条件内容" : "Value";
    public static string DeleteCondition => IsChinese ? "删除条件" : "Remove condition";
    public static string FindSources => IsChinese ? "查找来源应用" : "Find source apps";
    public static string GroupName => IsChinese ? "分组名称" : "Group name";
    public static string HistorySources => IsChinese ? "历史来源应用" : "Source apps in history";
    public static string ManualGroup => IsChinese ? "手动整理常用内容" : "Organize clips by hand";
    public static string ManualGroupHelp => IsChinese
        ? "将记录拖到分组标签，或按 Ctrl + M 添加。已加入的记录会在清理普通历史时保留。"
        : "Drag clips onto this group or press Ctrl + M to add them. Grouped clips are kept when you clear history.";
    public static string NoGroups => IsChinese ? "没有匹配的分组" : "No matching groups";
    public static string NoSources => IsChinese
        ? "未找到应用，可以返回直接输入进程名。"
        : "No apps found. Go back to enter process names manually.";
    public static string SaveGroup => IsChinese ? "保存分组" : "Save group";
    public static string SearchSources => IsChinese ? "搜索应用名称或进程名…" : "Search by app or process name…";
    public static string SearchSourcesTip => IsChinese
        ? "Ctrl+F 查找应用，↓ 进入列表，空格切换选择"
        : "Ctrl+F to search, ↓ to enter the list, Space to toggle selection";
    public static string SelectResults => IsChinese
        ? "只选中当前结果，保留其他选择  ·  列表内 Ctrl+A"
        : "Select all matches and keep other selections  ·  Ctrl+A in the list";
    public static string SelectSources => IsChinese ? "选择来源应用" : "Select source apps";
    public static string SmartGroupHelp => IsChinese
        ? "智能分组随历史自动更新。要长期保留记录，请置顶或加入普通分组。"
        : "Smart groups follow your history. Pin a clip or add it to a regular group to keep it.";
    public static string TypeGroupName => IsChinese ? "输入分组名称…" : "Enter a group name…";
}
