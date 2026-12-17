namespace OpenClipboard;

public static partial class Words
{
    public static string ActionCanceled => IsChinese ? "操作已取消" : "Canceled";
    public static string Adaptive => IsChinese ? "自适应" : "Adaptive";
    public static string AppExcluded => IsChinese ? "已排除来源应用。" : "Source app excluded.";
    public static string AppOptOut => IsChinese ? "来源应用不允许加入历史。" : "Source app disallows clipboard history.";
    public static string AppSkip => IsChinese ? "来源应用要求跳过。" : "The source app requested a skip.";
    public static string AttachmentChanged => IsChinese ? "附件已变更，请重新选择。" : "Attachment changed. Select again.";
    public static string AttachmentGone => IsChinese ? "记录的附件已不可用。" : "The clip attachment is no longer available.";
    public static string BackupShortcut => IsChinese ? "备用组合" : "Backup shortcut";
    public static string BadClipboardFormat => IsChinese
        ? "无法识别剪贴板格式，已跳过记录。"
        : "Unrecognized clipboard format. Clip skipped.";
    public static string BadConversion => IsChinese ? "转换结果无效。" : "Invalid conversion result.";
    public static string BadDropFormats => IsChinese ? "拖入格式过多或无效。" : "Too many or invalid drop formats.";
    public static string BadFileList => IsChinese ? "无法读取文件列表。" : "Can't read the file list.";
    public static string BadPaths => IsChinese ? "文件列表不完整或超过大小限制。" : "Incomplete or oversized file list.";
    public static string Bell => IsChinese ? "风铃" : "Chime";
    public static string BinaryFile => IsChinese ? "文件含有二进制数据。" : "The file contains binary data.";
    public static string Bubble => IsChinese ? "气泡" : "Bubble";
    public static string BusyClipboard => IsChinese ? "剪贴板暂时被占用，请重试。" : "Clipboard busy. Try again.";
    public static string CannotCreateRich => IsChinese
        ? "无法创建图文剪贴板格式。"
        : "Can't prepare text and images for the clipboard.";
    public static string CannotIdentify => IsChinese ? "无法确认来源应用。" : "Can't identify the source app.";
    public static string CannotReadFormat => IsChinese ? "无法读取原格式。" : "Can't read the original format.";
    public static string CannotReadOriginal => IsChinese
        ? "无法读取原文件。按 Ctrl+Shift+O 可在资源管理器中定位。"
        : "Can't read the file. Press Ctrl+Shift+O to locate it.";
    public static string CannotShare => IsChinese
        ? "此系统不支持 Windows 共享。请复制或另存。"
        : "Windows Share is unavailable. Copy or save instead.";
    public static string CaptureStopped => IsChinese ? "记录已暂停" : "Recording paused";
    public static string ChangedImage => IsChinese ? "图片已变化或不可用，请重新选择。" : "Image changed or unavailable. Select again.";
    public static string ChangedOrMissing => IsChinese ? "选区已更改或无法读取。" : "The selection changed or is unavailable.";
    public static string ChangedReport => IsChinese ? "报告已更改，请重新导出。" : "The report changed. Export it again.";
    public static string ChangesHeader => IsChinese ? "\r\n\r\n最近状态变化\r\n" : "\r\n\r\nRecent status changes\r\n";
    public static string CheckComplete => IsChinese ? "检查完成" : "Check complete";
    public static string CheckFailed => IsChinese ? "检查失败" : "Check failed";
    public static string CheckPasteLength => IsChinese ? "请检查粘贴内容的长度。" : "Check the length of the pasted text.";
    public static string ChooseFolder => IsChinese ? "选择文件夹" : "Choose folder";
    public static string ClearCurrentMenu => IsChinese ? "清空当前剪贴板…" : "Clear system clipboard…";
    public static string ClipboardChanged => IsChinese ? "剪贴板已更新" : "Clipboard changed";
    public static string ClipboardImages => IsChinese ? "剪贴板图片" : "Clipboard images";
    public static string ClipboardTextError => IsChinese ? "无法读取剪贴板里的文字。" : "Can't read text from the clipboard.";
    public static string CombinedImagesLimit => IsChinese
        ? "合并图片超过 24 MiB 或 9,600 万像素，请分批复制。"
        : "Images exceed 24 MiB or 96 million pixels. Copy in batches.";
    public static string DemoOff => IsChinese ? "示例空间 · 停用" : "Sample workspace · Off";
    public static string DemoStartup => IsChinese
        ? "示例空间不会更改 Windows 启动项。"
        : "Samples leave Windows startup settings unchanged.";
    public static string DragChanged => IsChinese ? "待拖出的内容已更改。" : "The drag selection changed.";
    public static string DragTypes => IsChinese
        ? "请选择多条文字、多组文件或图片与 PDF。"
        : "Choose text clips, file groups or a selection of images and PDFs.";
    public static string Drop => IsChinese ? "水滴" : "Droplet";
    public static string DropKinds => IsChinese ? "请拖入文本、图片、文件或属性列表。" : "Drop text, images, files or a property list.";
    public static string DroppedTextLimit => IsChinese
        ? "拖入的文字超过 6,291,456 个 UTF-16 单元。"
        : "Dropped text exceeds 6,291,456 UTF-16 code units.";
    public static string DropPreviewLimit => IsChinese ? "拖入内容超过预览容量。" : "Dropped content exceeds preview capacity.";
    public static string EmptyFile => IsChinese ? "文件为空。" : "The file is empty.";
    public static string EmptyFileList => IsChinese ? "文件列表为空或未结束。" : "Empty or unterminated file list.";
    public static string Enabled => IsChinese ? "已开启" : "On";
    public static string ExcludedClipboard => IsChinese ? "来源应用已排除。" : "Clipboard source excluded.";
    public static string FailedClear => IsChinese ? "无法清空剪贴板，请稍后重试。" : "Can't clear the clipboard. Try again shortly.";
    public static string FailedRegister => IsChinese ? "系统注册失败" : "Registration failed";
    public static string Fallback => IsChinese ? " · 自动回退" : " · Fallback";
    public static string FileAt => IsChinese ? "第 {0} 个{1}。{2}" : "File {0} · {1}. {2}";
    public static string FileExcerpt => IsChinese ? "  ·  仅前 64 KiB" : "  ·  First 64 KiB only";
    public static string FileNotLocated => IsChinese
        ? "无法定位文件，可能已被移动或删除。"
        : "Can't locate the file. It may have been moved or deleted.";
    public static string FileNotOpened => IsChinese
        ? "未打开文件，按 Ctrl+Shift+O 可定位原文件。"
        : "File not opened. Press Ctrl+Shift+O to locate it.";
    public static string FilePreviewLimit => IsChinese ? "文件超过 {0} 预览上限。" : "File exceeds the {0} preview limit.";
    public static string FileRecordingOff => IsChinese ? "未开启文件记录。" : "File recording is off.";
    public static string FileUnreadable => IsChinese ? "文件无法读取。" : "Can't read this file.";
    public static string FirstFrame => IsChinese ? " 首帧" : " first frame";
    public static string FocusChanged => IsChinese ? "焦点已改变" : "Focus changed";
    public static string FolderCreationFailed => IsChinese ? "无法在所选位置创建文件夹。" : "Can't create a folder here.";
    public static string Glass => IsChinese ? "玻璃" : "Glass";
    public static string HalfSecond => IsChinese ? "0.5 秒" : "0.5 s";
    public static string HistoryBlocked => IsChinese
        ? "来源应用限制了剪贴板历史，无法查看。"
        : "The source restricts clipboard history. Inspection blocked.";
    public static string HistoryHotkey => IsChinese ? "历史快捷键" : "History shortcut";
    public static string HistoryOptOut => IsChinese ? "不允许加入剪贴板历史" : "Clipboard history disallowed";
    public static string ImageRecordingOff => IsChinese ? "未开启图片记录。" : "Image recording is off.";
    public static string ImageUnavailable => IsChinese ? "图片文件不可用" : "image file unavailable";
    public static string InputPartial => IsChinese ? "按键发送未完成" : "Incomplete keystroke sequence";
    public static string InputSent => IsChinese ? "按键已发送" : "Keystroke sent";
    public static string InstallerBusy => IsChinese
        ? "Windows 正在安装其他应用。请稍后重试。"
        : "Another installation is in progress. Try again later.";
    public static string InstallerStatus => IsChinese
        ? "暂时无法读取 Windows 安装状态。请稍后重新进入设置。"
        : "Can't check installation status. Reopen Settings later.";
    public static string InvalidData => IsChinese ? "内容过大或格式不受支持。" : "Content too large or format unsupported.";
    public static string InvalidFileSelection => IsChinese ? "选区包含无效的文件路径。" : "The selection contains an invalid path.";
    public static string InvalidImage => IsChinese
        ? "图片损坏、过大或与声明格式不符。"
        : "Damaged or oversized image, or format mismatch.";
    public static string InvalidOffset => IsChinese ? "文件列表偏移无效。" : "Invalid file list offset.";
    public static string InvalidPath => IsChinese
        ? "文件列表中包含无效的 Windows 路径。"
        : "The list contains an invalid Windows path.";
    public static string InvalidPdfSize => IsChinese ? "PDF 页面尺寸无效。" : "Invalid PDF page size.";
    public static string InvalidUrl => IsChinese ? "请检查网页地址。" : "Check the web address.";
    public static string LargeDrop => IsChinese ? "拖入的数据超过该格式的大小上限。" : "Dropped content exceeds this format's limit.";
    public static string LargePaths => IsChinese ? "文件路径合计超过 4 MiB。" : "File paths exceed 4 MiB in total.";
    public static string LastCapture => IsChinese ? "最近收录检查" : "Latest capture check";
    public static string LastPaste => IsChinese ? "最近外部回贴" : "Last external paste";
    public static string LaunchHelp => IsChinese
        ? "开启后，登录当前账户时在后台运行。"
        : "When enabled, Open Clipboard starts in the background at sign-in.";
    public static string LinkFailed => IsChinese ? "无法打开此链接。" : "Can't open this link.";
    public static string LocalImageLimit => IsChinese ? "请选择最多 64 张本机图片。" : "Choose up to 64 local images.";
    public static string LocalOnly => IsChinese
        ? "只支持本机文件，跳过网络、链接及云端占位文件。"
        : "Local files only. Network paths, links and cloud placeholders are skipped.";
    public static string LocateOriginal => IsChinese
        ? "未能打开原文件，请先在资源管理器中定位。"
        : "Can't open the file. Locate it in File Explorer first.";
    public static string ManualPaste => IsChinese ? "手动粘贴" : "Manual paste";
    public static string MissingImage => IsChinese ? "图片内容已不可用。" : "Image no longer available.";
    public static string MissingInstaller => IsChinese
        ? "安装源不可用。请用当前版本的 MSI 重新安装。"
        : "Source unavailable. Reinstall with the MSI for this version.";
    public static string MissingOriginal => IsChinese
        ? "找不到原文件，可能已被移动或删除。"
        : "Original file missing. It may have been moved or deleted.";
    public static string MissingShortcut => IsChinese
        ? "未找到启动快捷方式。请先关闭此项，再重新开启。"
        : "Startup shortcut missing. Turn this off and back on.";
    public static string MissingSnapshots => IsChinese
        ? "部分文件没有图片快照，请重新选择。"
        : "Some files have no snapshot. Select again.";
    public static string Monitor => IsChinese ? "剪贴板监视" : "Clipboard monitoring";
    public static string MovedFile => IsChinese ? "文件位置已变更，请重新选择。" : "Location changed. Select again.";
    public static string MultiPageTiff => IsChinese
        ? "第 {0} 个文件是多页 TIFF，请先在预览中选择并复制当前页。"
        : "File {0} is a multipage TIFF. Preview it and copy the current page first.";
    public static string NeverTried => IsChinese ? "尚未尝试" : "Not attempted";
    public static string NoAttachments => IsChinese ? "没有可以分享的附件。" : "No shareable attachments.";
    public static string NoDownload => IsChinese
        ? "网页预览不下载文件，请在浏览器中打开。"
        : "Downloads are disabled in preview. Open in a browser.";
    public static string NoEdge => IsChinese ? "找不到 Microsoft Edge。" : "Microsoft Edge was not found.";
    public static string NoFiles => IsChinese ? "未开启文件记录" : "File recording off";
    public static string NoFolders => IsChinese ? "不支持文件夹，请选择单个文件。" : "Choose a single file. Folders are unsupported.";
    public static string NoFormatBytes => IsChinese ? "这个格式没有可读取的字节。" : "This format has no readable bytes.";
    public static string NoFormats => IsChinese ? "没有可读取的格式。" : "No readable formats.";
    public static string NoImages => IsChinese ? "未开启图片记录" : "Image recording off";
    public static string NoInstaller => IsChinese
        ? "无法打开 Windows Installer。请稍后重试。"
        : "Can't open Windows Installer. Try again later.";
    public static string NoStatusChanges => IsChinese ? "本次运行尚无状态变化" : "No changes in this session";
    public static string NotConnected => IsChinese ? "未连接" : "Disconnected";
    public static string NoTextToInsert => IsChinese ? "剪贴板里没有可插入的文字。" : "No text to insert from the clipboard.";
    public static string Notifications => IsChinese ? "系统通知" : "System events";
    public static string NotificationsOnly => IsChinese ? "仅系统通知" : "Events only";
    public static string NotMemory => IsChinese
        ? "系统对象不能按字节读取。位图请改选 CF_DIB 或 PNG。"
        : "System objects cannot be read as bytes. Choose CF_DIB or PNG for bitmaps.";
    public static string NotProvided => IsChinese
        ? "来源应用还未提供这个格式，请稍后重试。"
        : "Source app hasn't supplied this format yet. Try again later.";
    public static string NotRegistered => IsChinese ? "未注册" : "Not registered";
    public static string OffSuggestion => IsChinese ? "关闭 · 有恢复建议" : "Off · Suggestion available";
    public static string OneSecond => IsChinese ? "1 秒" : "1 s";
    public static string OnlyImages => IsChinese
        ? "请在选区中仅保留要保存的图片，最多 10,000 张。"
        : "Select only images to save, up to 10,000.";
    public static string OwnClipboard => IsChinese ? "由本应用写入" : "Written by Open Clipboard";
    public static string PageFailed => IsChinese
        ? "未能加载网页，请检查网络或在浏览器中打开。"
        : "Can't load the page. Check your connection or open in a browser.";
    public static string Pair => IsChinese ? "双音" : "Two tones";
    public static string PathDisplayOnly => IsChinese ? "此文件只显示路径。" : "Only the path is shown for this file.";
    public static string PathEncoding => IsChinese ? "无法识别文件路径编码。" : "Unknown file path encoding.";
    public static string Pause => IsChinese ? "暂停记录" : "Pause";
    public static string PausedSuffix => IsChinese ? " · 已暂停" : " · Paused";
    public static string PdfPreviewLimit => IsChinese ? "PDF 超过 16 MiB 预览上限。" : "PDF exceeds the 16 MiB preview limit.";
    public static string Pluck => IsChinese ? "拨弦" : "Pluck";
    public static string PollAdaptive => IsChinese ? "自适应 · 0.2 / 0.4 秒" : "Adaptive · 0.2 / 0.4 s";
    public static string Polling => IsChinese ? "定时检查" : "Periodic checks";
    public static string PollingOnly => IsChinese ? "仅定时检查" : "Periodic only";
    public static string PortableStartup => IsChinese
        ? "免安装版不会添加启动项。安装 MSI 后可开启。"
        : "Install the MSI to enable startup. Portable copies skip this setting.";
    public static string PrivateMarker => IsChinese
        ? "来源应用设置了隐私标记，无法查看。"
        : "The source marked this content private. Inspection blocked.";
    public static string PrivateMatch => IsChinese
        ? "当前内容命中排除规则，无法查看。"
        : "An exclusion rule matched. Inspection blocked.";
    public static string PrivateSource => IsChinese
        ? "来源应用带有隐私限制，无法查看。"
        : "Source app privacy restrictions prevent inspection.";
    public static string PrivateTimeout => IsChinese
        ? "隐私规则匹配超时，已停止查看。"
        : "Privacy check timed out. Inspection stopped.";
    public static string ReadingStartup => IsChinese ? "正在读取 Windows 启动设置…" : "Checking Windows startup settings…";
    public static string ReadOnly => IsChinese ? "只读。" : "Read-only.";
    public static string ReadPdfError => IsChinese ? "无法读取 PDF" : "Can't read PDF";
    public static string ReadTextError => IsChinese ? "无法读取文本" : "Can't read text";
    public static string RedirectStopped => IsChinese ? "已停止跳转，请在浏览器中打开。" : "Redirect stopped. Open in a browser.";
    public static string Registered => IsChinese ? "已注册" : "Registered";
    public static string RegisteredPrompt => IsChinese ? "已注册 · 由系统提示" : "Registered · Windows prompt";
    public static string RejectedDrop => IsChinese
        ? "不支持的拖放内容，或来源应用要求跳过。"
        : "Unsupported drop or skipped at the source app's request.";
    public static string ReportFile => IsChinese ? "Open Clipboard - 诊断报告.txt" : "Open Clipboard - Diagnostics.txt";
    public static string ReportTitle => IsChinese ? "Open Clipboard · 本机诊断报告" : "Open Clipboard · Local diagnostics";
    public static string ReselectClipboard => IsChinese ? "剪贴板刚刚更新，请重新选择。" : "Clipboard changed. Select again.";
    public static string ReselectFormat => IsChinese ? "请重新选择格式。" : "Select the format again.";
    public static string RestartMenu => IsChinese ? "查看意外退出恢复建议…" : "Review crash recovery options…";
    public static string RestartStatus => IsChinese ? "意外退出恢复" : "Crash recovery";
    public static string RevealFirst => IsChinese ? "此类型请先在资源管理器中定位。" : "Locate this file type in File Explorer first.";
    public static string SaveClipboardNow => IsChinese ? "保存当前剪贴板" : "Save current clipboard";
    public static string SaveImageMenu => IsChinese ? "保存图片…" : "Save image…";
    public static string SavePdfMenu => IsChinese ? "保存 PDF…" : "Save PDF…";
    public static string SaveTextMenu => IsChinese ? "保存文本…" : "Save text…";
    public static string SaveVectorMenu => IsChinese ? "保存 SVG 或 PNG…" : "Save SVG or PNG…";
    public static string SelectFormat => IsChinese ? "请选择当前记录的格式。" : "Choose a format for this clip.";
    public static string SharedClipLink => IsChinese ? "Open Clipboard · 本机条目链接" : "Open Clipboard · Local clip link";
    public static string ShareLimit => IsChinese ? "一次最多分享 {0} 个文件，请分批分享。" : "Share up to {0} files at a time.";
    public static string ShareMissing => IsChinese
        ? "所选文件已移走或删除，分享已取消。"
        : "A selected file moved or was deleted. Sharing canceled.";
    public static string ShareSelection => IsChinese ? "Open Clipboard · {0} 条记录" : "Open Clipboard · Clips ({0})";
    public static string ShareSizeLimit => IsChinese
        ? "生成的分享附件合计最多 32 MiB，请分批分享。"
        : "Shared attachments can total up to 32 MiB. Share in batches.";
    public static string ShareTimeout => IsChinese
        ? "Windows 共享没有响应，请复制或另存。"
        : "Windows Share didn't respond. Copy or save instead.";
    public static string ShareTypes => IsChinese
        ? "请选择文字和链接，或选择文件、图片与 PDF。"
        : "Choose text and links, or a selection of files, images and PDFs.";
    public static string SimpleSvgOnly => IsChinese
        ? "仅支持 512 KiB 以内的简单静态 SVG。"
        : "Only simple static SVG up to 512 KiB is supported.";
    public static string SingleFrameOnly => IsChinese
        ? "仅支持 16 MiB、1,600 万像素以内的单帧本机图片。"
        : "Use single-frame local images up to 16 MiB and 16 million pixels.";
    public static string SkippedText => IsChinese ? "文本过长或格式无效，已跳过记录。" : "Skipped oversized or invalid text.";
    public static string SnapshotTypePrefix => IsChinese ? "请将快照另存为 " : "Save the snapshot as a ";
    public static string SnapshotTypeSuffix => IsChinese ? " 图片。" : " image.";
    public static string SnapshotUnavailable => IsChinese ? "图片快照不可用" : "image snapshot unavailable";
    public static string Soft => IsChinese ? "轻触" : "Tap";
    public static string SomeImagesChanged => IsChinese ? "选中的图片已变化，请重新选择。" : "Selected images changed. Select again.";
    public static string SourceFormatError => IsChinese ? "无法读取来源格式。" : "Can't read the source format.";
    public static string SourceOptOut => IsChinese ? "来源应用要求跳过" : "Source app requested a skip";
    public static string StartupAdded => IsChinese
        ? "已添加到启动文件夹。可在 Windows 的启动应用中管理。"
        : "Added to the Startup folder. Manage it in Windows Startup Apps.";
    public static string StartupExists => IsChinese
        ? "启动文件夹已有同名快捷方式，已保留原文件。"
        : "Kept the existing Startup shortcut with the same name.";
    public static string StartupFailedCode => IsChinese
        ? "未能更改启动项。请稍后重试（{0}）。"
        : "Couldn't change startup settings. Try again later ({0}).";
    public static string TargetChanged => IsChinese ? "目标或剪贴板已变化" : "Target or clipboard changed";
    public static string TargetTimeout => IsChinese ? "等待目标超时" : "Timed out waiting for the target";
    public static string TemporaryFolderError => IsChinese
        ? "无法清理临时文件夹，请检查所选位置中的 {0}。"
        : "Can't clean up the temporary folder. Check the selected location for {0}.";
    public static string TemporaryWebError => IsChinese ? "无法创建临时预览。" : "Can't create a temporary preview.";
    public static string TenthSecond => IsChinese ? "0.1 秒" : "0.1 s";
    public static string TextEncodings => IsChinese
        ? "仅支持 UTF-8 或带字节序标记的 UTF-16。"
        : "Use UTF-8 or UTF-16 with a byte order mark.";
    public static string ThisRunOnly => IsChinese ? "仅本次运行开启" : "On for this session only";
    public static string TiffPages => IsChinese ? "TIFF  ·  {0} 页" : "TIFF  ·  Pages {0}";
    public static string TooManyFiles => IsChinese ? "文件超过 10,000 项。" : "More than 10,000 files.";
    public static string TooManyFolders => IsChinese
        ? "同名文件夹过多，请选择其他位置。"
        : "Too many folders with similar names. Choose another location.";
    public static string TooManyFormats => IsChinese ? "剪贴板格式过多，已跳过记录。" : "Too many formats. Clip skipped.";
    public static string UnknownClipboard => IsChinese ? "无法确认剪贴板来源。" : "Can't identify the clipboard source.";
    public static string UnknownHistoryFormat => IsChinese ? "不支持这个历史格式。" : "Unsupported history format.";
    public static string UnknownPdf => IsChinese ? "无法识别 PDF 文件。" : "Unrecognized PDF.";
    public static string UnknownSource => IsChinese ? "无法确认来源应用" : "Can't identify source app";
    public static string UnreadableDrop => IsChinese ? "拖入格式无法读取。" : "Can't read this dropped format.";
    public static string UnsupportedFormat => IsChinese ? "不支持该格式。" : "Unsupported format.";
    public static string UseFileType => IsChinese ? "请另存为 {0} 文件。" : "Save as a {0} file.";
    public static string WebInterrupted => IsChinese ? "网页加载中断，请重试。" : "Page load interrupted. Try again.";
    public static string WebPreview => IsChinese ? "网页预览" : "Web preview";
    public static string WebProfileUnavailable => IsChinese ? "无法使用专用预览目录。" : "Can't access the preview folder.";
    public static string Wood => IsChinese ? "木鱼" : "Woodblock";
    public static string WorkingSet => IsChinese ? "工作集内存" : "Working set";
}
