namespace OpenClipboard;

public static partial class Words
{
    public static string MacExtension => IsChinese ? "请使用 .ocarchive 文件扩展名。" : "Use the .ocarchive extension.";
    public static string MacInUse => IsChinese
        ? "目标归档旁存在数据库日志，请使用新的文件名。"
        : "A database journal exists next to this archive. Choose a new file name.";
    public static string ExportMac => IsChinese ? "导出给 Mac" : "Export for Mac";
    public static string ExportMacMenu => ExportMac + "…";
    public static string ExportMacHistory => IsChinese ? "导出全部给 Mac…" : "Export all for Mac…";
    public static string ExportMacGroup => IsChinese ? "导出此分组给 Mac" : "Export group for Mac";
    public static string ExportMacGroupMenu => ExportMacGroup + "…";
    public static string ExportMacNamed => IsChinese ? "导出「{0}」给 Mac…" : "Export “{0}” for Mac…";
    public static string ExportMacPlain => IsChinese ? "导出明文归档" : "Export unencrypted";
    public static string MacLocalViews => IsChinese
        ? "{0:N0} 个未改动的默认分组留在原设备，沿用目标设备的分组设置。"
        : "Keep the destination’s own views. Unchanged defaults left on the source device · {0:N0}";
    public static string MacFileCount => IsChinese
        ? "文件记录 {0:N0} 条，仅导出路径文字。不会附带文件或图片快照。"
        : "File clips ({0:N0}) include paths as text. Files and image snapshots are excluded.";
    public static string MacImageSets => IsChinese
        ? "{0:N0} 组图片将按原顺序整组保留。"
        : "Image sets kept together in order · {0:N0}";
    public static string MacPlainWarning => IsChinese
        ? "归档未加密，拿到文件的人可读取内容、路径和来源。请妥善保管。设置、排除规则和统计不会导出。"
        : "Anyone with the unencrypted archive can read its contents, paths and sources. Keep it private. Settings, exclusions and usage counts stay local.";
    public static string ImportMac => IsChinese ? "从 Mac 导入" : "Import from Mac";
    public static string ImportMacMenu => ImportMac + "…";
    public static string MacArchiveFilter => IsChinese
        ? "Open Clipboard 的 Mac 归档 (*.ocarchive)|*.ocarchive"
        : "Open Clipboard Mac archive (*.ocarchive)|*.ocarchive";
    public static string MacGroup => IsChinese ? "从 Mac 导入的条目" : "Imported from Mac";
    public static string MacHelp => IsChinese
        ? "用 .ocarchive 与 Mac 版互相迁移记录和分组，保留图片组。归档未加密，可在数据库中只导出一个分组。"
        : "Transfer clips, groups and image sets using an unencrypted .ocarchive. Export individual groups in the database.";
    public static string MacStatus => IsChinese
        ? "归档中置顶 {0:N0} 条，已隐藏 {1:N0} 条。"
        : "In the archive · Pinned {0:N0} · Hidden {1:N0}";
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
