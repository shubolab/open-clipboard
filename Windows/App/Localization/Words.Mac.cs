namespace OpenClipboard;

public static partial class Words
{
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
