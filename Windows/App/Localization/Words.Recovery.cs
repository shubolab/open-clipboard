namespace OpenClipboard;

public static partial class Words
{
    public static string HistoryDamaged => IsChinese
        ? "当前历史数据库已损坏或文件格式无效。"
        : "The current history database is damaged or has an invalid file format.";
    public static string HistoryPointerInvalid => IsChinese
        ? "无法确认当前历史库的位置或设置。请检查数据文件夹及 active-history-name 文件。"
        : "Cannot verify the active database or its settings. Check the history folder and active-history-name.";
    public static string HistoryChanged => IsChinese
        ? "历史数据库或日志已改变。请重新打开 Open Clipboard。"
        : "The history database or its logs changed. Reopen Open Clipboard.";
    public static string UnavailableClips => IsChinese
        ? "已隔离 {0:N0} 条记录"
        : "Clips set aside ({0:N0})";
    public static string RecoveryInfo => IsChinese
        ? "部分记录无法读取或与已有内容重复，原始数据仍在本机。程序会在下次启动时重试。"
        : "Some clips are unreadable or duplicates. Their original data stays on this PC. Open Clipboard will retry at the next launch.";
    public static string RecoveryAdvice => IsChinese
        ? "导出和日常清理会跳过这些记录。重置数据库会永久删除它们。"
        : "Exports and routine cleanup skip these clips. Resetting the database deletes them permanently.";
    public static string ExcludedFromExport => IsChinese
        ? "已隔离的 {0:N0} 条记录不会导出。"
        : "This export excludes the clips set aside ({0:N0}).";
    public static string ReadableHistory => IsChinese
        ? "包含所有可用记录，忽略搜索词和选区。"
        : "Includes all available clips, regardless of search or selection.";
    public static string ResetUnavailable => IsChinese
        ? "其中 {0:N0} 条已隔离，导出的归档不含这些记录。"
        : "This includes clips set aside ({0:N0}). Exported backups do not contain them.";
}
