namespace OpenClipboard;

public static partial class Words
{
    public static string Annotate => IsChinese ? "标记图片" : "Annotate image";
    public static string AnnotateTip => IsChinese ? "标记当前图片  Enter" : "Annotate this image  Enter";
    public static string Annotation => IsChinese ? "标注文字" : "Label";
    public static string AvailableFormats => IsChinese ? "可用格式" : "Available formats";
    public static string BoldTip => IsChinese ? "粗体  Ctrl+B" : "Bold  Ctrl+B";
    public static string CancelSelectionTip => IsChinese ? "取消选择  Esc" : "Cancel selection  Esc";
    public static string CancelTip => IsChinese ? "取消  Esc" : "Cancel  Esc";
    public static string CaseSensitiveHelp => IsChinese
        ? "区分大小写，可按 Ctrl+Z 撤销"
        : "Case sensitive. Press Ctrl+Z to undo.";
    public static string CheckingFile => IsChinese ? "正在检查文件…" : "Checking file…";
    public static string ChooseBrowser => IsChinese ? "选择浏览器" : "Choose browser";
    public static string ChooseMarkup => IsChinese ? "选择要标记的图片" : "Select an image to annotate";
    public static string ClearFilter => IsChinese ? "清空筛选" : "Clear filter";
    public static string Clipboard => IsChinese ? "系统剪贴板" : "System clipboard";
    public static string ClipTitle => IsChinese ? "记录标题" : "Clip title";
    public static string CloseTip => IsChinese ? "关闭  Esc" : "Close  Esc";
    public static string CopyHex => IsChinese ? "复制 HEX" : "Copy HEX";
    public static string CopyOriginalTip => IsChinese ? "按原格式复制整条记录" : "Copy entire clip in its original format";
    public static string CopyPageImage => IsChinese ? "复制当前页图片" : "Copy page as image";
    public static string CopyPreview => IsChinese ? "复制预览" : "Copy preview";
    public static string CopyPreviewTip => IsChinese ? "复制当前预览  Ctrl+C" : "Copy current preview  Ctrl+C";
    public static string CopyRgb => IsChinese ? "复制 RGB" : "Copy RGB";
    public static string CopyRgba => IsChinese ? "复制 RGBA" : "Copy RGBA";
    public static string OpacityPercent => IsChinese ? "不透明度 {0:0.#}%" : "Opacity {0:0.#}%";
    public static string CopyWhole => IsChinese ? "复制整条记录" : "Copy entire clip";
    public static string DataFormats => IsChinese ? "数据格式" : "Data formats";
    public static string DetachedPreview => IsChinese ? "独立预览" : "Separate preview";
    public static string DetachedTitle => IsChinese ? "独立预览 · Open Clipboard" : "Preview · Open Clipboard";
    public static string DiscardWarning => IsChinese
        ? "关闭后，未保存的更改将丢失。"
        : "Unsaved changes will be lost when you close the window.";
    public static string DontSave => IsChinese ? "不保存" : "Don't save";
    public static string DragPreview => IsChinese ? "拖出独立预览" : "Drag out to open a separate preview";
    public static string DragToInspect => IsChinese ? "拖入文本、图片或文件" : "Drag text, images or files here";
    public static string DropToInspect => IsChinese ? "松开以查看拖入内容的格式" : "Drop to inspect formats";
    public static string Edit => IsChinese ? "编辑" : "Edit";
    public static string EditContent => IsChinese ? "编辑内容" : "Edit content";
    public static string EditorPlaceholder => IsChinese ? "在这里输入或粘贴内容…" : "Type or paste here…";
    public static string EndFindTip => IsChinese ? "结束查找  Esc" : "Close search  Esc";
    public static string EnterAnnotation => IsChinese ? "输入标注文字" : "Enter label text";
    public static string EnterContent => IsChinese ? "在这里输入内容…" : "Type here…";
    public static string ExportRaw => IsChinese ? "导出原始数据…" : "Export raw data…";
    public static string FilterGroup => IsChinese ? "在组内筛选" : "Filter this group";
    public static string FindCase => IsChinese ? "查找（区分大小写）" : "Find (case sensitive)";
    public static string FindInClip => IsChinese ? "在内容中查找" : "Find in clip";
    public static string FindInClipTip => IsChinese ? "在内容中查找  Ctrl+F" : "Find in clip  Ctrl+F";
    public static string FindText => IsChinese ? "查找内容" : "Find text";
    public static string FindTip => IsChinese ? "查找  Ctrl+F" : "Find  Ctrl+F";
    public static string FirstPageTip => IsChinese ? "第一页  Ctrl+Home" : "First page  Ctrl+Home";
    public static string FirstPart => IsChinese ? "第一段" : "First section";
    public static string Fit => IsChinese ? "适应窗口" : "Fit";
    public static string FitTip => IsChinese ? "适应窗口  Ctrl+0" : "Fit to window  Ctrl+0";
    public static string FontFamily => IsChinese ? "选择字体" : "Choose font";
    public static string FontSizeTip => IsChinese ? "字号  Ctrl + 加号或减号" : "Font size  Ctrl + plus or minus";
    public static string FormatContent => IsChinese ? "格式内容" : "Format contents";
    public static string FormatId => IsChinese ? "格式编号" : "Format ID";
    public static string FormatInfo => IsChinese ? "格式信息" : "Format info";
    public static string FormatName => IsChinese ? "格式名称" : "Format name";
    public static string FormatOrder => IsChinese ? "格式顺序" : "Order";
    public static string GroupLinksTip => IsChinese
        ? "整组链接，选择后查看网址，Ctrl + O 选择要打开的链接"
        : "Select a link to view its address. Press Ctrl + O to choose a link to open.";
    public static string HexBytes => IsChinese ? "# 字节" : "# Bytes";
    public static string HexTip => IsChinese ? "十六进制  Ctrl+H" : "Hexadecimal  Ctrl+H";
    public static string HighlightColor => IsChinese ? "高亮颜色" : "Highlight color";
    public static string ImportExclusions => IsChinese ? "导入排除规则" : "Import exclusion rules";
    public static string Inspector => IsChinese ? "剪贴板查看器" : "Clipboard inspector";
    public static string InspectorPrivacy => IsChinese
        ? "只用于检查，不会写入历史或系统剪贴板"
        : "Inspect only. History and clipboard stay unchanged.";
    public static string InspectorTitle => IsChinese
        ? "剪贴板查看器 · Open Clipboard"
        : "Clipboard inspector · Open Clipboard";
    public static string ItalicTip => IsChinese ? "斜体  Ctrl+I" : "Italic  Ctrl+I";
    public static string LargerFont => IsChinese ? "增大显示字号" : "Increase display font size";
    public static string LastPageTip => IsChinese ? "最后一页  Ctrl+End" : "Last page  Ctrl+End";
    public static string LastPart => IsChinese ? "最后一段" : "Last section";
    public static string LoadPage => IsChinese ? "加载网页" : "Load page";
    public static string LoadPageTip => IsChinese ? "用临时会话加载网页  F4" : "Open in a temporary session  F4";
    public static string LocalFileContent => IsChinese ? "本机文件内容" : "Local file contents";
    public static string LocalImage => IsChinese ? "本机图片预览" : "Local image preview";
    public static string MarkupTitle => IsChinese ? "标记图片 · Open Clipboard" : "Annotate image · Open Clipboard";
    public static string NextF3 => IsChinese ? "下一处  F3" : "Next match  F3";
    public static string NextFileTip => IsChinese ? "下一个文件  →" : "Next file  →";
    public static string NextImageTip => IsChinese ? "下一张  →" : "Next image  →";
    public static string NextMatchTip => IsChinese ? "下一处  Enter" : "Next match  Enter";
    public static string NextPageTip => IsChinese ? "下一页  PgDn" : "Next page  PgDn";
    public static string NextPartTip => IsChinese ? "下一段  →" : "Next section  →";
    public static string NextPdf => IsChinese ? "下一页 PDF" : "Next PDF page";
    public static string NoResult => IsChinese ? "没有匹配项" : "No matches";
    public static string OpenBrowser => IsChinese ? "浏览器打开" : "Open link";
    public static string OpenBrowserTip => IsChinese ? "在默认浏览器中打开  Ctrl+O" : "Open in default browser  Ctrl+O";
    public static string OpenInBrowser => IsChinese ? "在浏览器中打开" : "Open in browser";
    public static string OriginalContent => IsChinese ? "原始内容" : "Original content";
    public static string OriginalTip => IsChinese ? "原始尺寸  Ctrl+1" : "Actual size  Ctrl+1";
    public static string PageTitleTip => IsChinese ? "用网页标题命名  Ctrl+T" : "Use page title  Ctrl+T";
    public static string PdfPage => IsChinese ? "PDF 当前页" : "Current PDF page";
    public static string Preview => IsChinese ? "预览" : "Preview";
    public static string PreviousF3 => IsChinese ? "上一处  Shift+F3" : "Previous match  Shift+F3";
    public static string PreviousFileTip => IsChinese ? "上一个文件  ←" : "Previous file  ←";
    public static string PreviousImageTip => IsChinese ? "上一张  ←" : "Previous image  ←";
    public static string PreviousMatchTip => IsChinese ? "上一处  Shift+Enter" : "Previous match  Shift+Enter";
    public static string PreviousPageTip => IsChinese ? "上一页  PgUp" : "Previous page  PgUp";
    public static string PreviousPartTip => IsChinese ? "上一段  ←" : "Previous section  ←";
    public static string PreviousPdf => IsChinese ? "上一页 PDF" : "Previous PDF page";
    public static string QuickLook => IsChinese ? "快速查看" : "Quick look";
    public static string ReadingImage => IsChinese ? "正在读取图片…" : "Loading image…";
    public static string RedoTip => IsChinese ? "重做  Ctrl+Y" : "Redo  Ctrl+Y";
    public static string RefreshClipboard => IsChinese ? "刷新系统剪贴板" : "Refresh from clipboard";
    public static string RefreshClipboardTip => IsChinese ? "刷新系统剪贴板  F5" : "Refresh from clipboard  F5";
    public static string Reload => IsChinese ? "重新读取" : "Reload";
    public static string ReloadLocalTip => IsChinese ? "重新读取本机文件  F5" : "Reload local file  F5";
    public static string RenderAgain => IsChinese ? "重新渲染" : "Render again";
    public static string Replace => IsChinese ? "替换" : "Replace";
    public static string ReplaceAll => IsChinese ? "全部替换" : "Replace all";
    public static string ReplaceNextTip => IsChinese ? "替换当前匹配并查找下一处" : "Replace this match and find the next one";
    public static string ReplaceWith => IsChinese ? "替换为" : "Replace with";
    public static string Reset => IsChinese ? "还原" : "Reset";
    public static string ResetImageTip => IsChinese ? "还原为打开时的图片" : "Restore the image as it was when opened";
    public static string ResetZoomTip => IsChinese ? "恢复显示大小  Ctrl+0" : "Reset zoom  Ctrl+0";
    public static string RevealFileTip => IsChinese
        ? "在资源管理器中定位原文件  Ctrl+Shift+O"
        : "Show original in File Explorer  Ctrl+Shift+O";
    public static string ReviewRules => IsChinese ? "查看规则" : "Review rules";
    public static string Save => IsChinese ? "保存" : "Save";
    public static string SaveAsNew => IsChinese ? "另存为新记录" : "Save as new clip";
    public static string SaveAsTip => IsChinese ? "另存为  Ctrl+S" : "Save as  Ctrl+S";
    public static string SaveCloseTip => IsChinese ? "保存并关闭  Ctrl+S" : "Save and close  Ctrl+S";
    public static string SaveDraft => IsChinese ? "要保存这份草稿吗？" : "Save this draft?";
    public static string SaveTitle => IsChinese ? "保存标题" : "Save title";
    public static string SaveTitleTip => IsChinese ? "保存标题  Enter" : "Save title  Enter";
    public static string SaveToClipTip => IsChinese ? "保存到当前历史记录  Ctrl+S" : "Save to this clip  Ctrl+S";
    public static string ShareWhole => IsChinese ? "共享整条记录" : "Share entire clip";
    public static string ShareWholeTip => IsChinese ? "共享整条记录  Alt+K" : "Share entire clip  Alt+K";
    public static string ShowFormatting => IsChinese ? "显示格式" : "Show formatting";
    public static string Size => IsChinese ? "数据大小" : "Data size";
    public static string SmallerFont => IsChinese ? "缩小显示字号" : "Decrease display font size";
    public static string Source => IsChinese ? "来源" : "Source";
    public static string Strike => IsChinese ? "删除线" : "Strikethrough";
    public static string StyledPreview => IsChinese ? "带格式的预览" : "Formatted preview";
    public static string TextColor => IsChinese ? "文字颜色" : "Text color";
    public static string TextContent => IsChinese ? "文本内容" : "Text content";
    public static string TextEditorTitle => IsChinese ? "文本编辑器 · Open Clipboard" : "Text editor · Open Clipboard";
    public static string Title => IsChinese ? "标题" : "Title";
    public static string TitleHelp => IsChinese
        ? "标题可用于搜索。留空会移除标题，原文不变。"
        : "Titles are searchable. Leave this blank to remove the title and keep the original content.";
    public static string TitleKeys => IsChinese ? "Enter 保存   ·   Esc 取消" : "Enter to save   ·   Esc to cancel";
    public static string ToggleLocalTip => IsChinese ? "切换本机文件内容和路径  F4" : "Switch between local contents and path  F4";
    public static string TransferRules => IsChinese ? "本次排除规则" : "Rules in this transfer";
    public static string UnderlineTip => IsChinese ? "下划线  Ctrl+U" : "Underline  Ctrl+U";
    public static string UndoTip => IsChinese ? "撤销  Ctrl+Z" : "Undo  Ctrl+Z";
    public static string UnmutePage => IsChinese ? "取消网页静音" : "Unmute page";
    public static string UnpinWindow => IsChinese ? "取消窗口置顶" : "Stop keeping on top";
    public static string UsePageTitle => IsChinese ? "用网页标题命名" : "Use page title";
    public static string ViewContent => IsChinese ? "查看内容" : "View content";
    public static string ZoomIn => IsChinese ? "放大显示" : "Zoom in";
    public static string ZoomInTip => IsChinese ? "放大  Ctrl++" : "Zoom in  Ctrl++";
    public static string ZoomOut => IsChinese ? "缩小显示" : "Zoom out";
    public static string ZoomOutTip => IsChinese ? "缩小  Ctrl+−" : "Zoom out  Ctrl+−";
}
