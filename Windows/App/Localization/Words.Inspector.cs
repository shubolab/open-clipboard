namespace OpenClipboard;

public static partial class Words
{
    public static string BrowserError => IsChinese
        ? "无法在默认浏览器中打开，可以复制网址后再试。"
        : "Couldn't open in your default browser. Copy the URL and try again.";
    public static string ByteCount => IsChinese ? "{0:N0} 字节" : "{0:N0} bytes";
    public static string BytesPreviewHint => IsChinese
        ? "Ctrl + C 复制字节摘录    ·    Ctrl + H 恢复预览"
        : "Ctrl + C Copy bytes    ·    Ctrl + H Preview";
    public static string CannotReadFormatValue => IsChinese ? "无法读取这个格式" : "Can't read format";
    public static string ChooseHistoryAgain => IsChinese ? "请从历史面板重新选择记录。" : "Select the clip again in history.";
    public static string ClipboardIntact => IsChinese ? "不会更改当前系统剪贴板。" : "Keeps the system clipboard unchanged.";
    public static string CopiedPreviewImage => IsChinese ? "已复制预览图片" : "Preview image copied";
    public static string CopiedPreviewText => IsChinese ? "已复制预览文字" : "Preview text copied";
    public static string CopyBytesHint => IsChinese
        ? "Ctrl + C 复制字节摘录    ·    F5 刷新剪贴板"
        : "Ctrl + C Copy bytes    ·    F5 Refresh";
    public static string CopyPdfPageTip => IsChinese ? "复制当前页图片  Ctrl+C" : "Copy page as image  Ctrl+C";
    public static string CurrentFileOnly => IsChinese ? "  ·  仅预览当前文件" : "  ·  Current file only";
    public static string DataHint => IsChinese
        ? "Ctrl + C 复制预览    ·    Ctrl + H 切换字节    ·    F5 刷新剪贴板"
        : "Ctrl + C Copy preview    ·    Ctrl + H Bytes    ·    F5 Refresh";
    public static string DemoInspector => IsChinese ? "剪贴板查看器 · 示例空间" : "Clipboard inspector · Sample workspace";
    public static string DroppedData => IsChinese ? "拖入内容" : "Dropped content";
    public static string FileFormatHint => IsChinese
        ? "F4 快速查看    ·    Ctrl + C 复制路径    ·    Ctrl + H 切换字节"
        : "F4 Quick look    ·    Ctrl + C Copy path    ·    Ctrl + H Bytes";
    public static string FileKeys => IsChinese ? "← → 切换文件    ·    " : "← → Switch files    ·    ";
    public static string FormatCount => IsChinese ? "{0}  ·  {1} 种格式" : "{0}  ·  Formats {1}";
    public static string FormatNamesOnly => IsChinese
        ? "只查看格式名称，尚未读取内容。"
        : "Format names only. Content has not been read.";
    public static string Hex => IsChinese ? "十六进制" : "Hex";
    public static string HexLimit => IsChinese ? "仅显示前 4,096 字节" : "First 4,096 bytes only";
    public static string HistoryPrefix => IsChinese ? "历史记录 #" : "Clip #";
    public static string InspectorEmpty => IsChinese
        ? "复制新内容后按 F5 刷新，或将文件拖到左侧。"
        : "Copy something and press F5 or drag a file to the left pane.";
    public static string InspectorKeys => IsChinese
        ? "↑ ↓ 选择格式    ·    Enter 读取    ·    Ctrl + H 切换字节    ·    F5 刷新剪贴板"
        : "↑ ↓ Select    ·    Enter Read    ·    Ctrl + H Bytes    ·    F5 Refresh";
    public static string LoadingData => IsChinese ? "正在读取" : "Reading";
    public static string LoadingFormats => IsChinese ? "正在读取格式" : "Loading formats";
    public static string LoadingRecord => IsChinese ? "正在读取记录" : "Loading clip";
    public static string MissingRecord => IsChinese ? "无法查看记录" : "Can't view clip";
    public static string NativeObject => IsChinese ? "这是系统对象" : "System object";
    public static string NewClipboard => IsChinese
        ? "系统剪贴板已更新。按 F5 刷新后查看新内容。"
        : "Clipboard changed. Press F5 to see new content.";
    public static string NoFormat => IsChinese ? "未选择格式" : "No format selected";
    public static string NoFormatsAvailable => IsChinese ? "没有可用格式" : "No available formats";
    public static string PageHint => IsChinese
        ? "← → 翻页    ·    Ctrl + C 复制当前页图片    ·    Ctrl + H 切换字节"
        : "← → Pages    ·    Ctrl + C Copy page    ·    Ctrl + H Bytes";
    public static string PathKeys => IsChinese
        ? "F4 显示路径    ·    Ctrl + C 复制当前预览"
        : "F4 Paths    ·    Ctrl + C Copy preview";
    public static string PathsReady => IsChinese ? "{0} 个可预览路径  ·  尚未读取" : "Available paths · {0}  ·  Not read";
    public static string PathsSizePrefix => IsChinese ? "剪贴板中的路径列表大小为 " : "Clipboard paths take up ";
    public static string PathsSizeSuffix => IsChinese ? "。文件大小见预览下方。" : ". File size is shown below the preview.";
    public static string PixelSuffix => IsChinese ? "  ·  {0:N0} × {1:N0} 像素" : "  ·  {0:N0} × {1:N0} pixels";
    public static string PreviewFailed => IsChinese ? "暂时无法查看" : "View unavailable";
    public static string QuickLookHint => IsChinese
        ? "按 F4 读取普通本机文件，跳过网络路径、链接与云端占位文件。"
        : "Press F4 to read local files. Network paths, links and cloud placeholders are skipped.";
    public static string ReadFormat => IsChinese
        ? "双击格式或按 Enter 读取内容。"
        : "Double-click a format or press Enter to read it.";
    public static string RecordChanged => IsChinese ? "这条记录已更改" : "This clip has changed";
    public static string RefreshAfterCopy => IsChinese ? "  ·  按 F5 查看新剪贴板" : "  ·  F5 to see the new clipboard";
    public static string RefreshFirst => IsChinese ? "请刷新格式列表再读取。" : "Refresh formats before reading.";
    public static string RefreshHint => IsChinese ? "按 F5 刷新后再查看。" : "Press F5 to refresh.";
    public static string SelectedFormat => IsChinese ? "查看所选格式" : "View selected format";
    public static string ShowPath => IsChinese ? "显示文件地址" : "Show path";
    public static string SourceChanged => IsChinese ? "来源已变化，请重新选择。" : "Source changed. Select again.";
    public static string SwitchAnytime => IsChinese ? "可随时切换格式。" : "Switch formats at any time.";
    public static string UnreadStatus => IsChinese ? "尚未读取" : "Not read";
    public static string UseDib => IsChinese
        ? "无法直接读取字节。位图请改选 CF_DIB 或 PNG。"
        : "Raw bytes unavailable. Choose CF_DIB or PNG for bitmaps.";
    public static string WaitingForSelection => IsChinese ? "等待选择" : "Select a format";
}
