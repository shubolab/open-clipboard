namespace OpenClipboard;

public static partial class Words
{
    public static string AppFormat => IsChinese ? "应用自定义格式" : "Custom app format";
    public static string Asterisks => IsChinese ? "星号列表" : "Asterisk list";
    public static string BadColor => IsChinese ? "颜色值无效。" : "Invalid color.";
    public static string BadPlist => IsChinese ? "属性列表格式无效。" : "Invalid property list.";
    public static string BadPortableMetadata => IsChinese
        ? "无法读取 PasteNow 匹配字段。"
        : "Can't read PasteNow matching fields.";
    public static string BadRuleId => IsChinese ? "规则标识无效。" : "Invalid rule ID.";
    public static string ByteSuffix => IsChinese ? " 字节>" : " bytes>";
    public static string ChangedPortable => IsChinese
        ? "记录已更改或缺少原始数据，请重新导出。"
        : "Clips changed or original data is missing. Export again.";
    public static string ChooseGroup => IsChinese ? "请选择现有的普通分组或置顶列表。" : "Choose an existing regular group or Pinned.";
    public static string ChooseRuleFile => IsChinese
        ? "请选择不超过 1 MiB 的 JSON 规则文件。"
        : "Choose a JSON rule file up to 1 MiB.";
    public static string ClearConflictSuffix => IsChinese ? "」，请先改键或清除。" : "”. Reassign or clear it first.";
    public static string ClipLink => IsChinese ? "条目链接" : "Clip link";
    public static string ConflictPrefix => IsChinese ? "已用于「" : "Assigned to “";
    public static string ConflictSuffix => IsChinese ? "」，请换一个组合。" : "”. Choose another combination.";
    public static string ConversionLimit => IsChinese
        ? "转换结果超过 32 MiB，请减少选中的条目。"
        : "Converted content exceeds 32 MiB. Select fewer clips.";
    public static string Dashes => IsChinese ? "短划线列表" : "Dashed list";
    public static string DefaultFormat => IsChinese ? "使用默认格式。" : "Uses the default format.";
    public static string DocumentLimit => IsChinese
        ? "图文数据过大，请分批复制。"
        : "Combined text and images are too large. Copy in batches.";
    public static string EditPixelLimit => IsChinese
        ? "可编辑最长边 8,192 像素、总计 8,388,608 像素以内的图片。"
        : "Editable images can be up to 8,192 px on the longest side and 8,388,608 pixels total.";
    public static string EmbeddedImageLimit => IsChinese
        ? "一次最多合并 64 张图片、24 MiB 和 9,600 万像素，请分批复制。"
        : "Combine up to 64 images, 24 MiB and 96 million pixels. Copy in batches.";
    public static string EmbeddedTextLimit => IsChinese
        ? "合并图文中的文字超过 524,288 个字符，请分批复制。"
        : "Combined text exceeds 524,288 characters. Copy in batches.";
    public static string EmbedFiles => IsChinese ? "嵌入图片文件" : "Embed image files";
    public static string EmbedSnapshots => IsChinese ? "嵌入图片快照" : "Embed snapshots";
    public static string EmptyExport => IsChinese ? "当前范围没有可导出的条目。" : "No clips to export in this view.";
    public static string EnterProcess => IsChinese ? "请至少填写一个进程名。" : "Enter at least one process name.";
    public static string EveryImage => IsChinese ? "所有含图片的复制" : "All copies with images";
    public static string EveryPdf => IsChinese ? "所有含 PDF 的复制" : "All copies with PDFs";
    public static string EverySvg => IsChinese ? "所有含 SVG 的复制" : "All copies with SVG";
    public static string ExactFileName => IsChinese ? "文件名完全相同" : "Exact file name";
    public static string ExactText => IsChinese ? "文本完全相同" : "Exact text";
    public static string ExeName => IsChinese
        ? "请选择 .exe 程序，名称不能含逗号或分号。"
        : "Choose an .exe file without commas or semicolons in its name.";
    public static string FromApp => IsChinese ? "来自 " : "From ";
    public static string FullPaths => IsChinese ? "完整路径" : "Full paths";
    public static string GlobalConflictPrefix => IsChinese ? "已用于全局快捷键「" : "Assigned to global shortcut “";
    public static string HexColor => IsChinese ? "HEX 颜色" : "HEX color";
    public static string IllustratedOnly => IsChinese
        ? "合并图文仅支持图片和文字。"
        : "Only text and images can be combined into a document.";
    public static string ImageFormat => IsChinese ? "图片格式" : "Image format";
    public static string ImageMarker => IsChinese ? "[图片 {0} × {1}]" : "[Image {0} × {1}]";
    public static string IllustratedTextLimit => IsChinese
        ? "这组图文过长或样式过多。请分批复制，也可以选择复制纯文本。"
        : "Too much text or formatting to keep the pictures. Copy fewer clips or choose plain text.";
    public static string ImageTooWide => IsChinese ? "图片尺寸过大。" : "Image dimensions are too large.";
    public static string IncludeRules => IsChinese ? "请选择一并导出排除规则。" : "Include exclusion rules in the export.";
    public static string IncompletePdf => IsChinese
        ? "PDF 数据不完整、格式不支持或超过 12 MiB。"
        : "PDF incomplete, unsupported or larger than 12 MiB.";
    public static string IncompleteSvg => IsChinese ? "SVG 数据不完整或图片已更改。" : "Incomplete SVG data or modified image.";
    public static string InvalidIcon => IsChinese ? "图标尺寸或图像数据不完整。" : "Incomplete icon dimensions or data.";
    public static string InvalidPortable => IsChinese
        ? "无法读取 PasteNow JSON。请选择从 Open Clipboard 或 PasteNow 导出的完整历史文件。"
        : "Can't read PasteNow JSON. Choose a complete export from Open Clipboard or PasteNow.";
    public static string LargeRich => IsChinese
        ? "富文本超过 2 MiB，请缩短内容或简化格式。"
        : "Rich text exceeds 2 MiB. Shorten it or simplify formatting.";
    public static string LargeStyles => IsChinese
        ? "图文中的文字格式过大，请减少选中的条目。"
        : "The formatted text is too large. Select fewer clips.";
    public static string LongText => IsChinese ? "文字超过 524,288 个字符。" : "Text exceeds 524,288 characters.";
    public static string MaxImport => IsChinese
        ? "单次最多导入 10,000 条记录、512 个分组和 10,000 个来源应用。"
        : "Import up to 10,000 clips, 512 groups and 10,000 source apps at a time.";
    public static string MaxPortable => IsChinese
        ? "请选择不超过 32 MiB 的 PasteNow JSON。"
        : "Choose a PasteNow JSON file up to 32 MiB.";
    public static string MergedTextLimit => IsChinese
        ? "合并文字超过 32 MiB，请减少选中的条目。"
        : "Combined text exceeds 32 MiB. Select fewer clips.";
    public static string MergeImagesError => IsChinese ? "无法合并所选图片。" : "Can't combine the selected images.";
    public static string MigrationCapacity => IsChinese
        ? "迁移内容超过本机容量，请分组导入。"
        : "Data exceeds local capacity. Import by group.";
    public static string NextGroup => IsChinese ? "下一个分组" : "Next group";
    public static string NothingToConvert => IsChinese ? "没有可转换的内容。" : "No content to convert.";
    public static string NothingToImport => IsChinese
        ? "没有可导入的历史记录、分组或排除规则。"
        : "No clips, groups or exclusion rules to import.";
    public static string Numbers => IsChinese ? "编号列表" : "Numbered list";
    public static string OneClipLink => IsChinese ? "复制条目链接时请单独选择一条记录。" : "Select one clip to copy its link.";
    public static string OneJson => IsChinese
        ? "请选择完整、仅包含一份数据的 UTF-8 JSON 文件。"
        : "Choose one complete UTF-8 JSON document.";
    public static string OriginalFormat => IsChinese ? "原格式" : "original format";
    public static string PanelConflictPrefix => IsChinese ? "已用于候选面板的「" : "Assigned to panel action “";
    public static string PanelKeyConflict => IsChinese
        ? "此组合用于数字快选、切换格式或布局。"
        : "Used for number selection, formatting or layout.";
    public static string PathContains => IsChinese ? "路径包含" : "Path contains";
    public static string PemFiles => IsChinese ? "PEM 私钥或证书" : "PEM private keys or certificates";
    public static string PictureMismatch => IsChinese ? "图片内容与声明格式不符。" : "Image data differs from the declared format.";
    public static string PixelBudget => IsChinese
        ? "图片总像素超过 1.6 亿，请分组导入。"
        : "Total exceeds 160 million pixels. Import by group.";
    public static string PlainText => IsChinese ? "纯文本" : "plain text";
    public static string PortableLimits => IsChinese
        ? "导出超过 32 MiB、10,000 条记录或 512 个分组。请改为分组导出。"
        : "Export exceeds 32 MiB, 10,000 clips or 512 groups. Export individual groups.";
    public static string PortableSize => IsChinese
        ? "单条原始数据超过 16 MiB，请分批导出。"
        : "A clip exceeds 16 MiB of raw data. Export in batches.";
    public static string PreviousGroup => IsChinese ? "上一个分组" : "Previous group";
    public static string ProcessLimit => IsChinese
        ? "排除列表最多可保存 1,024 个应用，共 16,384 个字符。"
        : "The exclusion list holds up to 1,024 apps and 16,384 characters in total.";
    public static string ProcessNameOnly => IsChinese
        ? "请输入进程名，可带 .exe，请勿填写路径或通配符。"
        : "Enter a process name with an optional .exe suffix. Omit paths and wildcards.";
    public static string QuickBindingConflict => IsChinese
        ? "此组合用于数字快选或切换复制格式，请更换组合键。"
        : "Used for number selection or formatting. Choose another combination.";
    public static string QuickGroup => IsChinese ? "快速选择分组" : "Find group";
    public static string QuickPlain => IsChinese ? "快速粘贴为纯文本" : "Quick paste as text";
    public static string ReadRulesError => IsChinese ? "无法读取规则，请检查文件格式。" : "Can't read rules. Check the file format.";
    public static string RecheckRules => IsChinese
        ? "排除规则已变化，请重新选择文件并核对。"
        : "Exclusion rules changed. Select the file and review it again.";
    public static string RemoveBullets => IsChinese ? "移除项目符号" : "Remove bullets";
    public static string ReservedCombo => IsChinese
        ? "该组合受保护或不支持，请换一个组合。"
        : "Reserved or unsupported shortcut. Choose another combination.";
    public static string ResetView => IsChinese ? "重置历史视图" : "Reset history view";
    public static string RgbColor => IsChinese ? "RGB / RGBA 颜色" : "RGB / RGBA color";
    public static string RuleFileLimit => IsChinese ? "排除规则文件超过 1 MiB。" : "Rule file exceeds 1 MiB.";
    public static string RuleVersion => IsChinese
        ? "请选择 Open Clipboard 的第 1 版内容排除规则文件。"
        : "Choose a version 1 Open Clipboard content rules file.";
    public static string SameDirectory => IsChinese ? "所在目录及其子目录" : "Folder and subfolders";
    public static string SameExtension => IsChinese ? "同一扩展名" : "Same extension";
    public static string SelectColors => IsChinese ? "请选择颜色记录。" : "Select color clips.";
    public static string SelectFiles => IsChinese ? "请选择文件记录。" : "Select file clips.";
    public static string SelectText => IsChinese ? "请选择文字记录。" : "Select text clips.";
    public static string SelectValidUrl => IsChinese ? "请选择有效的网页链接。" : "Select a valid web link.";
    public static string ShowByPointer => IsChinese ? "在鼠标旁显示" : "Show at pointer";
    public static string ShowInspector => IsChinese ? "打开剪贴板查看器" : "Open inspector";
    public static string ShowNumbers => IsChinese
        ? "按住 {0} 查看编号，1–9 和 0 选取前十条。"
        : "Hold {0} to see numbers. Press 1–9 or 0 to select a top ten clip.";
    public static string StyleCount => IsChinese ? "图文样式过多，请减少选中的条目。" : "Too many styles. Select fewer clips.";
    public static string SvgSize => IsChinese ? "SVG 尺寸超过预览上限。" : "SVG dimensions exceed the preview limit.";
    public static string TemporaryFiles => IsChinese ? "临时文件" : "Temporary files";
    public static string TextContains => IsChinese ? "文本包含" : "Text contains";
    public static string TiffLimit => IsChinese ? "TIFF 最多支持 256 页。" : "TIFF supports up to 256 pages.";
    public static string TitlesAndUrls => IsChinese ? "标题和网址" : "Titles and URLs";
    public static string ToggleHistory => IsChinese ? "显示剪贴板历史" : "Show history";
    public static string ToggleRecording => IsChinese ? "暂停或继续记录" : "Pause or resume";
    public static string TooManyRules => IsChinese ? "排除规则数量超过 128 条。" : "More than 128 exclusion rules.";
    public static string TooManyStyles => IsChinese ? "文字样式过多，请简化格式。" : "Too many text styles. Simplify formatting.";
    public static string Truncated => IsChinese ? "\r\n\r\n[预览已截断]" : "\r\n\r\n[Preview truncated]";
    public static string UnknownTiff => IsChinese ? "无法识别 TIFF 页面。" : "Unrecognized TIFF page.";
    public static string UrlsOnly => IsChinese ? "仅网址" : "URLs only";
    public static string UseFormat => IsChinese ? "加 {0} 临时使用{1}。" : "Add {0} for {1}.";
    public static string UsesQuickFormat => IsChinese ? "快选直接使用{0}。" : "Quick selection uses {0}.";
    public static string UUApp => IsChinese ? "网易 UU 远程" : "NetEase UU Remote";
    public static string VectorBudget => IsChinese
        ? "每批最多 128 张不同的 SVG，请分组导入。"
        : "Limit of 128 distinct SVGs per batch. Import by group.";
    public static string XiaomiApp => IsChinese ? "小米互联" : "Xiaomi Interconnect";
}
