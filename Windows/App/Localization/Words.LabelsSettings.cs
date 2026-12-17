namespace OpenClipboard;

public static partial class Words
{
    public static string AddedClips => IsChinese ? "新增条目" : "New clips";
    public static string AddSamples => IsChinese ? "添加示例" : "Add samples";
    public static string Appearance => IsChinese ? "外观" : "Theme";
    public static string AppearanceKeys => IsChinese ? "外观与快捷键" : "Appearance & shortcuts";
    public static string Apply => IsChinese ? "应用" : "Apply";
    public static string AutoPaste => IsChinese ? "自动粘贴" : "Auto-paste";
    public static string AutoPasteHelp => IsChinese
        ? "在目标应用按呼出快捷键。只想复制时按 Ctrl + C。"
        : "Open history from the target app. Press Ctrl + C to copy only.";
    public static string AutoPasteSelection => IsChinese ? "选取后自动粘贴" : "Paste automatically on selection";
    public static string BackupMigration => IsChinese ? "备份与迁移" : "Backup & migration";
    public static string Capacity => IsChinese ? "历史内容容量" : "Storage";
    public static string CaptureClipboard => IsChinese ? "记录剪贴板" : "Record clipboard";
    public static string CaptureFiles => IsChinese ? "记录文件路径与原生 PDF" : "Record file paths and PDFs";
    public static string CaptureFilesHelp => IsChinese
        ? "文件按路径记录。仅当来源直接提供 PDF 数据且没有文件路径和文本时，才保存原始 PDF，最多 12 MiB。"
        : "Files are stored as paths. Original PDF data is saved up to 12 MiB when the source supplies a PDF without a file path or text.";
    public static string CaptureHelp => IsChinese
        ? "可从托盘暂停或继续，也可为此操作设置快捷键。"
        : "Pause or resume from the system tray or assign a keyboard shortcut.";
    public static string CaptureImages => IsChinese ? "记录图片" : "Record images";
    public static string CapturePaused => IsChinese
        ? "已暂停记录。恢复后只收录新复制的内容。"
        : "Recording paused. Only new copies will be recorded after you resume.";
    public static string CaptureSound => IsChinese ? "收录成功后播放提示音" : "Play a sound when a clip is saved";
    public static string ClearChanges => IsChinese ? "清除变化" : "Clear log";
    public static string ClearChangesTip => IsChinese ? "仅清除本次报告中的状态变化" : "Clear status changes for this session only";
    public static string ClearHistory => IsChinese ? "清空历史" : "Clear history";
    public static string ClearMore => IsChinese ? "清空…" : "Clear…";
    public static string ClipboardTools => IsChinese ? "剪贴板工具" : "Clipboard tools";
    public static string CommonKeys => IsChinese ? "常用呼出键" : "Common shortcuts";
    public static string CompactExcel => IsChinese ? "精简 Excel 大表格" : "Simplify large Excel tables";
    public static string CompactExcelHelp => IsChinese
        ? "Excel 的 HTML 超过 100,000 字节时只保存纯文本。"
        : "Keep plain text only if the Excel HTML exceeds 100,000 bytes.";
    public static string ContentHandling => IsChinese ? "内容处理" : "Content handling";
    public static string CopyOriginalColors => IsChinese ? "复制时保留原色" : "Copy with original colors";
    public static string CopyPaste => IsChinese ? "复制与粘贴" : "Copy & paste";
    public static string CountsHelp => IsChinese
        ? "本机累计次数。自动粘贴按已发送的按键计数，无法确认目标应用是否接受。"
        : "Totals for this PC. Auto-paste counts keystrokes sent. The target app may decline them.";
    public static string CrossPlatform => IsChinese ? "跨平台迁移" : "Transfer between platforms";
    public static string CurrentClipboard => IsChinese ? "当前剪贴板" : "Clipboard";
    public static string CurrentView => IsChinese ? "当前分组或搜索" : "Group or search";
    public static string CustomDays => IsChinese ? "自定义保留天数" : "Custom number of days";
    public static string DataBaseLabel => IsChinese ? "数据库" : "Database";
    public static string Days => IsChinese ? "天" : "days";
    public static string Diagnostics => IsChinese ? "本机诊断报告" : "Local diagnostics";
    public static string Done => IsChinese ? "完成" : "Done";
    public static string EncryptedStorage => IsChinese
        ? "历史内容使用当前 Windows 账户加密，仅保存在本机。"
        : "History is stored locally and encrypted for your Windows account.";
    public static string ExcludeApps => IsChinese ? "排除应用" : "Exclude apps";
    public static string ExportArchive => IsChinese ? "导出归档…" : "Export backup…";
    public static string ExportJson => IsChinese ? "导出 JSON…" : "Export JSON…";
    public static string ExportReport => IsChinese ? "导出报告…" : "Export report…";
    public static string ExportReportTip => IsChinese ? "导出屏幕中的报告  Ctrl+S" : "Export the report shown here  Ctrl+S";
    public static string ExtraGroupsHelp => IsChinese
        ? "仅影响默认分组的显示。改过名称或规则的分组会保留。"
        : "Only affects default groups. Renamed or edited groups stay visible.";
    public static string FetchLinkHelp => IsChinese
        ? "仅对新复制且缺少标题的单个 HTTPS 网址发送请求。网站会收到路径。跳过查询参数、片段和内网地址。"
        : "Contacts the site and sends the path only for newly copied single HTTPS links without a title. Skips queries, fragments and local addresses.";
    public static string FetchLinkTitles => IsChinese ? "在线补全链接标题" : "Fetch missing titles online";
    public static string FileSnapshots => IsChinese ? "为本机图片保留快照" : "Keep local image snapshots";
    public static string FileSnapshotsHelp => IsChinese
        ? "从资源管理器复制时加密存图。每次共 8 MiB，位图和 ICO 各限 4 MiB，SVG 限 512 KiB。"
        : "Copies from File Explorer are encrypted. Limit per copy is 8 MiB. Each bitmap or ICO can be up to 4 MiB, each SVG up to 512 KiB.";
    public static string FloatInTaskbar => IsChinese ? "在任务栏显示浮窗" : "Show the panel in the taskbar";
    public static string FloatPosition => IsChinese ? "浮窗打开位置" : "Panel position";
    public static string FormatModifier => IsChinese ? "格式切换键" : "Format key";
    public static string GlobalQuick => IsChinese ? "全局与快贴" : "Global & quick paste";
    public static string GlobalShortcut => IsChinese ? "全局快捷键" : "Global shortcut";
    public static string GroupNavigation => IsChinese ? "分组与导航" : "Groups & navigation";
    public static string HelpUpdates => IsChinese ? "帮助与更新" : "Help & updates";
    public static string HexMode => IsChinese ? "HEX 颜色识别" : "HEX colors";
    public static string HistoryLimit => IsChinese ? "普通历史上限" : "Recent clips";
    public static string HistoryPanel => IsChinese ? "候选面板" : "History panel";
    public static string ImportArchive => IsChinese ? "导入归档…" : "Import backup…";
    public static string ImportJson => IsChinese ? "导入 JSON…" : "Import JSON…";
    public static string ItemSize => IsChinese ? "单条大小上限" : "Limit per clip";
    public static string ItemSizeHelp => IsChinese
        ? "超出上限会跳过记录。图片最多 12 MiB，逐行导入按整个文件计算，最多 16 MiB。"
        : "Larger clips are skipped. Images allow up to 12 MiB. Line imports check the entire file, up to 16 MiB.";
    public static string LatestClip => IsChinese ? "历史最新一条" : "Latest clip";
    public static string LaunchAtLogin => IsChinese ? "登录 Windows 时启动" : "Start when I sign in";
    public static string LinksNetwork => IsChinese ? "链接与网络" : "Links & network";
    public static string Listen => IsChinese ? "试听" : "Play";
    public static string LoadHttps => IsChinese ? "预览时自动加载 HTTPS 网页" : "Auto-load HTTPS previews";
    public static string LoadHttpsHelp => IsChinese
        ? "开启后，预览单个网址会访问对应网站。关闭时按 F4 手动加载。链接组、IP 地址和自定义端口不会自动加载。"
        : "Previewing a single address will contact the site. When off, press F4 to load it. Groups, IP addresses and custom ports always need a manual request.";
    public static string LocalArchive => IsChinese ? "本机加密归档" : "Encrypted backup";
    public static string LocalArchiveHelp => IsChinese
        ? "备份全部记录和分组，仅用于本机当前 Windows 账户。导入会与现有内容合并。"
        : "Back up all clips and groups for this Windows account on this PC. Imports merge with existing content.";
    public static string ManageExcluded => IsChinese ? "管理不记录的应用" : "Manage excluded apps";
    public static string MigrationHelp => IsChinese
        ? "用 PasteNow JSON 与 Mac 版交换历史。可选带上兼容的排除规则。文件未加密，单个分组可在数据库中导出。"
        : "Exchange history with Mac using PasteNow JSON. You can include compatible exclusion rules or export a single group in the database. JSON files are unencrypted.";
    public static string MonitorFeedback => IsChinese ? "监视与反馈" : "Monitoring & feedback";
    public static string NumberSelection => IsChinese ? "数字快选" : "Number keys";
    public static string Off => IsChinese ? "关闭" : "Off";
    public static string OfferRestart => IsChinese ? "意外退出后提示重新打开" : "Offer to restart after a crash";
    public static string OnReopen => IsChinese ? "再次呼出时" : "On reopen";
    public static string PlainByDefault => IsChinese ? "默认使用纯文本" : "Paste as plain text by default";
    public static string PlayOnce => IsChinese ? "试听一次，不改变开关" : "Play once without changing the setting";
    public static string PreferStandalone => IsChinese ? "快捷键优先唤回独立窗口" : "Prefer the main window for shortcuts";
    public static string PreviewSound => IsChinese ? "试听提示音" : "Preview sound";
    public static string Privacy => IsChinese ? "记录与隐私" : "Privacy";
    public static string PromoteHelp => IsChinese
        ? "复制或粘贴历史记录时更新时间。分组的手动顺序保持不变。"
        : "Update the timestamp when you copy or paste a clip. Manual group order is preserved.";
    public static string PromoteReused => IsChinese ? "再次取用时移到历史顶部" : "Move reused clips to the top";
    public static string QuickPasteSource => IsChinese ? "快速粘贴来源" : "Quick paste source";
    public static string Quit => IsChinese ? "退出 Open Clipboard" : "Quit Open Clipboard";
    public static string QuitApp => IsChinese ? "退出应用" : "Quit app";
    public static string ReadDbSize => IsChinese ? "正在读取数据库大小…" : "Checking database size…";
    public static string RecentChanges => IsChinese ? "最近状态变化" : "Recent status changes";
    public static string Refresh => IsChinese ? "刷新" : "Refresh";
    public static string RefreshReportTip => IsChinese ? "刷新报告  F5" : "Refresh report  F5";
    public static string RemoveSamples => IsChinese ? "移除未使用的示例" : "Remove unused samples";
    public static string ReportHelp => IsChinese
        ? "仅保留本次运行的最近 100 次变化。收录检查完成时，部分内容仍可能被排除。已发送按键不代表目标应用已接收。"
        : "Shows the last 100 changes in this session. Some clips may still be filtered out after a check. A sent keystroke does not confirm a successful paste.";
    public static string ReportPrivacy => IsChinese
        ? "只在本机生成。导出仅包含下方字段和状态变化，不含剪贴内容、文件路径、应用列表或按键组合。"
        : "Generated locally. Exports include only the fields and status changes below. Clip contents, file paths, app lists and key combinations stay private.";
    public static string ReservedKeys => IsChinese
        ? "常用编辑键和系统组合键会保留给原应用。"
        : "Common editing and system shortcuts stay with the current app.";
    public static string ResetDatabase => IsChinese ? "重置数据库…" : "Reset database…";
    public static string ResetLabel => IsChinese ? "重置" : "Reset";
    public static string ResetPanelHelp => IsChinese ? "恢复面板默认快捷键，清除快速选择分组键" : "Reset panel shortcuts and clear the Find group key";
    public static string ResetRestartHint => IsChinese ? "恢复异常退出建议" : "Show restart suggestion again";
    public static string ResetWarning => IsChinese ? "删除所有记录、分组及使用统计" : "Delete all clips, groups and usage counts";
    public static string RestoreDefaults => IsChinese ? "恢复默认" : "Reset";
    public static string RetainGrouped => IsChinese
        ? "保留置顶和普通分组中的记录"
        : "Pinned clips and clips in regular groups will be kept";
    public static string Retention => IsChinese ? "历史保留" : "History limits";
    public static string RetentionTime => IsChinese ? "历史保留时长" : "Keep for";
    public static string Retry => IsChinese ? "重试" : "Retry";
    public static string RichDark => IsChinese ? "深色模式下调整富文本配色" : "Adjust rich text in dark mode";
    public static string RichDarkHelp => IsChinese
        ? "改善预览和编辑时的对比度，保留原始配色。"
        : "Improve contrast in previews and editors while keeping original colors.";
    public static string RichExample => IsChinese ? "富文本配色示例" : "Rich text example";
    public static string SampleContent => IsChinese ? "示例内容" : "Samples";
    public static string SaveHistory => IsChinese ? "保存到历史" : "Save to history";
    public static string SearchOrganize => IsChinese ? "检索和整理全部记录" : "Find and organize all clips";
    public static string ShareReport => IsChinese ? "共享报告…" : "Share report…";
    public static string ShareReportTip => IsChinese
        ? "核对已导出的报告后打开 Windows 共享"
        : "Review the exported report before opening Windows Share";
    public static string ShortcutsQuick => IsChinese ? "快捷键与快贴" : "Shortcuts & quick paste";
    public static string ShowExtraGroups => IsChinese ? "显示富文本、文件和颜色分组" : "Show Rich text, Files and Colors";
    public static string ShowFile => IsChinese ? "定位文件" : "Show file";
    public static string ShowFooter => IsChinese ? "显示底部状态栏" : "Show status bar";
    public static string SplitFiles => IsChinese ? "多个文件分别保存" : "Save each file separately";
    public static string StartupWindow => IsChinese ? "启动、窗口与导航" : "Startup, windows & navigation";
    public static string TaskbarHelp => IsChinese
        ? "下次呼出浮窗时生效，便于使用 Alt + Tab 和辅助工具"
        : "Available in Alt + Tab and accessibility tools the next time the panel opens";
    public static string Tone => IsChinese ? "提示音" : "Sound";
    public static string ToneHelp => IsChinese
        ? "选择音效可试听。一次复制多项只响一次。"
        : "Select a sound to hear it. Copying several items plays it once.";
    public static string UnlimitedAge => IsChinese ? "0 表示不按时间清理" : "Enter 0 to keep clips indefinitely";
    public static string ViewFormats => IsChinese ? "查看数据格式和字节" : "View formats and bytes";
    public static string VimHelp => IsChinese
        ? "在结果区按 J、K 上下移动，H、L 切换分组。按 / 搜索。"
        : "In results, J and K move down and up, H and L switch groups, and / starts a search.";
    public static string VimKeys => IsChinese ? "使用 Vim 导航键" : "Vim navigation";
    public static string WatchInterval => IsChinese ? "监视间隔" : "Check interval";
}
