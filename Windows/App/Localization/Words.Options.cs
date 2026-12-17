namespace OpenClipboard;

public static partial class Words
{
    public static string About => IsChinese ? "关于" : "About";
    public static string ActiveChoice => IsChinese ? "已选中" : "Selected";
    public static string ActiveKey => IsChinese ? " 当前使用 " : " Using ";
    public static string AdaptiveHelp => IsChinese
        ? "每 0.2 秒检查一次，空闲 5 秒后改为每 0.4 秒一次。"
        : " Checks every 0.2 seconds, then every 0.4 seconds after 5 idle seconds.";
    public static string AddApp => IsChinese ? "添加应用" : "Add app";
    public static string AddTest => IsChinese ? "添加与测试" : "Add & test";
    public static string AgeRange => IsChinese ? "请输入 0 到 36,500 之间的整数。" : "Enter a whole number from 0 to 36,500.";
    public static string BasicKeys => IsChinese
        ? "↑ ↓ 选择   ·   空格预览   ·   {0} + 数字快选\nCtrl + P 置顶   ·   Ctrl + E 编辑   ·   Del 删除"
        : "↑ ↓ Select   ·   Space Preview   ·   {0} + digit\nCtrl + P Pin   ·   Ctrl + E Edit   ·   Del Delete";
    public static string ByFormat => IsChinese ? "按格式限制" : "By format";
    public static string CapacityHelp => IsChinese
        ? "置顶和普通分组中的记录不会自动删除，仍占用容量。每种类型还有单独的上限。"
        : "Pinned and grouped clips stay protected and count toward storage. Each type also has its own limit.";
    public static string CapacityRange => IsChinese
        ? "0 到 {0}，填 0 时只按各类型的容量上限清理。"
        : "From 0 to {0}. Use 0 for individual type limits only.";
    public static string CapacityRangeError => IsChinese ? "请输入 0 到 {0} 之间的整数。" : "Enter a whole number from 0 to {0}.";
    public static string Center => IsChinese ? "屏幕中央" : "Center";
    public static string CenterPosition => IsChinese
        ? "快捷键在当前应用所在屏幕的工作区居中打开。"
        : "Centers the panel on the active app's screen.";
    public static string ChooseAppHelp => IsChinese
        ? "选择应用，或输入要排除的进程名。"
        : "Choose an app or enter a process name to exclude.";
    public static string ChooseHotkey => IsChinese ? "选择快捷键" : "Choose shortcut";
    public static string ClearKeyPrefix => IsChinese ? "清除「" : "Clear “";
    public static string ClipsUnit => IsChinese ? "条" : "clips";
    public static string ConflictingKeys => IsChinese
        ? "数字快选或格式切换优先，已暂停此键。"
        : "Number selection or formatting takes priority. This shortcut is paused.";
    public static string ControlHelp => IsChinese ? "Ctrl + C 仍按默认格式复制。" : " Ctrl + C still uses the default format.";
    public static string Custom => IsChinese ? "自定义…" : "Custom…";
    public static string CustomCount => IsChinese ? "自定义条数" : "Clip limit";
    public static string CustomStorage => IsChinese ? "自定义容量" : "Custom capacity";
    public static string Dark => IsChinese ? "深色" : "Dark";
    public static string Data => IsChinese ? "数据" : "Data";
    public static string DataManagement => IsChinese ? "数据管理" : "Data";
    public static string DefaultKeySuffix => IsChinese ? "」默认快捷键" : "” to default";
    public static string DemoOnly => IsChinese
        ? "当前为内存示例空间。退出后清空临时记录和设置。"
        : "Samples and settings are in memory and clear on exit.";
    public static string DemoRestart => IsChinese
        ? "示例空间不注册系统恢复，也不记录退出状态。"
        : "Samples skip restart registration and exit tracking.";
    public static string EnabledCount => IsChinese ? "已启用 {0} 条" : "Enabled · {0}";
    public static string EnterDays => IsChinese ? "自定义天数…" : "Custom days…";
    public static string ExcludedCount => IsChinese ? "已排除 {0:N0} 个" : "Excluded · {0:N0}";
    public static string ExclusionHelp => IsChinese
        ? "可批量增删排除项。无法确认来源时也会跳过。"
        : "Add or remove several apps at once. Unknown sources are skipped too.";
    public static string Expiration => IsChinese
        ? "到期后删除普通记录，已分组的只从首页隐藏。置顶不受影响。"
        : "Expired clips are deleted. Grouped clips are hidden from All. Pins stay visible.";
    public static string FallbackPolling => IsChinese ? "已自动改为每 0.5 秒检查一次。" : " Checking every 0.5 seconds instead.";
    public static string FloatHelp => IsChinese
        ? "在其他应用按历史快捷键会打开浮窗，方便直接粘贴。"
        : "Use the history shortcut in another app to open the floating panel and paste.";
    public static string FocusSample => IsChinese ? " 重点 " : " Key point ";
    public static string FormatHelp => IsChinese
        ? "按 {0} + Enter 或按住 {1} 双击，临时使用{2}。"
        : "Press {0} + Enter or hold {1} and double-click for {2}.";
    public static string Full => IsChinese ? "已满" : "Full";
    public static string General => IsChinese ? "通用" : "General";
    public static string HalfYear => IsChinese ? "半年" : "6 months";
    public static string HasHash => IsChinese ? "仅带 #" : "With #";
    public static string HexBroadHelp => IsChinese
        ? "六位数字也可能显示为色块。直接粘贴时保留原文。"
        : "Six-digit numbers can also appear as swatches. Paste keeps the original text.";
    public static string HexHelp => IsChinese
        ? "带 # 的 3、4、6、8 位色值显示为色块。透明度在末尾，粘贴时保留原文。"
        : "Show 3, 4, 6 or 8 HEX digits after # as swatches. Alpha comes last. Paste keeps the original text.";
    public static string HexOffHelp => IsChinese
        ? "颜色代码按文本显示。原文和格式都会保留。"
        : "Show color codes as text. Original text and formatting are preserved.";
    public static string HexOrBare => IsChinese ? "带 # 或六位色值" : "# or six digits";
    public static string HistoryRange => IsChinese ? "可设置 1 到 10,000 条普通记录。" : "Keep 1 to 10,000 ungrouped clips.";
    public static string HistoryRangeError => IsChinese
        ? "请输入 1 到 10,000 之间的整数。"
        : "Enter a whole number from 1 to 10,000.";
    public static string InstantCapture => IsChinese ? "收到系统通知后立即记录。" : "Capture on clipboard changes.";
    public static string InstantEnabled => IsChinese ? "保留即时通知。" : "Instant notifications stay active.";
    public static string InterruptedRestart => IsChinese
        ? "上次可能未正常退出。可开启系统提示，确认后在后台运行。"
        : "The app may have closed unexpectedly. Windows can offer to restart it in the background.";
    public static string IntervalHelp => IsChinese
        ? "每 {0} 检查一次，仅在内容变化时读取。"
        : " Checks every {0} and reads only new content.";
    public static string InUseGlobal => IsChinese
        ? "此键正在用于全局操作，请先修改对应的全局快捷键。"
        : "This key is assigned to a global action. Change its global shortcut first.";
    public static string KeepBySize => IsChinese
        ? "仅按条数和容量清理。置顶和普通分组中的内容会保留。"
        : "Limits apply by count and size. Pinned and grouped clips are protected.";
    public static string KeyInUse => IsChinese ? "该组合已被占用，稍后自动重试。" : "Shortcut in use. We'll retry automatically.";
    public static string KeySuffix => IsChinese ? "」快捷键" : "” shortcut";
    public static string LastPosition => IsChinese ? "上次位置" : "Last position";
    public static string LayoutAlt => IsChinese ? "布局改用 Alt + 1–3。" : "Layouts now use Alt + 1–3.";
    public static string Light => IsChinese ? "浅色" : "Light";
    public static string Memo => IsChinese ? " 备忘 " : " Note ";
    public static string ModifiedCopy => IsChinese ? "Ctrl + {0} + C 只复制{1}。" : " Ctrl + {0} + C copies {1}.";
    public static string MousePosition => IsChinese
        ? "快捷键在鼠标旁打开，靠近屏幕边缘时自动避让。"
        : "Opens near the pointer and stays within the screen.";
    public static string NearTaskbar => IsChinese ? "任务栏旁" : "Taskbar";
    public static string NeedsImages => IsChinese ? "请同时开启记录图片和记录文件路径" : "Enable both images and file paths";
    public static string NoShortcut => IsChinese
        ? "快捷键均不可用，请从托盘打开历史。"
        : "Shortcuts unavailable. Open history from the tray.";
    public static string NotificationsOff => IsChinese ? "系统通知不可用。" : "System notifications unavailable.";
    public static string NoTimeLimit => IsChinese ? "不按时间清理" : "No expiry";
    public static string NumericPad => IsChinese ? "支持数字小键盘。" : "Numpad supported.";
    public static string OffHelp => IsChinese
        ? "Shift + Enter 可粘贴纯文本。也可以从右键菜单选择格式。"
        : "Shift + Enter pastes plain text. You can also right-click to choose a format.";
    public static string OneDay => IsChinese ? "1 天" : "1 day";
    public static string OneMonth => IsChinese ? "1 个月" : "1 month";
    public static string OneWeek => IsChinese ? "1 周" : "1 week";
    public static string OneYear => IsChinese ? "1 年" : "1 year";
    public static string OpenFromTray => IsChinese ? " 可从托盘打开。" : " Open history from the tray.";
    public static string PanelTip => IsChinese
        ? "只在历史面板生效。点击键位后按新组合，或使用 F6 等功能键。"
        : "Active in history only. Click a shortcut, then enter a combination or a function key such as F6.";
    public static string AlternateKey => IsChinese ? "也可按 {0}" : "Also available with {0}";
    public static string PausedKey => IsChinese
        ? "数字快选、格式切换或布局优先，已暂停此键。"
        : "Number selection, formatting or layout takes priority. This shortcut is paused.";
    public static string PerType => IsChinese ? "按类型限制" : "By type";
    public static string Play => IsChinese ? "播放" : "Play";
    public static string PlayedTone => IsChinese
        ? "已试听「{0}」。一次复制多项只响一次。"
        : "Previewed “{0}”. Copying multiple items plays it once.";
    public static string Pointer => IsChinese ? "鼠标旁" : "Near pointer";
    public static string PollingHelp => IsChinese
        ? "如果偶尔漏记，可以开启定时检查。"
        : " Enable periodic checks if some clips are missed.";
    public static string PressKeys => IsChinese ? "请按组合键…" : "Press keys…";
    public static string PrivacyShort => IsChinese ? "隐私" : "Privacy";
    public static string ProtectedSpace => IsChinese ? "置顶和分组 {0}" : "Pinned & grouped {0}";
    public static string QuickCopy => IsChinese ? "已关闭自动粘贴，快贴键仅复制。" : "Auto-paste is off. This shortcut only copies.";
    public static string QuickCurrent => IsChinese
        ? "取当前视图的第一条。面板关闭时沿用呼出偏好，无匹配则保留剪贴板。"
        : "Uses the first match in the current view. When closed, follows the reopen setting. No match leaves the clipboard unchanged.";
    public static string QuickFormat => IsChinese ? "数字快选也会直接使用{0}。" : " Number keys also use {0}.";
    public static string QuickHint => IsChinese ? "在目标应用按快贴键，无需打开面板。" : "Use the shortcut directly in the target app.";
    public static string QuickRecent => IsChinese
        ? "始终取首页第一条，忽略当前搜索和分组。"
        : "Always uses the newest clip in All, regardless of group or search.";
    public static string RecentSpace => IsChinese ? "普通 {0}" : "Other {0}";
    public static string RecordGlobal => IsChinese
        ? "按下组合键即可保存。Esc 取消，退格键清除。"
        : "Press a combination to save. Esc cancels. Backspace clears.";
    public static string RecordKeyPrefix => IsChinese ? "录制「" : "Record “";
    public static string RecordPanel => IsChinese
        ? "按下组合键即可保存。Esc 取消，退格键重置此项。"
        : "Press a combination to save. Esc cancels. Backspace resets this shortcut.";
    public static string RegisteredReady => IsChinese
        ? "已向 Windows 注册。运行满 1 分钟后，系统可能提示重新打开。确认后在后台运行。"
        : "Registered. Windows can offer to reopen the app in the background after one minute of use.";
    public static string RegisteredThisRun => IsChinese
        ? "本次运行仍已注册。请重试关闭，或手动退出应用。"
        : "Still registered for this session. Retry turning it off, or quit manually.";
    public static string RegistrationFailed => IsChinese
        ? "未能注册到 Windows。可重试或关闭此项。"
        : "Registration failed. Retry or turn this off.";
    public static string RememberPosition => IsChinese
        ? "记住每个屏幕上手动拖动的位置。首次居中打开。"
        : "Remembers the last position on each screen. Starts in the center.";
    public static string ReservedGlobal => IsChinese
        ? "该组合受保护或不支持，请试用 Ctrl + Alt + 字母。"
        : "This combination is reserved or unsupported. Try Ctrl + Alt with a letter.";
    public static string ReservedPanel => IsChinese
        ? "此组合受保护或不支持，请尝试 Alt 加字母或 F6 等功能键。"
        : "This combination is reserved or unsupported. Try Alt with a letter or a key such as F6.";
    public static string ResetAlways => IsChinese ? "始终回到全部" : "Always All";
    public static string ResetIfNew => IsChinese ? "有新复制时重置" : "Reset on copy";
    public static string RestartDetails => IsChinese
        ? "开启后，Windows 可在应用崩溃或无响应时询问是否重新打开。无法恢复未保存的编辑。"
        : "Windows can offer to restart the app after a crash or hang. Unsaved edits cannot be restored.";
    public static string RestoreAlways => IsChinese ? "始终恢复上次位置" : "Last position";
    public static string RestoreKeyPrefix => IsChinese ? "恢复「" : "Reset “";
    public static string Selected => IsChinese ? "已选" : "Selected";
    public static string ShortcutInstructions => IsChinese
        ? "点按键位后录制。用 Ctrl、Alt、Shift 中至少两个键，再加字母、数字、空格或功能键。"
        : "Click a shortcut to record it. Combine two or more of Ctrl, Alt and Shift with a letter, digit, Space or function key.";
    public static string SnapshotLimitTip => IsChinese
        ? "快照总计最多 64 MiB，空间用完后只保留文件路径"
        : "Snapshots use up to 64 MiB. Once full, only paths are saved.";
    public static string SnapshotUsage => IsChinese
        ? "文件快照另计 {0} / 64 MiB"
        : "File snapshots {0} / 64 MiB separately";
    public static string StandaloneHelp => IsChinese
        ? "按 Ctrl + Shift + Space 切回浮窗粘贴。单击托盘图标可隐藏或还原独立窗口。"
        : "Press Ctrl + Shift + Space to return to the panel for pasting. Click the tray icon to hide or restore the main window.";
    public static string TaskbarPosition => IsChinese
        ? "快捷键在当前屏幕的任务栏角落打开。点击托盘图标时靠近图标。"
        : "Shortcuts open the panel by the taskbar corner. Clicking the tray icon opens it near the icon.";
    public static string ThirtyDays => IsChinese ? "30 天" : "30 days";
    public static string ThreeDays => IsChinese ? "3 天" : "3 days";
    public static string ToneBusy => IsChinese ? "正在播放另一声提示音，请稍后再试。" : "Another sound is playing. Try again shortly.";
    public static string ToneError => IsChinese ? "无法播放，请检查音频输出设备。" : "Can't play audio. Check the output device.";
    public static string TwoDays => IsChinese ? "2 天" : "2 days";
    public static string TwoMonths => IsChinese ? "2 个月" : "2 months";
    public static string TwoWeeks => IsChinese ? "2 周" : "2 weeks";
    public static string Unset => IsChinese ? "未设置" : "Not set";
    public static string UpdatingLogin => IsChinese ? "正在更改启动项…" : "Updating startup settings…";
    public static string TextUsage => IsChinese ? "文字与路径 {0} / 24 MiB" : "Text & paths {0} / 24 MiB";
    public static string MediaUsage => IsChinese ? "图片与 PDF {0} / 128 MiB" : "Images & PDF {0} / 128 MiB";
    public static string UsedCapacity => IsChinese ? "已用 {0} / {1}" : "Used {0} / {1}";
    public static string UsingFallback => IsChinese ? " 暂不可用，正使用备用组合。" : " is unavailable. Using a backup shortcut.";
    public static string WinPreview => IsChinese ? "Windows 探索版   " : "Windows Preview   ";
}
