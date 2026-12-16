namespace OpenClipboard;

public static partial class Words
{
    public static string AddedNamed => IsChinese ? "已将 {0} 条记录加入「{1}」" : "Added {0} to “{1}”";
    public static string AddedTo => IsChinese ? "已添加 {0} 条到" : "Added {0} to ";
    public static string AddEmptyHint => IsChinese
        ? "将记录拖到分组，或在这里按 Ctrl + N 新建文本。"
        : "Drag clips to this group or press Ctrl + N to create text here.";
    public static string AddTo => IsChinese ? "添加到分组" : "Add to group";
    public static string AddToGroup => IsChinese ? "添加到「{0}」" : "Add to “{0}”";
    public static string AddToHistory => IsChinese ? "添加到历史" : "Add to history";
    public static string BackInAll => IsChinese ? "已在首页显示" : "Visible in All";
    public static string CannotDrop => IsChinese
        ? "无法接收此内容，或来源要求跳过"
        : "Unsupported content or restricted by the source";
    public static string CannotWrite => IsChinese ? "无法写入，请选择其他位置。" : "Can't write here. Choose another location.";
    public static string ChangeName => IsChinese ? "修改名称" : "Rename";
    public static string CheckingFormats => IsChinese ? "正在检查列表格式…" : "Checking list formats…";
    public static string ChooseImage => IsChinese ? "选择图片标记…" : "Select image to annotate…";
    public static string ChooseImageFolder => IsChinese
        ? "为 {0:N0} 张图片选择保存位置"
        : "Choose a location for the selected images ({0:N0})";
    public static string ClickTray => IsChinese ? "点击托盘图标" : "click the tray icon";
    public static string ClipboardBusy => IsChinese ? "正在使用剪贴板，请稍后再试。" : "Clipboard busy. Try again shortly.";
    public static string ClipChanged => IsChinese ? "这条记录已更改。" : "This clip has changed.";
    public static string ClipDetails => IsChinese ? "记录详情" : "Clip details";
    public static string ClipFormats => IsChinese ? "导出记录 #{0} 的 {1} 种格式" : "Export formats ({1}) for clip #{0}";
    public static string ClipLinkHelp => IsChinese ? "仅供本机使用，打开后定位这条记录" : "Opens this clip on this PC only";
    public static string CombinedCopyFormat => IsChinese ? "合并复制格式" : "Combined copy format";
    public static string CombinedPasteFormat => IsChinese ? "合并粘贴格式" : "Combined paste format";
    public static string CompactList => IsChinese ? "简洁列表" : "Compact list";
    public static string ConfirmDelete => IsChinese ? "确认删除" : "Delete";
    public static string ConfirmRemove => IsChinese ? "确认移除" : "Remove";
    public static string ContentChanged => IsChinese ? "内容已变化，请重新选择。" : "Content changed. Select again.";
    public static string CopiedCount => IsChinese ? "已复制 {0} 条" : "Copied {0}";
    public static string CopiedDemoLink => IsChinese ? "已复制链接 · 仅供示例空间使用" : "Link copied · sample workspace only";
    public static string CopiedLocalLink => IsChinese ? "已复制条目链接 · 仅本机有效" : "Clip link copied · this PC only";
    public static string CopiedOk => IsChinese ? "已复制" : "Copied";
    public static string CopiedPlain => IsChinese ? "已复制纯文本" : "Plain text copied";
    public static string CopiedPrefix => IsChinese ? "已复制 · " : "Copied · ";
    public static string CopyAs => IsChinese ? "复制为" : "Copy as";
    public static string CopyClipboard => IsChinese ? "复制到剪贴板" : "Copy to clipboard";
    public static string CopyImages => IsChinese ? "合并复制图片" : "Copy images together";
    public static string CopyMixed => IsChinese ? "合并复制图文" : "Copy text and images together";
    public static string CopyMixedPlain => IsChinese ? "复制图文并清除文字格式" : "Copy without text formatting";
    public static string CopyMixedStyled => IsChinese ? "复制图文并保留文字格式" : "Copy with text formatting";
    public static string CopyOriginal => IsChinese ? "复制原格式" : "Copy original format";
    public static string CopyPlain => IsChinese ? "复制纯文本" : "Copy as plain text";
    public static string CountSuffix => IsChinese ? " {0} 条" : " ({0})";
    public static string CreateImageFolder => IsChinese
        ? "新建「{0}」文件夹。\n按显示顺序保存为 {1} 到 {2}。"
        : "Create folder “{0}”.\nSave in display order from {1} to {2}.";
    public static string CreateSamples => IsChinese ? "创建示例项目" : "Add samples";
    public static string CurrentLayout => IsChinese ? "当前布局" : "Current layout";
    public static string Delete => IsChinese ? "删除" : "Delete";
    public static string DeletedCount => IsChinese ? "已删除 {0} 条记录" : "Deleted {0}";
    public static string DeleteGroup => IsChinese ? "删除分组…" : "Delete group…";
    public static string DeleteGroupQuestion => IsChinese
        ? "删除分组「{0}」吗？\n记录会保留，未被其他分组或置顶保护的条目将遵循普通清理规则。"
        : "Delete “{0}”?\nClips will stay in history. Standard retention applies unless pinned or kept in another group.";
    public static string DeleteSelected => IsChinese ? "删除选中的 {0} 条记录？" : "Delete selection ({0})?";
    public static string Demo => IsChinese ? "示例空间" : "Samples";
    public static string DemoHelp => IsChinese
        ? "历史和设置仅在本次运行中有效。复制和粘贴会写入系统剪贴板。"
        : "History and settings last for this session only. Copy and paste use the system clipboard.";
    public static string DemoLinkHelp => IsChinese ? "只在示例空间中定位" : "Locates the clip in the sample workspace only";
    public static string DemoNotOpen => IsChinese
        ? "示例空间未打开，此链接不可用。"
        : "Open the sample workspace before using this link.";
    public static string DemoTitle => IsChinese ? "Open Clipboard · 示例空间" : "Open Clipboard · Sample workspace";
    public static string DemoToast => IsChinese
        ? "示例在退出时清空，复制会写入系统剪贴板"
        : "Samples clear on exit. Copy uses the system clipboard.";
    public static string Details => IsChinese ? "查看详情" : "Show details";
    public static string DifferentWorkspace => IsChinese ? "链接属于另一个空间" : "Link belongs to another workspace";
    public static string DiscardConditions => IsChinese ? "放弃尚未保存的排除条件吗？" : "Discard unsaved conditions?";
    public static string DiscardExclusions => IsChinese ? "放弃尚未保存的排除规则吗？" : "Discard the unsaved rule?";
    public static string DiscardGroup => IsChinese ? "放弃尚未保存的分组改动吗？" : "Discard unsaved group changes?";
    public static string DiscardNames => IsChinese ? "放弃尚未添加的进程名吗？" : "Discard the process names you haven't added?";
    public static string DiscardText => IsChinese ? "放弃尚未保存的文本吗？" : "Discard unsaved text?";
    public static string DiscardTitle => IsChinese ? "放弃尚未保存的标题吗？" : "Discard the unsaved title?";
    public static string DragFailed => IsChinese ? "拖放未完成，请重试。" : "Drop incomplete. Try again.";
    public static string DropHint => IsChinese ? "  ·  可拖入记录" : "  ·  Drop clips here";
    public static string DropSmart => IsChinese ? "智能分组按规则筛选，请拖到历史区域" : "Smart groups use rules. Drop into history.";
    public static string DropTooLarge => IsChinese
        ? "拖入内容超过队列容量，请稍后重试。"
        : "Dropped data exceeds queue capacity. Try again later.";
    public static string EditGroup => IsChinese ? "编辑分组" : "Edit group";
    public static string EditText => IsChinese ? "编辑文本" : "Edit text";
    public static string EmptyGroupSuffix => IsChinese ? "暂无记录" : " is empty";
    public static string ExcludedSource => IsChinese ? "已排除来源应用" : "Source app excluded";
    public static string ExistingSamples => IsChinese ? "示例已经存在" : "Samples already exist";
    public static string ExitBeforeDemo => IsChinese
        ? "请先从托盘退出 Open Clipboard，再打开示例空间。"
        : "Quit Open Clipboard from the system tray before opening the sample workspace.";
    public static string ExportCanceled => IsChinese ? "已取消导出" : "Export canceled";
    public static string ExportDiagnostics => IsChinese ? "导出本机诊断报告" : "Export local diagnostics";
    public static string ExportFailed => IsChinese ? "无法导出，请换个位置重试" : "Export failed. Try a different folder.";
    public static string ExportGroupPortable => IsChinese ? "导出分组为 PasteNow 格式…" : "Export group to PasteNow…";
    public static string ExportRawData => IsChinese ? "导出原始数据" : "Export raw data";
    public static string FallbackKey => IsChinese ? "当前使用 " : "Using ";
    public static string FindGroupMenu => IsChinese ? "查找分组…" : "Find group…";
    public static string FirstCopyHelp => IsChinese ? "复制文字、图片或文件后，\n" : "Copy text, images or files.\nThen ";
    public static string Float => IsChinese ? "切换到浮窗" : "Switch to floating panel";
    public static string GridView => IsChinese ? "网格视图" : "Grid";
    public static string GroupChanged => IsChinese ? "分组已变化，请重新选择。" : "This group changed. Select it again.";
    public static string GroupDeleted => IsChinese ? "已删除分组，记录已保留" : "Group deleted. Clips kept.";
    public static string GroupOrClipChanged => IsChinese
        ? "记录或分组已变化，请重新选择。"
        : "The clips or group changed. Select again.";
    public static string Help => IsChinese ? "Open Clipboard 帮助" : "Open Clipboard help";
    public static string HiddenAll => IsChinese
        ? "已临时隐藏「全部」，可从 ＋ 恢复。重启后自动显示。"
        : "All hidden. Restore it with + or restart the app.";
    public static string HiddenCount => IsChinese ? "已从首页隐藏 {0} 条，分组内保留" : "Hidden from All ({0}). Kept in groups.";
    public static string HiddenDeleted => IsChinese ? "已隐藏 {0} 条，删除 {1} 条" : "Hidden {0}, deleted {1}";
    public static string HideAll => IsChinese ? "临时隐藏「全部」" : "Hide All for this session";
    public static string HideAllHint => IsChinese
        ? "  ·  Alt + 右键可临时隐藏"
        : "  ·  Alt + right-click to hide for this session";
    public static string HideAndDelete => IsChinese ? "隐藏 {0} 条，删除 {1} 条？" : "Hide {0} and delete {1}?";
    public static string HideFooter => IsChinese ? "隐藏底部状态栏" : "Hide status bar";
    public static string HideFromAll => IsChinese ? "从首页隐藏" : "Hide from All";
    public static string HideSelected => IsChinese ? "从首页隐藏 {0} 条？" : "Hide selection from All ({0})?";
    public static string HideSidebar => IsChinese ? "隐藏分组侧栏" : "Hide group sidebar";
    public static string HistoryShort => IsChinese ? "历史" : "history";
    public static string HotkeyConflict => IsChinese ? "快捷键已被占用，请从托盘打开" : "Shortcut in use. Open from the system tray.";
    public static string ImageChanged => IsChinese ? "图片已变化，请重新选择。" : "The image changed. Select it again.";
    public static string ImageSavedHistory => IsChinese
        ? "图片已保存到历史，剪贴板保持不变"
        : "Image saved to history. Clipboard unchanged.";
    public static string ImagesOnly => IsChinese ? "批量保存时请只选图片。" : "Only select images for batch saving.";
    public static string ImportLines => IsChinese ? "逐行导入文本…" : "Import text by line…";
    public static string ImportLinesHere => IsChinese ? "逐行导入到此分组…" : "Import lines into this group…";
    public static string ImportPasteNow => IsChinese ? "从 PasteNow 导入…" : "Import from PasteNow…";
    public static string InspectFormats => IsChinese ? "检查数据格式…" : "Inspect formats…";
    public static string InspectionChanged => IsChinese
        ? "检查的数据与记录不一致，请重新选择。"
        : "Data differs from this clip. Select it again.";
    public static string JoinGroup => IsChinese ? "加入" : "Add";
    public static string KeptClipboard => IsChinese ? "剪贴板已更新，已保留新内容。" : "Clipboard changed. Kept the new content.";
    public static string LastApp => IsChinese ? "上一个应用" : "Previous app";
    public static string LastClipChanged => IsChinese
        ? "上次选中的记录已变化，请重新选择。"
        : "The last selection changed. Select again.";
    public static string LeaveGroup => IsChinese ? "移出" : "Remove";
    public static string LinkDeliveryFailed => IsChinese
        ? "当前窗口无法接收链接，请在本机历史搜索框中粘贴链接。"
        : "Unable to open the link. Paste it into the history search box on this PC.";
    public static string LinkScope => IsChinese
        ? "链接只在这台电脑和当前空间有效"
        : "This link only works on this PC and in the current workspace";
    public static string LoadingClip => IsChinese ? "正在加载条目…" : "Loading clip…";
    public static string LoadingHistory => IsChinese ? "正在加载历史…" : "Loading history…";
    public static string LocalDrag => IsChinese
        ? "此选区仅支持面板内拖动。可分批拖出同类记录。"
        : "Drag this selection within the panel. To drag out, select clips of the same type.";
    public static string LoginOff => IsChinese ? "已关闭登录启动" : "Startup disabled";
    public static string LoginOn => IsChinese ? "已添加登录启动项" : "Startup enabled";
    public static string MembershipSummary => IsChinese ? "{0} 条记录已{1}「{2}」" : "{1} · “{2}” ({0})";
    public static string MissingClip => IsChinese ? "没有找到这条记录" : "Clip not found";
    public static string MissingClipHelp => IsChinese
        ? "请在原来的本机历史中打开，或检查记录是否已删除。"
        : "Open this link on the original PC or check whether the clip was deleted.";
    public static string MissingIdHelp => IsChinese
        ? "当前分组中没有这个编号，试试在「全部」中查找。"
        : "No clip with that ID in this group. Try All.";
    public static string MoveDown => IsChinese ? "向下移动" : "Move down";
    public static string MoveLeft => IsChinese ? "向左移动" : "Move left";
    public static string MoveRight => IsChinese ? "向右移动" : "Move right";
    public static string MoveUp => IsChinese ? "向上移动" : "Move up";
    public static string New => IsChinese ? "新建" : "New";
    public static string NewRegular => IsChinese ? "新建普通分组" : "New group";
    public static string NewRich => IsChinese ? "新建富文本" : "New rich text";
    public static string NewSmart => IsChinese ? "新建智能分组" : "New smart group";
    public static string NewText => IsChinese ? "新建文本" : "New text";
    public static string NewTextHere => IsChinese ? "在此新建文本" : "New text here";
    public static string NoBrowser => IsChinese ? "未找到可用的浏览器。" : "No browser available.";
    public static string NoHistory => IsChinese ? "剪贴板还是空的" : "Your clipboard is empty";
    public static string NoPinsYet => IsChinese ? "还没有置顶内容" : "Nothing pinned yet";
    public static string NothingAdded => IsChinese ? "未添加记录" : "No clips added";
    public static string NotSaved => IsChinese ? "未记录当前内容。" : "This content was skipped.";
    public static string NumberUnavailable => IsChinese
        ? "当前可见范围没有这个编号，请重新选择。"
        : "No visible item has that number. Select again.";
    public static string OpenDetached => IsChinese ? "在独立窗口预览" : "Open in a separate window";
    public static string OpenFailed => IsChinese ? "无法打开或定位文件。" : "Can't open or locate the file.";
    public static string OrderSaved => IsChinese ? "已更新分组内的顺序" : "Group order updated";
    public static string PasteAs => IsChinese ? "粘贴为" : "Paste as";
    public static string PasteDocumentHelp => IsChinese
        ? "按显示顺序合成一份文档。纯文本应用将显示图片尺寸标记。"
        : "Combine in display order. Plain text apps show a size marker for each image.";
    public static string PasteInterrupted => IsChinese ? "剪贴板已更新，已停止粘贴" : "Clipboard changed. Paste stopped.";
    public static string PasteManually => IsChinese
        ? "已复制，请在目标应用按 Ctrl + V"
        : "Copied. Press Ctrl + V in the target app.";
    public static string PasteMixedPlain => IsChinese ? "粘贴图文并清除文字格式" : "Paste without text formatting";
    public static string PasteMixedPrefix => IsChinese ? "图文粘贴至 " : "Paste text and images into ";
    public static string PasteMixedStyled => IsChinese ? "粘贴图文并保留文字格式" : "Paste with text formatting";
    public static string PasteOriginal => IsChinese ? "粘贴原格式" : "Paste original format";
    public static string PastePlain => IsChinese ? "粘贴纯文本" : "Paste as plain text";
    public static string PasteSequenceTo => IsChinese ? "逐张粘贴至 " : "Paste one by one into ";
    public static string PasteSeries => IsChinese ? "逐张粘贴至 {0} · {1:N0} 张" : "Paste one by one into {0} · {1:N0}";
    public static string PasteToPrefix => IsChinese ? "粘贴至 " : "Paste to ";
    public static string PastingNumber => IsChinese ? "正在粘贴第 {0} / {1} 张图片…" : "Pasting image {0} of {1}…";
    public static string PauseClipboard => IsChinese ? "暂停记录剪贴板" : "Pause recording";
    public static string Paused => IsChinese ? "已暂停记录" : "Recording paused";
    public static string PausedShort => IsChinese ? "已暂停" : "Paused";
    public static string PdfChanged => IsChinese ? "PDF 已变化，请重新选择。" : "The PDF changed. Select it again.";
    public static string PdfFilter => IsChinese ? "PDF 文档 (*.pdf)|*.pdf" : "PDF document (*.pdf)|*.pdf";
    public static string PdfSaved => IsChinese ? "已保存原始 PDF" : "Original PDF saved";
    public static string PictureFilter => IsChinese ? "{0} 图片 (*{1})|*{2}" : "{0} image (*{1})|*{2}";
    public static string Pin => IsChinese ? "置顶" : "Pin";
    public static string PinEmptyHint => IsChinese
        ? "选中常用内容按 Ctrl + P，就能在这里快速找到。"
        : "Select a clip and press Ctrl + P to keep it here.";
    public static string PinnedDone => IsChinese ? "已置顶" : "Pinned";
    public static string PinnedWindow => IsChinese ? "窗口置顶" : "On top";
    public static string PngFilter => IsChinese ? "PNG 图片 (*.png)|*.png" : "PNG image (*.png)|*.png";
    public static string PngSaved => IsChinese ? "已保存 PNG 图片" : "PNG image saved";
    public static string PressPrefix => IsChinese ? "按 " : "press ";
    public static string QueueFull => IsChinese ? "保存队列已满，请稍后重试" : "Save queue full. Try again later.";
    public static string QuickNote => IsChinese ? "在面板内速记" : "Quick note in panel";
    public static string QuitAfterLogin => IsChinese ? "启动项设置完成后将退出" : "Will quit when startup settings are saved";
    public static string RawExported => IsChinese ? "原始数据已导出" : "Raw data exported";
    public static string RawExportHelp => IsChinese
        ? "此 JSON 未加密，包含已存格式的原始字节，可能含来源网址或文件路径。跨平台迁移请使用数据库的 PasteNow 导出。"
        : "This unencrypted JSON contains raw bytes and may include source URLs or file paths. Use PasteNow export in the database for cross-platform transfers.";
    public static string RawFilter => IsChinese ? "原始剪贴板数据 (*.json)|*.json" : "Raw clipboard data (*.json)|*.json";
    public static string ReadingClipboard => IsChinese ? "正在读取剪贴板…" : "Reading clipboard…";
    public static string ReadLocalHelp => IsChinese
        ? "现在读取本机图片。长边最多 1,600 像素，任意一张不可用时整批取消。"
        : "Reads local images now, up to 1,600 px on the longest side. The batch stops if any image is unavailable.";
    public static string ReadSnapshotHelp => IsChinese
        ? "使用记录中保存的图片，不读取当前文件。长边最多 1,600 像素。"
        : "Uses saved snapshots up to 1,600 px on the longest side. Current files stay unopened.";
    public static string RemainsPaused => IsChinese ? "  ·  监控仍暂停" : "  ·  Recording stays paused";
    public static string RemovedAll => IsChinese ? "已移出所有分组并取消置顶，共 {0} 条" : "Unpinned and removed from groups ({0})";
    public static string RemovedSamples => IsChinese ? "已移除未使用的示例" : "Unused samples removed";
    public static string RemoveFromAll => IsChinese ? "从首页移除" : "Remove from All";
    public static string RemovePinned => IsChinese ? "移除置顶分组…" : "Remove pinned group…";
    public static string Rename => IsChinese ? "修改标题" : "Edit title";
    public static string RenamePinned => IsChinese ? "修改置顶分组名称" : "Rename pinned group";
    public static string ReopenMenu => IsChinese ? "选区已变化，请重新打开菜单。" : "Selection changed. Reopen the menu.";
    public static string ReportExported => IsChinese ? "已导出诊断报告" : "Report exported";
    public static string ReportFilePrefix => IsChinese ? "Open Clipboard - 诊断报告 " : "Open Clipboard - Diagnostics ";
    public static string RestartUnavailable => IsChinese
        ? "Windows 暂时无法更改恢复设置，已保留原选项。"
        : "Windows couldn't update restart settings. Your previous choice is still active.";
    public static string RestoredCount => IsChinese ? "已恢复 {0} 条记录" : "Restored {0}";
    public static string RestoredGroups => IsChinese ? "已恢复缺少的分组" : "Missing groups restored";
    public static string RestoredSkip => IsChinese ? "已恢复 {0} 条，跳过已有内容" : "Restored {0}. Existing clips skipped.";
    public static string RestoreFooter => IsChinese
        ? "右键齿轮或按 Ctrl + / 恢复状态栏"
        : "Right-click Settings or press Ctrl + / to restore the status bar";
    public static string RestoreGroups => IsChinese ? "恢复缺少的默认分组" : "Restore missing default groups";
    public static string Resume => IsChinese ? "继续记录" : "Resume";
    public static string ResumeClipboard => IsChinese ? "继续记录剪贴板" : "Resume recording";
    public static string Resumed => IsChinese ? "已继续记录" : "Recording resumed";
    public static string ResumeFirst => IsChinese ? "已暂停记录，请先继续记录。" : "Resume recording first.";
    public static string ResumeHint => IsChinese
        ? "继续记录后，新的复制内容会保存在本机。"
        : "Resume recording to save new clips locally.";
    public static string RetentionConfirm => IsChinese
        ? "按新的保留时长，将立即删除 {0} 条普通记录，从首页隐藏 {1} 条已分组记录。\n清理无法撤销，继续吗？"
        : "This will delete {0} from history now and hide {1} grouped clips from All.\nThis cleanup cannot be undone. Continue?";
    public static string RetrieveHelp => IsChinese ? " 随时找回。" : " to find them again.";
    public static string RetrySoon => IsChinese ? "请稍后重试。" : "Try again shortly.";
    public static string RichList => IsChinese ? "丰富列表" : "Rich list";
    public static string SaveAsText => IsChinese ? "请另存为 TXT 文本" : "Choose a .txt file";
    public static string SaveClipboard => IsChinese ? "保存剪贴内容" : "Save clipboard content";
    public static string SavedCount => IsChinese ? "已保存 {0} 条" : "Saved {0}";
    public static string SavedImagesTo => IsChinese ? "已将 {0:N0} 张图片保存到「{1}」" : "Saved {0:N0} to “{1}”";
    public static string SavedName => IsChinese ? "已保存「{0}」" : "Saved “{0}”";
    public static string SavedPrefix => IsChinese ? "已保存 " : "Saved ";
    public static string SavedText => IsChinese ? "已保存文本" : "Text saved";
    public static string SavedTitle => IsChinese ? "已保存标题" : "Title saved";
    public static string SaveImages => IsChinese ? "保存 {0:N0} 张图片…" : "Save images ({0:N0})…";
    public static string SaveImagesHelp => IsChinese
        ? "保存原尺寸图片。同名文件夹会自动加编号，已有文件保持不变。"
        : "Images keep their original size. Duplicate folders get a numbered name. Existing files are left untouched.";
    public static string SaveImagesTo => IsChinese ? "保存 {0:N0} 张图片  ·  {1}" : "Save images ({0:N0})  ·  {1}";
    public static string SaveMultiple => IsChinese ? "保存多张图片" : "Save images";
    public static string SaveRawJson => IsChinese ? "请将原始数据保存为 .json 文件。" : "Save the raw data as a .json file.";
    public static string SaveSnapshot => IsChinese ? "另存图片快照" : "Save snapshot as";
    public static string SavingRules => IsChinese
        ? "正在保存导入的规则，请稍后重试。"
        : "Imported rules are being saved. Try again shortly.";
    public static string SearchHint => IsChinese ? "试试更短的关键词，或清除当前搜索。" : "Try a shorter term or clear your search.";
    public static string Searching => IsChinese ? "正在搜索…" : "Searching…";
    public static string SelectAgain => IsChinese ? "请重新选择记录。" : "Select the clips again.";
    public static string SelectedChanged => IsChinese ? "选中的记录已变化，请重新选择。" : "Selected clips changed. Select again.";
    public static string SelectForEdit => IsChinese
        ? "请选择多张图片，或单独选中要编辑的记录。"
        : "Select multiple images or a single clip to edit.";
    public static string SelectImageAgain => IsChinese ? "图片已改变，请重新选择。" : "Image changed. Select it again.";
    public static string SelectionChanged => IsChinese ? "选区已变化，请重新选择。" : "Selection changed. Select again.";
    public static string SelectOne => IsChinese ? "请先单独选中要操作的记录。" : "Select a single clip first.";
    public static string SequenceHelp => IsChinese
        ? "每张间隔约一秒。重新呼出历史、复制或操作鼠标键盘会停止。\nCtrl+C 合并复制图片。"
        : "About one second per image. Reopening history, copying or using your mouse or keyboard stops the sequence.\nCtrl+C copies images together.";
    public static string SequenceStopped => IsChinese
        ? "已停止粘贴，已发送 {0} / {1} 张图片。"
        : "Paste stopped. Sent {0} of {1} images.";
    public static string Share => IsChinese ? "共享" : "Share";
    public static string ShareClipLink => IsChinese ? "共享条目链接…" : "Share clip link…";
    public static string ShareMore => IsChinese ? "共享…" : "Share…";
    public static string Shortcuts => IsChinese ? "快捷键" : "Shortcuts";
    public static string ShortcutTaken => IsChinese
        ? "快捷键已被占用，请选择其他组合。"
        : "Shortcut in use. Choose another combination.";
    public static string ShowAll => IsChinese ? "显示「全部」" : "Show All";
    public static string ShowInAll => IsChinese ? "在首页显示" : "Show in All";
    public static string ShowSidebar => IsChinese ? "显示分组侧栏" : "Show group sidebar";
    public static string SkippedCount => IsChinese ? "，跳过 {0} 条" : ", skipped {0}";
    public static string Smart => IsChinese ? "智能" : "Smart";
    public static string SmartEmptyHint => IsChinese
        ? "符合筛选条件的记录会自动出现在这里。"
        : "Matching clips will appear here automatically.";
    public static string SmartGroup => IsChinese ? "智能分组" : "Smart group";
    public static string SmartHint => IsChinese ? "  ·  智能分组" : "  ·  Smart group";
    public static string SnapshotChanged => IsChinese ? "快照已更新，请重新打开预览。" : "The snapshot changed. Reopen the preview.";
    public static string SnapshotFile => IsChinese
        ? "快照 {0:yyyyMMdd-HHmmss} ({1}){2}"
        : "Snapshot {0:yyyyMMdd-HHmmss} ({1}){2}";
    public static string SnapshotSuffix => IsChinese ? " 快照" : " snapshot";
    public static string SortByTime => IsChinese ? "按时间排序" : "Sort by time";
    public static string SortedByTime => IsChinese ? "已按时间排序" : "Sorted by time";
    public static string Standalone => IsChinese ? "打开独立窗口" : "Open main window";
    public static string StartupFailed => IsChinese
        ? "启动失败。请检查本地数据目录或剪贴板是否可用。\n\n"
        : "Open Clipboard couldn't start. Check access to the local data folder and clipboard.\n\n";
    public static string Sticky => IsChinese ? "保持浮窗打开" : "Keep panel open";
    public static string SvgFilter => IsChinese
        ? "SVG 矢量图片 (*.svg)|*.svg|PNG 图片 (*.png)|*.png"
        : "SVG vector image (*.svg)|*.svg|PNG image (*.png)|*.png";
    public static string SvgSaved => IsChinese ? "已保存原始 SVG" : "Original SVG saved";
    public static string SwitchLayoutPrefix => IsChinese ? "切换布局  ·  " : "Layout  ·  ";
    public static string TargetUnavailable => IsChinese ? "粘贴目标已不可用，请重新呼出面板" : "Target unavailable. Reopen the panel.";
    public static string TextEditor => IsChinese ? "文本编辑器" : "Text editor";
    public static string TextFilter => IsChinese ? "UTF-8 文本 (*.txt)|*.txt" : "UTF-8 text (*.txt)|*.txt";
    public static string TextInHistory => IsChinese ? "文本已保存到历史" : "Text saved to history";
    public static string TextLimit => IsChinese ? "文本超过单条大小上限。" : "This text exceeds the limit for a single clip.";
    public static string TextSavedUtf => IsChinese ? "已保存 UTF-8 文本" : "UTF-8 text saved";
    public static string TitleRemoved => IsChinese ? "已移除标题" : "Title removed";
    public static string TryAgain => IsChinese ? "操作失败，请重试或检查本地存储。" : "Please try again or check local storage.";
    public static string TrySamples => IsChinese ? "添加示例体验" : "Try samples";
    public static string TryShortly => IsChinese ? "请稍后重试" : "Try again shortly";
    public static string UndoCreateSamples => IsChinese ? "撤销创建示例项目" : "Undo adding samples";
    public static string UndoSamples => IsChinese ? "撤销示例" : "Undo samples";
    public static string UndoSamplesHelp => IsChinese ? "可撤销刚创建的示例" : "Undo the samples you just added";
    public static string UnknownDragSource => IsChinese ? "无法识别来源，已停止拖入" : "Unknown source. Drop canceled.";
    public static string Unpin => IsChinese ? "取消置顶" : "Unpin";
    public static string UnpinnedDone => IsChinese ? "已取消置顶" : "Unpinned";
    public static string UnreadableSelection => IsChinese
        ? "选区已变化或无法读取，请重试。"
        : "The selection changed or is unavailable. Try again.";
    public static string Unstick => IsChinese ? "取消固定浮窗" : "Unpin panel";
    public static string ViewAll => IsChinese ? "查看全部" : "View all";
    public static string ViewDatabase => IsChinese ? "在数据库中查看" : "View in database";
    public static string WorkspaceHelp => IsChinese
        ? "示例空间与本机历史的链接不能混用。"
        : "Sample links and local history links work in their original workspace only.";
}
