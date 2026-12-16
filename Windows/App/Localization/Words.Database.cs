namespace OpenClipboard;

public static partial class Words
{
    public static string AddKeys => IsChinese ? "Ctrl + Enter 添加" : "Ctrl + Enter to add";
    public static string AllImages => IsChinese ? "所有图片" : "All images";
    public static string AppleTypeHint => IsChinese ? "使用支持的 Apple 类型标识。" : "Use a supported Apple type ID.";
    public static string AppResultCount => IsChinese ? "找到 {0:N0} / {1:N0} 项" : "Found {0:N0} / {1:N0}";
    public static string AppsAdded => IsChinese ? "已添加 {0:N0} 个应用" : "Apps added · {0:N0}";
    public static string AppsRemoved => IsChinese ? "已移除 {0:N0} 个应用" : "Apps removed · {0:N0}";
    public static string ClipPrefix => IsChinese ? "记录 #" : "Clip #";
    public static string ContentSource => IsChinese ? "内容或来源" : "Content or app";
    public static string CopyClipLink => IsChinese ? "复制条目链接" : "Copy clip link";
    public static string CopyLiveImages => IsChinese ? "复制为图片内容（当前文件）" : "Copy image content from files";
    public static string CopySnapshotImages => IsChinese ? "复制为图片内容（已存快照）" : "Copy image content from snapshots";
    public static string DatabaseKeys => IsChinese
        ? "按 Ctrl 或 Shift 多选    ·    空格预览    ·    Ctrl + F 搜索"
        : "Ctrl or Shift to select    ·    Space to preview    ·    Ctrl + F to search";
    public static string DbCopied => IsChinese ? "已复制 {0:N0} 条记录" : "Clips copied · {0:N0}";
    public static string DbDeleted => IsChinese ? "已从数据库删除 {0:N0} 条记录" : "Clips deleted · {0:N0}";
    public static string DbMembership => IsChinese ? "已{0} {1:N0} 条" : "{0} · {1:N0}";
    public static string DbRemovedGroups => IsChinese ? "已清除 {0:N0} 条记录的分组和置顶" : "Pins and groups cleared · {0:N0}";
    public static string DbRestored => IsChinese ? "已恢复 {0:N0} 条记录" : "Clips restored · {0:N0}";
    public static string DbSelection => IsChinese ? "已选 {0:N0} 条    ·    {1}" : "{0:N0} selected    ·    {1}";
    public static string DbShown => IsChinese ? "已在首页显示 {0:N0} 条" : "Restored to All · {0:N0}";
    public static string DbStats => IsChinese
        ? "匹配 {0:N0} 条   /   全库 {1:N0} 条    ·    内容 {2}"
        : "Matches {0:N0}   /   Total {1:N0}    ·    Data {2}";
    public static string DeleteDbMenu => IsChinese ? "从数据库删除 {0:N0} 条…" : "Delete from database ({0:N0})…";
    public static string DeleteFromDb => IsChinese
        ? "从数据库和所有分组中删除 {0:N0} 条记录？"
        : "Delete selected clips ({0:N0}) from the database and every group?";
    public static string DeleteLimit => IsChinese ? "一次最多删除 10,000 条。" : "Delete up to 10,000 clips at once.";
    public static string DemoDatabase => IsChinese ? "剪贴板数据库 · 示例空间" : "Clipboard database · Sample workspace";
    public static string DuplicateApps => IsChinese ? "列表中已有这些应用" : "These apps are already listed";
    public static string DuplicateRule => IsChinese ? "已有相同条件的规则。" : "A rule with the same condition already exists.";
    public static string EmptyDb => IsChinese ? "还没有剪贴记录" : "No clips yet";
    public static string EmptyExclusionHelp => IsChinese
        ? "排除列表为空。来源不明的内容也可能被记录。"
        : "No exclusions. Clips with unknown sources may also be recorded.";
    public static string ExcludedTotal => IsChinese ? "已排除 {0:N0} 个应用" : "Excluded apps · {0:N0}";
    public static string ExistingApps => IsChinese ? "这些应用已在列表中" : "All selected apps are already listed";
    public static string ExportBackupMenu => IsChinese ? "导出本机加密归档…" : "Export encrypted backup…";
    public static string ExportGroupMenu => IsChinese ? "仅导出「{0}」…" : "Export only “{0}”…";
    public static string ExportHistoryMenu => IsChinese ? "导出全部为 PasteNow 格式…" : "Export all to PasteNow…";
    public static string FileNameHint => IsChinese ? "文件名包含扩展名。" : "File names include the extension.";
    public static string FileOrExtension => IsChinese ? "文件名或扩展名" : "File name or extension";
    public static string FindPhrase => IsChinese ? "查找一段连续的正文" : "Find an exact phrase";
    public static string FolderChildren => IsChinese ? "文件夹及子目录" : "Folder and subfolders";
    public static string FolderHint => IsChinese
        ? "按目录边界匹配，包括纯文本中的绝对路径。~ 表示当前用户目录。"
        : "Matches folder boundaries, including absolute paths in plain text. ~ means your home folder.";
    public static string FormatHint => IsChinese
        ? "如 HTML Format、PNG 或 CF_HDROP。"
        : "For example HTML Format, PNG or CF_HDROP.";
    public static string GroupAdd => IsChinese ? "加入分组" : "Add to group";
    public static string GroupRemove => IsChinese ? "移出分组" : "Remove from group";
    public static string HtmlType => IsChinese ? "网页格式" : "HTML";
    public static string ImportBackupMenu => IsChinese ? "导入本机归档…" : "Import local backup…";
    public static string LinksAndFiles => IsChinese ? "链接和文件" : "Links and files";
    public static string MacPathHint => IsChinese
        ? "这是 Mac 目录。要排除 Windows 中的文件，请点「选择文件夹」改为本机目录。"
        : "Mac folder. To exclude Windows files, select a local folder using Choose folder.";
    public static string MaxProcessLength => IsChinese ? "最多输入 16,384 个字符。" : "Enter up to 16,384 characters.";
    public static string NoExcludedApps => IsChinese ? "还没有排除任何应用" : "No excluded apps yet";
    public static string NoMatchingApps => IsChinese ? "没有匹配的应用" : "No matching apps";
    public static string OriginalTextHint => IsChinese
        ? "匹配复制的原文，保留空格和换行。"
        : "Matches copied text including spaces and line breaks.";
    public static string PasteboardType => IsChinese ? "剪贴板类型" : "Clipboard type";
    public static string PathExample => IsChinese ? "完整路径或目录，如 D:\\财务\\。" : "Full path or folder, e.g. D:\\Finance\\";
    public static string PathHint => IsChinese
        ? "同时检查纯文本中的绝对路径。比较时统一路径分隔符。"
        : "Also checks absolute paths in plain text. Path separators are normalized for comparison.";
    public static string PatternBytes => IsChinese ? "{0:N0} / 1,024 字节" : "{0:N0} / 1,024 bytes";
    public static string PendingApps => IsChinese ? "将添加 {0:N0} 个应用" : "Apps to add · {0:N0}";
    public static string PlainSuffix => IsChinese ? "  ·  纯文本" : "  ·  Plain text";
    public static string PreviewClip => IsChinese ? "预览记录" : "Preview clip";
    public static string ProcessHint => IsChinese ? "填进程名，如 notepad.exe。" : "Enter a process name such as notepad.exe.";
    public static string QueryAll => IsChinese ? "搜索标题、内容、文件名或来源应用" : "Search titles, content, files or source apps";
    public static string QueryId => IsChinese ? "输入编号、#12、id:12 或粘贴条目链接" : "Enter 12, #12, id:12 or paste a clip link";
    public static string Querying => IsChinese ? "正在检索…" : "Searching…";
    public static string RegexHint => IsChinese
        ? "使用 .NET 正则表达式，匹配超时会跳过记录。"
        : "Uses .NET regular expressions. A timeout skips the clip.";
    public static string RemoveApps => IsChinese ? "移除 {0:N0} 项" : "Remove ({0:N0})";
    public static string RemoveExclusions => IsChinese
        ? "移除所有应用排除项？来源不明的复制内容也可能被记录。"
        : "Remove all app exclusions? Clips with unknown sources may also be recorded.";
    public static string RetryAction => IsChinese ? "操作未完成，请稍后重试。" : "Action incomplete. Try again shortly.";
    public static string SameTypeHint => IsChinese
        ? "仅匹配同名的自定义剪贴板格式。请用「测试剪贴板」确认来源应用提供此标识。"
        : "Only matches an exact custom clipboard format name. Use Test clipboard to verify that the source app offers it.";
    public static string Saving => IsChinese ? "正在保存…" : "Saving…";
    public static string SearchDbHint => IsChinese ? "试试其他关键词或切换分组" : "Try another term or group";
    public static string SelectFolderMenu => IsChinese ? "选择文件夹…" : "Choose folder…";
    public static string SelectType => IsChinese ? "选择格式" : "Choose format";
    public static string SkipAppHelp => IsChinese
        ? "按进程名跳过这些应用和来源不明的内容。修改立即生效，保留已有历史。"
        : "Skip matching processes and unknown sources. Changes apply immediately. Existing history is kept.";
    public static string StartDb => IsChinese ? "复制一些内容，或从右上角导入" : "Copy something or use Import above";
    public static string SuffixHint => IsChinese
        ? "仅带点的后缀也可匹配，如 .key。也检查纯文本中的绝对路径。"
        : "A suffix beginning with a dot such as .key is valid. Also checks absolute paths in plain text.";
    public static string TextBudgetHint => IsChinese
        ? "只检查纯文本开头的 64 KiB（按 UTF-8 计算），不额外匹配书签标题和说明。"
        : "Checks the first 64 KiB of UTF-8 plain text only. Bookmark titles and descriptions are excluded.";
    public static string TextPattern => IsChinese ? "文本正则表达式" : "Text regex";
    public static string TextPrefix => IsChinese ? "文本开头" : "Text starts with";
    public static string TypeHint => IsChinese
        ? "填写类型标识，如 public.image、public.html、public.file-url 或 com.adobe.pdf。"
        : "Enter a type ID such as public.image, public.html, public.file-url or com.adobe.pdf.";
    public static string UndidLast => IsChinese ? "已撤销上一次修改" : "Last change undone";
    public static string WildcardHint => IsChinese
        ? "* 匹配任意字符，? 匹配单个字符。"
        : "* matches any sequence and ? matches one character.";
}
