namespace OpenClipboard;

public static partial class Words
{
    public static string ArchiveAttachment => IsChinese
        ? "缺少原始附件，未生成归档。"
        : "Original attachment missing. No backup created.";
    public static string ArchiveBlockTooLarge => IsChinese ? "归档数据块过大。" : "Backup block too large.";
    public static string ArchiveCapacity => IsChinese ? "归档内容超过本机容量。" : "Backup exceeds local capacity.";
    public static string ArchiveFieldTooLong => IsChinese
        ? "记录中的字段过长，未生成归档。"
        : "A field is too long. No backup created.";
    public static string ArchiveInvalid => IsChinese
        ? "无法验证此归档。请使用本机同一 Windows 账户导出的完整文件。"
        : "Can't verify this backup. Use a complete file exported on this PC under the same Windows account.";
    public static string ArchiveLimits => IsChinese
        ? "归档最多包含 100,000 条记录和 2,048 个分组。"
        : "Backups support up to 100,000 clips and 2,048 groups.";
    public static string ArchiveThumbnails => IsChinese
        ? "缩略图总量超过 96 MiB，未生成归档。"
        : "Thumbnails exceed 96 MiB. No backup created.";
    public static string ArchiveTooLarge => IsChinese ? "归档超过 256 MiB。" : "Backup exceeds 256 MiB.";
    public static string BadPdf => IsChinese ? "无法识别 PDF 或超过 12 MiB" : "Invalid PDF or larger than 12 MiB";
    public static string BadPicture => IsChinese
        ? "图片损坏、过大或不支持，仅显示十六进制摘录"
        : "Damaged, oversized or unsupported image. Hex excerpt only.";
    public static string BadRegex => IsChinese
        ? "正则表达式无效，请检查括号和转义。"
        : "Invalid regular expression. Check brackets and escapes.";
    public static string BadUtf8 => IsChinese
        ? "文件包含无效的 UTF-8 文本，请转换编码后重试。"
        : "Invalid UTF-8 text. Convert the encoding and try again.";
    public static string BatchFull => IsChinese ? "历史空间不足，未保存本批内容。" : "Not enough storage. This batch was not saved.";
    public static string BatchMedia => IsChinese
        ? "可合并文字和图片，或选取多组文件。PDF 需单独复制。"
        : "Combine text and images or select file groups. Copy PDFs separately.";
    public static string BatchSingle => IsChinese ? "合并结果不能作为单条记录保存。" : "Cannot save the merged result as one clip.";
    public static string BearerAuth => IsChinese ? "Bearer 授权请求头" : "Bearer authorization headers";
    public static string Binary => IsChinese ? "二进制" : "Binary";
    public static string BinaryList => IsChinese ? "属性列表  ·  二进制" : "Property list  ·  Binary";
    public static string CannotDeleteGroup => IsChinese ? "不能删除此分组。" : "This group cannot be deleted.";
    public static string CannotPreview => IsChinese ? "无法启动 {0} 预览。" : "Couldn't start the {0} preview.";
    public static string CaseSuffix => IsChinese ? " · 区分大小写" : " · Case sensitive";
    public static string CleanupChanged => IsChinese
        ? "确认期间历史已变化。未清理，请核对后重试。"
        : "History changed before confirmation. Nothing was removed. Review and try again.";
    public static string ClipboardFormat => IsChinese ? "剪贴板格式" : "Clipboard format";
    public static string ClipRemoved => IsChinese ? "这条记录已移除。" : "This clip was removed.";
    public static string ConditionLimit => IsChinese
        ? "匹配内容不能为空，最多 1,024 个 UTF-8 字节。"
        : "Enter a nonempty value up to 1,024 UTF-8 bytes.";
    public static string Contains => IsChinese ? "包含" : "Contains";
    public static string ContentSelectionChanged => IsChinese
        ? "选中的内容已变化，请重新选择。"
        : "Selected content changed. Select again.";
    public static string DbError => IsChinese ? "历史数据库操作失败 ({0})。" : "History database operation failed ({0}).";
    public static string DbOpen => IsChinese ? "无法打开历史数据库 ({0})。" : "Can't open the history database ({0}).";
    public static string DbReadWrite => IsChinese
        ? "无法读写历史数据库 ({0})。"
        : "Can't read or write the history database ({0}).";
    public static string DropLocation => IsChinese ? "请拖到首页、置顶或普通分组。" : "Drop into All, Pinned or a regular group.";
    public static string DuplicateContent => IsChinese ? "历史中已有相同内容。" : "This content is already in history.";
    public static string DuplicateGroup => IsChinese
        ? "已有同名分组，请换一个名称。"
        : "A group already has this name. Choose another.";
    public static string DuplicateImage => IsChinese ? "历史中已有相同图片。" : "This image is already in history.";
    public static string EditedImageLimit => IsChinese
        ? "编辑后的图片超过单条大小上限。"
        : "Edited image exceeds the clip size limit.";
    public static string EditedTextLimit => IsChinese ? "编辑后的文本超过单条大小上限。" : "Edited text exceeds the clip size limit.";
    public static string EditorBatchLimit => IsChinese
        ? "合并结果超过编辑器长度限制，请减少选中的条目。"
        : "Combined content exceeds the editor limit. Select fewer clips.";
    public static string EndsWith => IsChinese ? "结尾是" : "Ends with";
    public static string EnterText => IsChinese ? "请输入内容。" : "Enter some content.";
    public static string EnvironmentFiles => IsChinese ? "环境配置文件" : "Environment files";
    public static string EqualsText => IsChinese ? "完全等于" : "Equals";
    public static string ExcelNoText => IsChinese ? "Excel 表格过大且未提供纯文本" : "Large Excel table without plain text";
    public static string FileLimit => IsChinese ? "文件超过 10,000 项" : "Over 10,000 files";
    public static string FileList => IsChinese ? "文件列表" : "File list";
    public static string FileName => IsChinese ? "文件名" : "File name";
    public static string FileWildcards => IsChinese
        ? "通配符仅支持文件名，请选择其他匹配方式。"
        : "Only file names support wildcards. Choose another match mode.";
    public static string FirstBytes => IsChinese ? "仅显示前 48,000 字节" : "First 48,000 bytes only";
    public static string GroupOrderChanged => IsChinese ? "分组内容已变化，请重新排序。" : "Group contents changed. Reorder again.";
    public static string GroupTypeConflict => IsChinese
        ? "同一分组的类型存在冲突，已取消导入。"
        : "Conflicting group types. Import canceled.";
    public static string GroupTypeLocked => IsChinese
        ? "不能将普通分组与智能分组互换。"
        : "Can't switch between regular and smart groups.";
    public static string HistoryClipLimit => IsChinese
        ? "本批文件超过普通历史上限，请分批复制或调高上限。"
        : "This batch exceeds the history limit. Copy in smaller batches or raise the limit.";
    public static string HistoryFull => IsChinese
        ? "历史容量不足，未保存本次内容。请调高容量或清理置顶和分组记录。"
        : "No space to save this clip. Raise the storage limit or remove pinned or grouped clips.";
    public static string HomeChanged => IsChinese ? "首页内容已变化，请重新选择。" : "All changed. Select again.";
    public static string HtmlCopies => IsChinese ? "带 HTML 的剪贴板内容" : "Clips containing HTML";
    public static string ImageDimensions => IsChinese ? "{0:N0} × {1:N0} 像素" : "{0:N0} × {1:N0} pixels";
    public static string ImageSizeMB => IsChinese ? "图片超过 12 MB。" : "Image exceeds 12 MB.";
    public static string ImageStorageFull => IsChinese
        ? "图片保存空间不足，请先释放部分记录。"
        : "Free up history space before saving this image.";
    public static string ImageTooBig => IsChinese ? "图片超过 12 MiB。" : "Image exceeds 12 MiB.";
    public static string ImportTooLarge => IsChinese
        ? "内容超过本机容量，未导入任何记录。"
        : "Local capacity exceeded. No clips imported.";
    public static string ImportTotals => IsChinese
        ? "已导入 {0:N0} 条 · 新增 {1:N0} 条，合并 {2:N0} 条"
        : "Imported {0:N0} · New {1:N0} · Merged {2:N0}";
    public static string InvalidFormatName => IsChinese
        ? "排除建议中的格式名无效。"
        : "Invalid format name in exclusion suggestions.";
    public static string InvalidLinkList => IsChinese
        ? "网址列表不完整、超限或包含不支持的地址"
        : "Incomplete, oversized or unsupported link list";
    public static string InvalidPortableRule => IsChinese
        ? "请检查 PasteNow 规则类型和条件。"
        : "Check the PasteNow rule type and condition.";
    public static string InvalidRule => IsChinese ? "请检查规则名称和条件。" : "Check the rule name and conditions.";
    public static string InvalidSvg => IsChinese
        ? "无法显示此 SVG，请使用自包含的简单静态图形。"
        : "Can't display this SVG. Use simple, self-contained static graphics.";
    public static string InvalidTiff => IsChinese ? "TIFF 页码或文件大小无效。" : "Invalid TIFF page number or file size.";
    public static string KeyFiles => IsChinese ? "密钥文件" : "Key files";
    public static string Locale => IsChinese ? "区域设置" : "Locale";
    public static string MatchedPrefix => IsChinese ? "命中" : "Matched ";
    public static string MaxRemove => IsChinese ? "一次最多移除 10,000 条。" : "Remove up to 10,000 clips at a time.";
    public static string MaxRules => IsChinese ? "内容排除规则最多 128 条。" : "Up to 128 content rules are supported.";
    public static string MaxText => IsChinese ? "文本超过 524,288 个字符。" : "Text exceeds 524,288 characters.";
    public static string MissingGroup => IsChinese ? "分组已被移除。" : "This group was removed.";
    public static string MissingGroupInfo => IsChinese ? "分组信息不完整。" : "Incomplete group information.";
    public static string MoreHistory => IsChinese
        ? "超出普通历史上限，请先调高上限或导入普通分组。"
        : "Raise the ungrouped limit or import into a regular group.";
    public static string NoContent => IsChinese ? "没有支持的内容" : "No supported content";
    public static string NoData => IsChinese ? "这个格式没有可读取的数据。" : "No readable data in this format.";
    public static string NoEditorImages => IsChinese
        ? "请先在编辑器点「使用富文本」，再插入图片。"
        : "Switch the editor to rich text to insert images.";
    public static string NoImports => IsChinese ? "没有可导入的记录、分组或新规则。" : "No clips, groups or new rules to import.";
    public static string NoLines => IsChinese ? "文件中没有可导入的非空行。" : "No nonempty lines to import.";
    public static string NoReadableText => IsChinese ? "无法从剪贴板格式提取有效文字" : "No readable text in clipboard formats";
    public static string NulText => IsChinese ? "不能保存包含空字符的文本。" : "Text containing null characters cannot be saved.";
    public static string NumericCodes => IsChinese ? "4–8 位纯数字验证码" : "4–8 digit codes";
    public static string OneTimeSetup => IsChinese ? "一次性密码设置链接" : "One-time password setup links";
    public static string OverClipLimit => IsChinese ? "超出单条内容大小上限" : "Clip exceeds the size limit";
    public static string Path => IsChinese ? "文件路径" : "File path";
    public static string PathLimit => IsChinese ? "文件路径合计超过 4 MiB" : "Paths exceed 4 MiB";
    public static string PdfRenderError => IsChinese
        ? "无法显示此页，PDF 可能已加密、损坏或不受支持。"
        : "Can't display this PDF page. It may be encrypted, damaged or unsupported.";
    public static string PdfTooLarge => IsChinese ? "PDF 超过 16 MiB，仅显示十六进制摘录" : "PDF exceeds 16 MiB. Hex excerpt only.";
    public static string Picture => IsChinese ? "图像" : "Image";
    public static string PictureTooLarge => IsChinese
        ? "图片大于 32 MiB，仅显示十六进制摘录"
        : "Image exceeds 32 MiB. Hex excerpt only.";
    public static string PinsChanged => IsChinese
        ? "置顶分组或历史已变化，请重新核对。"
        : "Pinned group or history changed. Review again.";
    public static string Plist => IsChinese ? "属性列表" : "Property list";
    public static string PlistError => IsChinese
        ? "无法解析属性列表，仅显示十六进制摘录"
        : "Can't parse property list. Hex excerpt only.";
    public static string PlistTooLarge => IsChinese
        ? "属性列表超过 256 KiB，仅显示十六进制摘录"
        : "Property list exceeds 256 KiB. Hex excerpt only.";
    public static string PrivateKeyBlock => IsChinese ? "私钥区块" : "Private key blocks";
    public static string ProtectedTotalFull => IsChinese
        ? "置顶和分组记录已超出上限。历史容量至少需要 {0} MiB。"
        : "Pinned and grouped clips require at least {0} MiB of storage.";
    public static string ProtectedTypeFull => IsChinese
        ? "置顶和分组记录已超过该类型的容量上限，未保存本次内容。"
        : "Pinned and grouped clips exceed this type's limit. Content was not saved.";
    public static string ReadableTextFile => IsChinese ? "请选择可读取的 UTF-8 文本文件。" : "Choose a readable UTF-8 text file.";
    public static string Regex => IsChinese ? "正则表达式" : "Regular expression";
    public static string RemovedReselect => IsChinese
        ? "选中的记录已移除，请重新选择。"
        : "Selected clips were removed. Select again.";
    public static string RenderTimeout => IsChinese ? "{0} 渲染超时，请重试。" : "{0} rendering timed out. Try again.";
    public static string ReopenImage => IsChinese ? "图片已改变，请重新打开编辑器。" : "Image changed. Reopen the editor.";
    public static string RestoreFull => IsChinese ? "空间不足，未恢复记录。" : "Not enough space to restore clips.";
    public static string RuleFileChanged => IsChinese ? "规则与已确认的文件不符。" : "Rules differ from the reviewed file.";
    public static string RuleIdConflict => IsChinese ? "排除规则标识重复或缺失。" : "Missing or duplicate exclusion rule ID.";
    public static string RuleTimeout => IsChinese ? "规则检查超时，已跳过整次记录" : "Rule check timed out. Entire copy skipped.";
    public static string SamplesFull => IsChinese ? "历史空间不足，未添加示例。" : "Not enough storage to add samples.";
    public static string SaveDraftAsNew => IsChinese
        ? "原记录已改变，请将草稿另存为新记录。"
        : "The original changed. Save the draft as a new clip.";
    public static string SelectionFileLimits => IsChinese
        ? "一次最多取用 10,000 个文件，路径合计不能超过 32 MiB。"
        : "Select up to 10,000 files and 32 MiB of paths.";
    public static string SelectRegular => IsChinese ? "请选择普通分组。" : "Choose a regular group.";
    public static string SkippedPrefix => IsChinese ? "跳过 · " : "Skipped · ";
    public static string SmallerPreview => IsChinese ? "  ·  已缩小预览" : "  ·  Reduced preview";
    public static string SmartAutomatic => IsChinese ? "智能分组按规则自动筛选。" : "Smart groups filter clips automatically.";
    public static string SnapshotUnsupported => IsChinese
        ? "图片快照不完整或格式不受支持。"
        : "Incomplete or unsupported image snapshot.";
    public static string SnapshotUpdated => IsChinese
        ? "图片快照已变更，请重新打开记录。"
        : "Image snapshot changed. Reopen this clip.";
    public static string SplitFile => IsChinese
        ? "文件超过当前 {0} MiB 上限。请拆分文件，或在「设置 → 隐私」中调高单条大小上限。"
        : "File exceeds the {0} MiB limit. Split it or raise the limit per clip under Settings → Privacy.";
    public static string StartsWith => IsChinese ? "开头是" : "Starts with";
    public static string SvgDimensions => IsChinese
        ? "SVG  ·  {0:0.##} × {1:0.##}  ·  静态预览"
        : "SVG  ·  {0:0.##} × {1:0.##}  ·  Static preview";
    public static string SvgError => IsChinese
        ? "无法显示此 SVG，仅支持简单静态图形。"
        : "Can't display this SVG. Only simple static shapes are supported.";
    public static string SvgLimit => IsChinese ? "仅支持 512 KiB 以内的简单静态 SVG" : "Simple static SVG up to 512 KiB only";
    public static string SvgTooLarge => IsChinese
        ? "SVG 超过 512 KiB，仅显示十六进制摘录"
        : "SVG exceeds 512 KiB. Hex excerpt only.";
    public static string SystemObject => IsChinese ? "系统对象" : "System object";
    public static string TextImportLimit => IsChinese
        ? "请选择不超过 16 MiB 的 UTF-8 文本文件。"
        : "Choose a UTF-8 text file up to 16 MiB.";
    public static string TextStorageFull => IsChinese
        ? "文本保存空间不足，请先释放部分记录。"
        : "Free up history space before saving this text.";
    public static string TextTooLong => IsChinese
        ? "文本超过 6,291,456 个 UTF-16 单元。"
        : "Text exceeds 6,291,456 UTF-16 code units.";
    public static string TiffRenderError => IsChinese
        ? "无法显示此 TIFF 页，图像可能已损坏或超过 1,600 万像素。"
        : "Can't display this TIFF page. It may be damaged or exceed 16 million pixels.";
    public static string TitleChanged => IsChinese
        ? "记录或标题已变化，请重新打开后修改。"
        : "Clip or title changed. Reopen before editing.";
    public static string TitleLength => IsChinese
        ? "标题最多 120 个字符，不能换行。"
        : "Titles allow up to 120 characters on one line.";
    public static string TooManyClips => IsChinese ? "一次最多接收 10,000 条记录。" : "Select up to 10,000 clips at a time.";
    public static string TooManyLines => IsChinese
        ? "文件超过 10,000 个非空行，请分批导入。"
        : "File exceeds 10,000 nonempty lines. Import in batches.";
    public static string UnknownPdfExcerpt => IsChinese ? "无法识别 PDF，仅显示十六进制摘录" : "Unrecognized PDF. Hex excerpt only.";
    public static string UnknownPicture => IsChinese ? "无法识别图片内容。" : "Unrecognized image.";
    public static string UnreadableImages => IsChinese ? "未能读取全部图片，请重新选择。" : "Couldn't read all images. Select again.";
    public static string UnsavedClip => IsChinese ? "记录尚未保存。" : "This clip hasn't been saved.";
    public static string UnsupportedBatch => IsChinese ? "不支持的多项内容。" : "Unsupported selection.";
    public static string UnsupportedFiles => IsChinese ? "文件列表不受支持。" : "Unsupported file list.";
    public static string UnsupportedLine => IsChinese ? "第 {0} 行不受支持。{1}" : "Line {0} is unsupported. {1}";
    public static string UnsupportedType => IsChinese
        ? "无法对应此类型，请使用 public.image、public.html 等支持的标识。"
        : "Use a supported type such as public.image or public.html.";
    public static string Url => IsChinese ? "网址" : "URL";
    public static string VerificationCodes => IsChinese ? "含验证码提示的文本" : "Text with a one-time code";
    public static string Wildcard => IsChinese ? "通配符" : "Wildcard";
    public static string WouldCapture => IsChinese ? "可记录 {0} 条" : "Eligible · {0}";
    public static string WouldSkip => IsChinese ? "，跳过 {0} 条 · {1}" : ", skipped {0} · {1}";
    public static string XmlList => IsChinese ? "属性列表  ·  XML" : "Property list  ·  XML";
}
