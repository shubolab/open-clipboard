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
    public static string HistoryRecovery => IsChinese ? "历史库恢复" : "History recovery";
    public static string HistoryUnavailable => IsChinese ? "无法打开历史库" : "Unable to open history";
    public static string RecoveryKeep => IsChinese
        ? "可以退出并检查文件，也可以另建一份空白历史。原数据库和日志会保留在原位置。"
        : "Quit to inspect the files or create a separate, empty history. The old database and logs will stay where they are.";
    public static string RecoveryPause => IsChinese
        ? "新库将暂停记录"
        : "Recording will start paused";
    public static string RecoveryPrivacy => IsChinese
        ? "旧设置和排除规则不会迁移。可以导入本机归档，再到「隐私」检查排除规则并手动恢复记录。"
        : "Settings and exclusions won’t carry over. You can import a local backup, review exclusions in Privacy, then resume recording manually.";
    public static string CreateHistory => IsChinese ? "另建空白历史" : "Create empty history";
    public static string FreshHistory => IsChinese ? "正在使用新历史库" : "Using a separate history";
    public static string FreshHelp => IsChinese
        ? "原数据库和日志仍在原处。下方的重置操作只影响当前库。"
        : "The original database and its logs stay in place. Reset applies only to the current database.";
    public static string ReviewExclusions => IsChinese ? "检查排除规则" : "Review exclusions";
    public static string FreshPaused => IsChinese
        ? "记录已暂停。旧设置和排除规则未迁移，请检查后再继续记录。"
        : "Recording is paused. Previous settings and exclusions did not carry over. Review them before resuming.";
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
