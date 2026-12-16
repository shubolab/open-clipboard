namespace OpenClipboard;

public static partial class Words
{
    public static string AllClips => IsChinese ? "全部记录" : "All clips";
    public static string BackTip => IsChinese ? "返回  Esc" : "Back  Esc";
    public static string Cancel => IsChinese ? "取消" : "Cancel";
    public static string Changes => IsChinese ? "更新记录" : "What's new";
    public static string ChangesHelp => IsChinese
        ? "更新记录来自本机安装的 Windows 版。打开发布页后，可以在浏览器中下载安装包。"
        : "These notes come with the installed Windows app. Open the release page to download an installer.";
    public static string ClearSearch => IsChinese ? "清除搜索" : "Clear search";
    public static string ClipId => IsChinese ? "记录 ID" : "Clip ID";
    public static string Clips => IsChinese ? "剪贴记录" : "Clips";
    public static string CloseDatabaseTip => IsChinese ? "关闭数据库  Esc" : "Close database  Esc";
    public static string ClosePreviewTip => IsChinese ? "关闭预览  Esc" : "Close preview  Esc";
    public static string CommonActions => IsChinese ? "常用操作" : "Shortcuts";
    public static string Copied => IsChinese ? "复制时间" : "Copied";
    public static string Copy => IsChinese ? "复制" : "Copy";
    public static string CopyTip => IsChinese ? "复制  Ctrl+C" : "Copy  Ctrl+C";
    public static string Database => IsChinese ? "剪贴板数据库" : "Clipboard database";
    public static string DatabaseTitle => IsChinese ? "剪贴板数据库 · Open Clipboard" : "Clipboard database · Open Clipboard";
    public static string DatabaseView => IsChinese ? "数据库视图" : "Database view";
    public static string DeleteClipTip => IsChinese ? "从数据库删除  Del" : "Delete from database  Del";
    public static string DismissRestart => IsChinese ? "不再显示此建议" : "Don't suggest this again";
    public static string EnableRestart => IsChinese ? "开启提示" : "Allow prompt";
    public static string Export => IsChinese ? "导出" : "Export";
    public static string FindGroup => IsChinese ? "查找分组" : "Find a group";
    public static string Group => IsChinese ? "分组" : "Group";
    public static string HideSidebarTip => IsChinese ? "隐藏分组侧栏  Ctrl+B" : "Hide group sidebar  Ctrl+B";
    public static string HideTip => IsChinese ? "隐藏到托盘  Esc" : "Hide in system tray  Esc";
    public static string History => IsChinese ? "历史记录" : "History";
    public static string Import => IsChinese ? "导入" : "Import";
    public static string KeepOffTip => IsChinese ? "保持关闭  Enter" : "Keep off  Enter";
    public static string ManageGroupsTip => IsChinese ? "调整分组  Ctrl+M" : "Manage groups  Ctrl+M";
    public static string Markup => IsChinese ? "标记" : "Annotate";
    public static string Maximize => IsChinese ? "最大化" : "Maximize";
    public static string Minimize => IsChinese ? "最小化" : "Minimize";
    public static string More => IsChinese ? "更多操作" : "More actions";
    public static string MoreHelp => IsChinese
        ? "右键或 Shift+F10 打开布局与更多操作"
        : "Right-click or press Shift+F10 for layout and more options";
    public static string NewClipOrGroup => IsChinese ? "新建文本或分组" : "New text or group";
    public static string NewGroup => IsChinese ? "新建分组" : "New group";
    public static string NewGroupTip => IsChinese ? "新建普通分组  Ctrl+Shift+N" : "New group  Ctrl+Shift+N";
    public static string NextClipTip => IsChinese ? "下一条  ↓" : "Next clip  ↓";
    public static string NoMatches => IsChinese ? "没有匹配的记录" : "No matching clips";
    public static string NotNow => IsChinese ? "暂不开启" : "Not now";
    public static string OpenHistory => IsChinese ? "打开历史" : "Open history";
    public static string OrganizeTip => IsChinese ? "整理到分组  Ctrl+M" : "Move or add to group  Ctrl+M";
    public static string PasteSequence => IsChinese ? "逐张粘贴" : "Paste in order";
    public static string PickMarkupTip => IsChinese ? "选择一张图片标记  Ctrl+E" : "Select one image to annotate  Ctrl+E";
    public static string PinSelectionTip => IsChinese ? "置顶或取消置顶  Ctrl+P" : "Pin or unpin  Ctrl+P";
    public static string PinTip => IsChinese ? "置顶  Ctrl+P" : "Pin  Ctrl+P";
    public static string PinWindow => IsChinese ? "固定窗口" : "Keep on top";
    public static string PopOutTip => IsChinese ? "在独立窗口预览  Ctrl+Shift+P" : "Open in a separate window  Ctrl+Shift+P";
    public static string PossiblyInterrupted => IsChinese ? "上次可能未正常退出" : "Open Clipboard may have closed unexpectedly";
    public static string PreviewClips => IsChinese ? "快速预览候选" : "Clips in quick preview";
    public static string PreviewSelectionTip => IsChinese ? "预览所选记录  Space" : "Preview selection  Space";
    public static string PreviousClipTip => IsChinese ? "上一条  ↑" : "Previous clip  ↑";
    public static string QuickStart => IsChinese ? "快速开始" : "Quick start";
    public static string Recording => IsChinese ? "记录中" : "Active";
    public static string ResizePreview => IsChinese ? "调整预览宽度" : "Resize preview";
    public static string ResizePreviewTip => IsChinese
        ? "拖动调整预览宽度，双击恢复默认"
        : "Drag to resize the preview. Double-click to reset.";
    public static string RestartHelp => IsChinese
        ? "运行至少 1 分钟后，系统才可能提示。暂停记录会保持暂停，未保存的编辑内容无法恢复。"
        : "Windows can offer to restart after one minute of use. Paused recording stays paused. Unsaved edits cannot be recovered.";
    public static string RestartOffer => IsChinese
        ? "要在应用意外退出或无响应时，让 Windows 提示重新打开吗？确认后，应用将在托盘中继续运行。"
        : "Let Windows offer to restart the app if it crashes or stops responding? The app will keep running in the system tray.";
    public static string ReturnToTransfer => IsChinese ? "返回正在处理文件的窗口" : "Return to the file transfer window";
    public static string SaveImage => IsChinese ? "保存图片" : "Save image";
    public static string SaveSelectionTip => IsChinese
        ? "按显示顺序保存所有选中图片  Ctrl+S"
        : "Save selected images in display order  Ctrl+S";
    public static string SearchDatabase => IsChinese ? "搜索数据库" : "Search database";
    public static string SearchHistory => IsChinese ? "搜索剪贴板历史" : "Search clipboard history";
    public static string SearchPlaceholder => IsChinese ? "搜索内容、来源或文件名" : "Search clips, apps or files";
    public static string Select => IsChinese ? "选择" : "Select";
    public static string Settings => IsChinese ? "设置" : "Settings";
    public static string SettingsTip => IsChinese
        ? "设置  Ctrl+,\n右键打开布局与更多操作"
        : "Settings  Ctrl+,\nRight-click for layout and more options";
    public static string ShowHistory => IsChinese ? "呼出历史" : "Show history";
    public static string StandaloneTip => IsChinese ? "打开独立窗口  Ctrl+Shift+Space" : "Open main window  Ctrl+Shift+Space";
    public static string StoredLocally => IsChinese ? "仅保存在本机" : "Local only";
    public static string SwitchGroup => IsChinese ? "切换分组" : "Switch group";
    public static string SwitchLayout => IsChinese ? "切换布局" : "Change layout";
    public static string Text => IsChinese ? "文本" : "Text";
    public static string TextLength => IsChinese ? "文本长度" : "Length";
    public static string ToggleSidebar => IsChinese ? "切换分组侧栏" : "Toggle group sidebar";
    public static string Undo => IsChinese ? "撤销" : "Undo";
    public static string UnpinTip => IsChinese ? "取消置顶  Ctrl+P" : "Unpin  Ctrl+P";
    public static string ViewGroupTip => IsChinese ? "在数据库中查看当前分组  Ctrl+D" : "View this group in the database  Ctrl+D";
    public static string Welcome => IsChinese ? "欢迎使用 Open Clipboard" : "Welcome to Open Clipboard";
    public static string ZoomWindow => IsChinese ? "最大化或还原" : "Maximize or restore";
}
