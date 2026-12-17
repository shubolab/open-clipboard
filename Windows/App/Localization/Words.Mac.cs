namespace OpenClipboard;

public static partial class Words
{
    public static string MacExtension => IsChinese ? "请使用 .ocarchive 文件扩展名。" : "Use the .ocarchive extension.";
    public static string ImportMac => IsChinese ? "从 Mac 导入" : "Import from Mac";
    public static string ImportMacMenu => ImportMac + "…";
    public static string MacArchiveFilter => IsChinese
        ? "Open Clipboard 的 Mac 归档 (*.ocarchive)|*.ocarchive"
        : "Open Clipboard Mac archive (*.ocarchive)|*.ocarchive";
    public static string MacGroup => IsChinese ? "从 Mac 导入的条目" : "Imported from Mac";
    public static string MacHelp => IsChinese
        ? "直接读取 Mac 版导出的 .ocarchive。导入前可核对记录和分组数量。"
        : "Open a .ocarchive exported on Mac. Review clip and group counts before importing.";
    public static string MacStatus => IsChinese
        ? "置顶 {0:N0} 条，已在历史中隐藏 {1:N0} 条。"
        : "Pinned {0:N0} · Hidden from history {1:N0}";
    public static string MacImportHint => IsChinese
        ? "在「{0}」中查看。保留原日期和本地标题，合并分组与置顶。Mac 文件只保留文字引用。请仅导入可信归档。"
        : "Find clips in “{0}”. Keep original dates and local titles, merge pins and groups. Mac files become text references. Only open trusted archives.";
    public static string BadMacArchive => IsChinese
        ? "无法读取 Mac 归档。请选择由 Open Clipboard 导出的完整 .ocarchive 文件。"
        : "Couldn’t read the Mac archive. Choose a complete .ocarchive exported by Open Clipboard.";
    public static string MacArchiveLimit => IsChinese
        ? "请选择本地磁盘上不超过 512 MB 的 Mac 归档。请勿直接打开正在使用的数据库。"
        : "Choose a local Mac archive up to 512 MB. Don’t open a live database.";
    public static string MacImportLimit => IsChinese
        ? "一次最多导入 10,000 条记录、512 个分组和 100,000 个分组成员。"
        : "Import up to 10,000 clips, 512 groups and 100,000 memberships at a time.";
}
