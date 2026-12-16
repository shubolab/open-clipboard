namespace OpenClipboard;

public static partial class Words
{
    public static string AccessDenied => IsChinese ? "没有权限读取此文件" : "No permission to read this file";
    public static string BackToUrl => IsChinese ? "关闭网页并返回原网址  F4" : "Close page and return to URL  F4";
    public static string BatchPreviewHelp => IsChinese
        ? "开启后可随翻页预览本组本机文件"
        : "Enable previews to browse the local files in this group";
    public static string BrowseImages => IsChinese ? "可用 ← → 查看其他图片" : "← → to view other images";
    public static string CannotShowFile => IsChinese ? "无法显示此文件的内容" : "Can't display this file";
    internal static string CharacterCount(int n) => IsChinese ? $"{n:N0} 字符" : n == 1 ? "1 char" : $"{n:N0} chars";
    public static string ChooseFileToOpen => IsChinese ? "选择文件打开…" : "Choose file to open…";
    public static string ChooseLink => IsChinese ? "选择链接" : "Choose link";
    public static string CopiedChars => IsChinese ? "已复制 {0:N0} 字符" : "Characters copied · {0:N0}";
    public static string CopiedPage => IsChinese ? "已复制第 {0} 页图片" : "Copied page {0} as an image";
    public static string CopyGroup => IsChinese ? "整组复制" : "Copy group";
    public static string CopyPdf => IsChinese ? "复制整份 PDF" : "Copy entire PDF";
    public static string CtrlEnterSave => IsChinese ? "   ·   Ctrl + Enter 保存" : "   ·   Ctrl + Enter to save";
    public static string CurrentPageSuffix => IsChinese ? " 当前页" : " page";
    public static string DragOutTip => IsChinese
        ? "\n拖动到想要的位置，松开后打开独立预览  Ctrl+Shift+P"
        : "\nDrag and release to open a separate preview  Ctrl+Shift+P";
    public static string EditImageTip => IsChinese ? "标记图片  Ctrl+E" : "Annotate image  Ctrl+E";
    public static string EditsPlain => IsChinese ? "修改后将保存为纯文本" : "Changes will be saved as plain text";
    public static string ExternalOpen => IsChinese ? "外部打开" : "Open externally";
    public static string FileBusy => IsChinese ? "无法读取文件，请检查是否被占用" : "Can't read file. Check whether it is in use.";
    public static string FilterByPath => IsChinese ? "筛选文件名或目录" : "Filter filenames or folders";
    public static string FilterByUrl => IsChinese ? "筛选标题、说明或网址" : "Filter titles, descriptions or URLs";
    public static string FilteredTargets => IsChinese ? "{0:N0} / {1:N0} 项" : "{0:N0} / {1:N0}";
    public static string FilteringItems => IsChinese ? "筛选中…" : "Filtering…";
    public static string FindInLinks => IsChinese ? "在标题、说明和网址中查找" : "Find in titles, descriptions or URLs";
    public static string FindInPaths => IsChinese ? "在路径中查找" : "Find in paths";
    public static string FirstItem => IsChinese ? "第一项" : "First item";
    public static string GroupFiles => IsChinese ? "组内文件" : "Files in group";
    public static string ImagePrefix => IsChinese ? "原图  ·  " : "Original  ·  ";
    public static string LastItem => IsChinese ? "最后一项" : "Last item";
    public static string LinksInGroup => IsChinese ? "组内链接" : "Links in group";
    public static string LinkTitleHelp => IsChinese
        ? "确认后保存到历史，原网址不变。"
        : "Save to history without changing the original URL.";
    public static string LoadGroupHelp => IsChinese
        ? "按需读取本机文件，组内翻页也会预览  F4"
        : "Read local files on demand as you browse the group  F4";
    public static string Loading => IsChinese ? "正在加载…" : "Loading…";
    public static string LoadingFile => IsChinese ? "正在读取本机文件…" : "Loading local file…";
    public static string LoadingOriginal => IsChinese ? "正在读取原图…" : "Loading original…";
    public static string LoadingSnapshot => IsChinese ? "正在读取图片快照…" : "Loading snapshot…";
    public static string LoadOriginal => IsChinese ? "读取原图  F4" : "Load original  F4";
    public static string LoadTimeout => IsChinese
        ? "加载超时，请稍后重试或在浏览器中打开。"
        : "Loading timed out. Retry later or open in a browser.";
    public static string LoadVisitsSite => IsChinese ? "加载后访问网站" : "Loading contacts the site";
    public static string LocateFile => IsChinese ? "定位文件…" : "Locate file…";
    public static string MissingFile => IsChinese ? "未找到原文件，仍可复制路径" : "Original missing. You can still copy the path.";
    public static string MissingSnapshotPrefix => IsChinese ? "快照 · 原图缺失  ·  " : "Snapshot · Original missing  ·  ";
    public static string MutePage => IsChinese ? "将网页静音" : "Mute page";
    public static string NameFromLink => IsChinese ? "用网页标题命名  Ctrl+T\n" : "Use page title  Ctrl+T\n";
    public static string NeedTitle => IsChinese ? "请填写标题，或按 Esc 取消。" : "Enter a title or press Esc to cancel.";
    public static string NextItem => IsChinese ? "下一项  →" : "Next item  →";
    public static string NextPagePrefix => IsChinese ? "下一页 " : "Next page · ";
    public static string NoMatch => IsChinese ? "无匹配" : "No match";
    public static string NoPreview => IsChinese ? "预览不可用" : "Preview unavailable";
    public static string NotLoaded => IsChinese ? "未加载" : "Not loaded";
    public static string NthImage => IsChinese ? "第 {0:N0} 张  ·  {1}" : "Image {0:N0}  ·  {1}";
    public static string OpenBrowserMenu => IsChinese ? "浏览器打开…" : "Open in browser…";
    public static string OpenCurrentLinkTip => IsChinese
        ? "在浏览器中打开当前链接  Ctrl+O"
        : "Open current link in browser  Ctrl+O";
    public static string OpenFile => IsChinese ? "打开文件" : "Open file";
    public static string OpenLink => IsChinese ? "打开链接" : "Open link";
    public static string OpenOriginal => IsChinese ? "打开原件" : "Open file";
    public static string OpenOriginalTip => IsChinese
        ? "用默认应用打开当前原文件  Ctrl+O"
        : "Open current file in its default app  Ctrl+O";
    public static string OpenWith => IsChinese ? "使用 {0} 打开" : "Open with {0}";
    public static string OriginalPrefix => IsChinese ? "原文  " : "Original  ";
    public static string OverLimit => IsChinese ? "超出上限" : "Over the limit";
    public static string PageCopied => IsChinese ? "第 {0} 页已复制为图片" : "Page {0} copied as an image";
    public static string PageKeys => IsChinese ? "PgUp / PgDn 翻页  ·  " : "PgUp / PgDn to turn pages  ·  ";
    public static string Paste => IsChinese ? "粘贴" : "Paste";
    public static string PathOnly => IsChinese ? "仅记录路径" : "Path only";
    public static string PreviewFile => IsChinese ? "预览内容  F4" : "Preview  F4";
    public static string PreviewPrefix => IsChinese ? "独立预览 " : "Preview ";
    public static string PreviewUnavailable => IsChinese ? " 预览暂不可用。" : " preview unavailable.";
    public static string PreviousItem => IsChinese ? "上一项  ←" : "Previous item  ←";
    public static string PreviousPagePrefix => IsChinese ? "上一页 " : "Previous page · ";
    public static string ReadImageFailed => IsChinese ? "无法读取这张图片，请重新选择。" : "Can't read this image. Select again.";
    public static string Reading => IsChinese ? "读取中" : "Reading";
    public static string ReadingPdf => IsChinese ? "正在读取 PDF…" : "Loading PDF…";
    public static string Reference => IsChinese ? "文件引用" : "File reference";
    public static string RegularFileOnly => IsChinese ? "只预览普通本机文件" : "Only regular local files can be previewed";
    public static string RenderingPage => IsChinese ? "正在渲染第 {0} 页…" : "Rendering page {0}…";
    public static string Replaced => IsChinese ? "已替换 {0:N0} 处" : "Replacements · {0:N0}";
    public static string ReplaceHint => IsChinese ? "查找及替换区分大小写" : "Find and replace is case sensitive";
    public static string ReplaceTip => IsChinese ? "查找与替换  Ctrl+H" : "Find and replace  Ctrl+H";
    public static string ReplaceTitlePrefix => IsChinese ? "将替换当前标题" : "Replaces the current title ";
    public static string SectionPosition => IsChinese ? "第 {0} / {1} 段" : "Section {0} / {1}";
    public static string ItemPosition => IsChinese ? "第 {0} / {1} 项" : "Item {0} / {1}";
    public static string RevealCurrentTip => IsChinese
        ? "在资源管理器中定位当前文件  Ctrl+O"
        : "Show current file in File Explorer  Ctrl+O";
    public static string SavedTitleOk => IsChinese ? "标题已保存" : "Title saved";
    public static string SavePdfTip => IsChinese ? "保存原始 PDF  Ctrl+S" : "Save original PDF  Ctrl+S";
    public static string SaveSnapshotAs => IsChinese ? "另存快照" : "Save snapshot";
    public static string SaveSnapshotTip => IsChinese
        ? "按原格式保存这张快照  F6"
        : "Save this snapshot in the original format  F6";
    public static string SelectGroupFile => IsChinese ? "选择组内文件" : "Choose a file in this group";
    public static string SelectGroupUrl => IsChinese ? "选择组内链接" : "Choose a link in this group";
    public static string SelectImageKeys => IsChinese ? "{0}  ·  {1}  ·  ← → 选图" : "{0}  ·  {1}  ·  ← → Select";
    public static string ShowPlain => IsChinese ? "显示纯文本" : "Plain text";
    public static string ShowPlainHelp => IsChinese ? "切换为纯文本视图，不会修改记录" : "View plain text without changing the clip";
    public static string ShowStyledHelp => IsChinese ? "离线预览常见文字样式" : "Preview common text styles offline";
    public static string ShowUrl => IsChinese ? "显示网址" : "Show URL";
    public static string Snapshot => IsChinese ? "查看快照" : "View snapshot";
    public static string SnapshotHint => IsChinese
        ? "可查看复制时的图片，或按 F4 读取原文件"
        : "View the saved image or press F4 to read the original file";
    public static string SnapshotPrefix => IsChinese ? "快照  ·  " : "Snapshot  ·  ";
    public static string SnapshotSaved => IsChinese ? "已保留快照" : "Snapshot saved";
    public static string StopGroupRead => IsChinese ? "停止读取本组文件  F4" : "Stop reading files in this group  F4";
    public static string StopPreview => IsChinese ? "停止预览" : "Stop preview";
    public static string TemporarySession => IsChinese ? "临时会话" : "Temporary session";
    public static string TiffMismatch => IsChinese ? "TIFF 页数不匹配。" : "TIFF page count mismatch.";
    public static string TotalTargets => IsChinese ? "共 {0:N0} 项" : "{0:N0} total";
    public static string Unread => IsChinese ? "  ·  未读取" : "  ·  Not read";
    public static string UnsupportedPreview => IsChinese ? "此类型暂不提供内容预览" : "This file type has no content preview";
    public static string UseDefaultBrowser => IsChinese ? "使用默认浏览器打开" : "Open in default browser";
    public static string UseEdge => IsChinese ? "使用 Microsoft Edge 打开" : "Open in Microsoft Edge";
    public static string View => IsChinese ? "查看" : "View";
    public static string ViewSnapshotTip => IsChinese
        ? "仅查看保存的图片，不读取原文件  F6"
        : "Show saved image without reading the original file  F6";
    public static string WebDisconnected => IsChinese ? "网页连接已断开，请重试。" : "Web session disconnected. Retry.";
    public static string WebViewMissing => IsChinese
        ? "无法启动网页预览。请检查 Microsoft Edge WebView2 运行时，或在浏览器中打开。"
        : "Preview unavailable. Check the Microsoft Edge WebView2 Runtime or open in a browser.";
}
