namespace OpenClipboard;

public static partial class Words
{
    public static string WarnMemory => IsChinese ? "系统内存不足时提醒我" : "Warn when system memory is low";
    public static string MemoryHelp => IsChinese
        ? "内存不足时自动释放闲置的预览和数据库缓存。此开关只控制提醒。"
        : "Unused preview and database caches are released automatically. This switch controls reminders only.";
    public static string MemoryUnavailable => IsChinese ? "系统内存通知暂不可用，下次启动时会重试。"
        : "Memory notifications are unavailable. The app will try again at the next launch.";
    public static string MemoryLimited => IsChinese
        ? "系统内存不足，已减少预览缓存。内存充足后自动恢复。"
        : "Windows reported low memory. Preview caching will resume when more memory is available.";
    public static string MemoryNotice => IsChinese ? "系统内存不足，已减少预览缓存" : "Low system memory. Preview caching reduced.";
    public static string MemoryStatus => IsChinese ? "系统内存" : "System memory";
    public static string MemoryNormal => IsChinese ? "正常" : "Normal";
    public static string MemoryReduced => IsChinese ? "正在节省内存" : "Conserving memory";
    public static string MemoryUnknown => IsChinese ? "通知不可用" : "Notifications unavailable";
}
