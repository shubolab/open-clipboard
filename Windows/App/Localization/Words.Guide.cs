namespace OpenClipboard;

public static partial class Words
{
    public static string AllReleases => IsChinese ? "Windows 历次更新" : "Windows releases";
    public static string AllVersions => IsChinese ? "全部版本" : "All versions";
    public static string AllVersionsTip => IsChinese ? "全部版本  Ctrl+]" : "All versions  Ctrl+]";
    public static string Cancelled => IsChinese ? "已取消" : "Canceled";
    public static string ChangeLayout => IsChinese ? "切换显示布局" : "Switch layout";
    public static string ChangeOrUseTitle => IsChinese ? "修改标题或使用当前网页标题" : "Edit title or use page title";
    public static string CheckFormats => IsChinese ? "查看剪贴板格式" : "Inspect clipboard formats";
    public static string ClearedChanges => IsChinese ? "已清除所列变化" : "Displayed changes cleared";
    public static string ClearShown => IsChinese ? "仅清除此页所列变化" : "Clear only the changes shown here";
    public static string Collapse => IsChinese ? "收起" : "Collapse";
    public static string ConfirmClear => IsChinese ? "确认清除" : "Clear now";
    public static string CopyOnly => IsChinese ? "只复制" : "Copy only";
    public static string CurrentOnly => IsChinese ? "仅看本版" : "Current";
    public static string DemoClears => IsChinese ? "示例空间会在退出时清空。" : "Samples clear on exit.";
    public static string DemoPrivacy => IsChinese
        ? "示例不会写入正式历史。复制和粘贴会使用系统剪贴板。"
        : "Samples stay separate from local history. Copy and paste use the system clipboard.";
    public static string DetachOne => IsChinese ? "固定单条预览" : "Pin clip preview";
    public static string EditAnnotate => IsChinese ? "编辑文字或标记图片" : "Edit text or annotate image";
    public static string EditOrganize => IsChinese ? "编辑和整理" : "Edit & organize";
    public static string EnterDoubleClick => IsChinese ? "Enter  /  双击" : "Enter / double-click";
    public static string ExpandNotes => IsChinese ? "展开其余 {0} 条" : "Show {0} more";
    public static string FromTray => IsChinese ? "从托盘打开" : "Open from tray";
    public static string GetPlain => IsChinese ? "取用纯文本" : "Use plain text";
    public static string GroupsWindows => IsChinese ? "分组与窗口" : "Groups & windows";
    public static string InOtherApps => IsChinese ? "在其他应用中" : "In other apps";
    public static string LayoutMore => IsChinese ? "布局与更多操作" : "Layout & more";
    public static string LocalSnapshot => IsChinese ? "本机快照" : "Local snapshot";
    public static string NoDefaultBrowser => IsChinese ? "无法打开默认浏览器。" : "Can't open the default browser.";
    public static string NumberVisible => IsChinese ? "按当前可见编号取用" : "Choose by visible number";
    public static string OpenSettings => IsChinese ? "打开设置" : "Open settings";
    public static string OpenTarget => IsChinese ? "打开原文件或链接" : "Open original file or link";
    public static string Organize => IsChinese ? "整理到分组" : "Manage groups";
    public static string PageOrUrl => IsChinese ? "单条链接加载网页、显示网址" : "Show page or URL";
    public static string PasteInSequence => IsChinese ? "向外部应用逐张粘贴图片" : "Paste images one by one";
    public static string PasteTarget => IsChinese ? "粘贴到目标窗口" : "Paste into target";
    public static string PlusDigit => IsChinese ? " + 数字" : " + digit";
    public static string PreviewReload => IsChinese ? "本机文件内容预览、刷新" : "Preview or refresh local file";
    public static string PreviousOrNext => IsChinese ? "选择上一条或下一条" : "Previous or next clip";
    public static string QuickUses => IsChinese ? "快选使用" : "Quick select · ";
    public static string Refreshed => IsChinese ? "已刷新" : "Refreshed";
    public static string ReleaseSummaryTip => IsChinese ? "本版摘要  Ctrl+[" : "Current release  Ctrl+[";
    public static string RightClickSettings => IsChinese ? "右键齿轮" : "Right-click Settings";
    public static string SamplesHelp => IsChinese
        ? "只加入历史，不修改系统剪贴板"
        : "Add to history without changing the system clipboard";
    public static string SaveClips => IsChinese ? "保存单条内容或多张图片" : "Save clip or selected images";
    public static string SearchAndUse => IsChinese ? "搜索和取用" : "Search & paste";
    public static string SearchClips => IsChinese ? "搜索历史" : "Search history";
    public static string SelectAdjacent => IsChinese ? "多选相邻记录" : "Select adjacent clips";
    public static string ShareUnavailable => IsChinese ? "无法打开 Windows 共享" : "Unable to open Windows Share";
    public static string ShortcutHelp => IsChinese ? "修改呼出键和数字快选" : "Change the history shortcut and number keys";
    public static string ShortcutSettings => IsChinese ? "快捷键设置" : "Shortcut settings";
    public static string ShowHidePreview => IsChinese ? "预览或收起" : "Toggle preview";
    public static string ShowInExplorer => IsChinese ? "在资源管理器中定位" : "Show in File Explorer";
    public static string SnapshotOrSave => IsChinese ? "查看或另存图片快照" : "View or save image snapshot";
    public static string SpaceKey => IsChinese ? "空格" : "Space";
    public static string SwapWindows => IsChinese ? "独立窗口与浮窗互换" : "Toggle panel and main window";
    public static string SwitchClip => IsChinese ? "切换条目" : "Switch clips";
    public static string Temporary => IsChinese ? "临时使用" : "Use once · ";
    public static string ToggleGroupBar => IsChinese ? "显示或隐藏分组侧栏" : "Toggle group sidebar";
    public static string TogglePin => IsChinese ? "置顶或取消置顶" : "Pin or unpin";
    public static string ToggleQuickList => IsChinese ? "在预览中显示或收起候选" : "Toggle list in preview";
    public static string ToggleStatus => IsChinese ? "显示或隐藏状态栏" : "Toggle status bar";
    public static string UndoDeleteSample => IsChinese ? "撤销删除或创建示例" : "Undo delete or sample creation";
    public static string VerifyReport => IsChinese ? "无法核对本机文件，请重新导出" : "Can't verify the file. Export it again.";
    public static string ViewDb => IsChinese ? "查看数据库" : "Open database";
    public static string ViewGithub => IsChinese ? "在 GitHub 查看" : "View on GitHub";
    public static string WelcomeBusy => IsChinese
        ? "快捷键已被占用，点托盘图标打开历史。"
        : "Shortcut in use. Click the tray icon to open history.";
    public static string WelcomeChoose => IsChinese
        ? "用 ↑ ↓ 选择，底栏显示粘贴目标。独立窗口中只复制。"
        : "Select with ↑ ↓. The footer shows the target app. In the main window, Enter copies.";
    public static string WelcomeCopy => IsChinese ? "像平常一样复制" : "Copy as usual";
    public static string WelcomeCopyOnly => IsChinese ? "选中后按 Enter 复制" : "Press Enter to copy";
    public static string WelcomeEncryption => IsChinese
        ? "历史使用当前 Windows 账户加密，可在设置里排除应用或内容。"
        : "History is encrypted for your Windows account. Exclude apps or content in Settings.";
    public static string WelcomeFallback => IsChinese ? "备用组合已生效。" : "Backup shortcut active. ";
    public static string WelcomeManual => IsChinese
        ? "回到原来的输入框，按 Ctrl + V 粘贴。"
        : "Return to the text field and press Ctrl + V.";
    public static string WelcomeMessage => IsChinese
        ? "随时找回复制过的文字、链接、图片和文件。"
        : "Keep copied text, links, images and files close at hand.";
    public static string WelcomeOtherApp => IsChinese
        ? "在其他应用按 Ctrl + C，内容会加入本机历史。"
        : "Press Ctrl + C in another app to add a clip to local history.";
    public static string WelcomePaste => IsChinese ? "选中后按 Enter 粘贴" : "Press Enter to paste";
    public static string WelcomePaused => IsChinese ? "剪贴板记录已暂停" : "Recording is paused";
    public static string WelcomeResume => IsChinese
        ? "从托盘右键菜单选择「继续记录」，或先试用示例。"
        : "Right-click the tray icon and choose Resume, or try the samples first.";
    public static string WelcomeSearch => IsChinese
        ? "在要粘贴的位置呼出浮窗，直接输入关键词。"
        : "Open the panel where you want to paste and start typing to search.";
    public static string WelcomeStandalone => IsChinese
        ? "优先唤回已打开的独立窗口。按 Ctrl + Shift + Space 切回浮窗。"
        : "Returns to the open main window first. Press Ctrl + Shift + Space to switch to the floating panel.";
}
