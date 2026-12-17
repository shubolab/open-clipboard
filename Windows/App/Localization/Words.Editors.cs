namespace OpenClipboard;

public static partial class Words
{
    public static string Active => IsChinese ? "已启用" : "Enabled";
    public static string Added => IsChinese ? "已添加" : "Added";
    public static string AddedExclusions => IsChinese ? "已添加 {0} 条排除规则" : "Exclusion rules added · {0}";
    public static string AllowStyles => IsChinese ? "启用字体、字号、颜色和文字样式" : "Enable fonts, sizes, colors and text styles";
    public static string Apricot => IsChinese ? "杏黄" : "Apricot";
    public static string Arrow => IsChinese ? "箭头" : "Arrow";
    public static string ArrowHint => IsChinese ? "从起点拖到箭头指向的位置" : "Drag from the start to the tip of the arrow";
    public static string AutoColor => IsChinese ? "自动颜色" : "Automatic";
    public static string Black => IsChinese ? "黑色" : "Black";
    public static string Blossom => IsChinese ? "樱粉" : "Blush";
    public static string Blue => IsChinese ? "蓝色" : "Blue";
    public static string Brush => IsChinese ? "画笔" : "Pen";
    public static string CanAdd => IsChinese ? "可新增" : "To add";
    public static string Cancelling => IsChinese ? "正在取消" : "Canceling";
    public static string CancellingNow => IsChinese ? "正在取消…" : "Canceling…";
    public static string CanExport => IsChinese ? "可导出" : "To export";
    public static string CannotAccess => IsChinese
        ? "无法访问文件，请检查权限或选择其他位置。"
        : "Can't access the file. Check permissions or choose another location.";
    public static string CannotReadNow => IsChinese ? "暂时无法读取" : "Can't read right now";
    public static string CheckClipboardBusy => IsChinese ? "请检查剪贴板是否被占用。" : "Check whether the clipboard is in use.";
    public static string CheckedKeys => IsChinese ? "已选 {0} 项  ·  Ctrl + Enter" : "Selected {0}  ·  Ctrl + Enter";
    public static string CheckFile => IsChinese
        ? "请检查文件、磁盘空间及访问权限后重试。"
        : "Check the file, storage space and permissions. Try again.";
    public static string CheckFirst => IsChinese ? "请先勾选" : "Select the checkbox first";
    public static string CheckingNoEdits => IsChinese ? "检查期间不会更改历史。" : "History stays unchanged during the check.";
    public static string CheckingNow => IsChinese ? "正在检查…" : "Checking…";
    public static string ChooseConditions => IsChinese ? "请选择要添加的条件" : "Choose conditions to add";
    public static string ClearHighlight => IsChinese ? "取消高亮" : "No highlight";
    public static string ClearStyle => IsChinese ? "清除选区样式" : "Clear selection formatting";
    public static string CollapseRules => IsChinese ? "收起规则" : "Collapse rules";
    public static string CompatibleOnly => IsChinese
        ? "只有可对应的来源应用和兼容模式下的内容规则能一起导出。"
        : "Only mapped source apps and compatible content rules can be included.";
    public static string Cover => IsChinese ? "遮挡" : "Cover";
    public static string CoverHelp => IsChinese ? "使用不透明的黑色覆盖选区" : "Cover the selected area with solid black";
    public static string CoverHint => IsChinese
        ? "拖出实色遮挡区域，保存前请检查覆盖范围"
        : "Drag to cover an area. Check coverage before saving.";
    public static string Crop => IsChinese ? "裁剪" : "Crop";
    public static string CropHint => IsChinese
        ? "拖出要保留的区域，松开完成裁剪"
        : "Drag to select the area to keep. Release to crop.";
    public static string CropWarning => IsChinese ? "裁剪框外的区域将在保存时移除" : "Saving removes everything outside the crop";
    public static string Cut => IsChinese ? "剪切" : "Cut";
    public static string Cyan => IsChinese ? "青色" : "Cyan";
    public static string DefaultFont => IsChinese ? "默认字体" : "Default font";
    public static string DeleteRuleQuestion => IsChinese
        ? "删除这条排除规则及其命中统计？已有历史会保留。"
        : "Delete this rule and its match counts? History will be kept.";
    public static string Disable => IsChinese ? "停用" : "Disable";
    public static string DisabledMatch => IsChinese ? "已有同一规则，已停用" : "Duplicate rule is off";
    public static string DiscardImage => IsChinese ? "放弃尚未保存的图片改动吗？" : "Discard unsaved image changes?";
    public static string Down => IsChinese ? "下移" : "Move down";
    public static string EditorSaveKey => IsChinese ? "   ·   Ctrl + S 保存" : "   ·   Ctrl + S Save";
    public static string EditRuleMenu => IsChinese ? "编辑规则…" : "Edit rule…";
    public static string Enable => IsChinese ? "启用" : "Enable";
    public static string RuleOn => IsChinese ? "启用" : "Enabled";
    public static string RuleOff => IsChinese ? "停用" : "Disabled";
    public static string EnterConditions => IsChinese ? "请填写已勾选的条件。" : "Enter values for checked conditions.";
    public static string ExcludeUnknown => IsChinese ? "  ·  也跳过无法确认来源的复制" : "  ·  Also skips unknown sources";
    public static string ExistingRuleTip => IsChinese
        ? "查看或修改已有规则，保留命中次数"
        : "Review or edit the existing rule and keep match counts";
    public static string ExportRulesMenu => IsChinese ? "导出内容规则…" : "Export content rules…";
    public static string FileNameEndsIn => IsChinese ? "文件名以 {0} 结尾" : "File name ends in {0}";
    public static string FindReplace => IsChinese ? "查找与替换" : "Find and replace";
    public static string FontDisplay => IsChinese ? "纯文本   ·   显示字号 " : "Plain text   ·   Display size ";
    public static string FontPrefix => IsChinese ? "字体  ·  " : "Font  ·  ";
    public static string Graphite => IsChinese ? "石墨" : "Graphite";
    public static string Gray => IsChinese ? "灰色" : "Gray";
    public static string Green => IsChinese ? "绿色" : "Green";
    public static string HitTotal => IsChinese
        ? "命中 {0:N0} 次  ·  {1:MM-dd HH:mm}"
        : "Matches {0:N0}  ·  {1:MM-dd HH:mm}";
    public static string ImageLoadError => IsChinese ? "无法加载图片" : "Can't load image";
    public static string UnsupportedPictures => IsChinese
        ? "原格式含外部或无法读取的图片，编辑后只能保存这里显示的内容。按 Ctrl+Shift+S 另存可保留原记录。"
        : "External or unsupported pictures are missing. Editing saves only what you see. Use Ctrl+Shift+S to keep the original.";
    public static string PasteTextOnly => IsChinese
        ? "已插入文字。外部或无法读取的图片未插入。"
        : "Inserted the text. External or unreadable pictures were left out.";
    public static string InlineLimit => IsChinese
        ? "图片太多或过大，未改变草稿。请缩小图片或分开保存，每条富文本最多 64 张、9,600 万像素，格式总量不超过 2 MiB。"
        : "Too many or oversized images. Your draft is unchanged. Resize or split them. Each rich clip allows 64 pictures, 96 million pixels and 2 MiB of formatting and images.";
    public static string CountPictures(int count) => !IsChinese && count == 1 ? "1 image" :
        string.Format(ImageGroupCaption, count);
    public static string ImageSaveFailed => IsChinese
        ? "无法完整保存图文，草稿已保留。请检查图片和文字的位置。"
        : "Couldn't preserve all images and text. Your draft is still open. Check the placement of the pictures.";
    public static string ImportRulesMenu => IsChinese ? "导入内容规则…" : "Import content rules…";
    public static string Incomplete => IsChinese ? "操作未完成" : "Action incomplete";
    public static string InsertHistory => IsChinese ? "从历史插入" : "Insert from history";
    public static string KaiTi => IsChinese ? "楷体" : "KaiTi";
    public static string KeepRules => IsChinese
        ? "保留本机同条件的开关。新规则从下次复制生效，请核对应用、路径和正则。"
        : "Keep matching local settings. New rules apply from the next copy. Check apps, paths and regular expressions.";
    public static string KeepSvgWarning => IsChinese
        ? "保存后，这条记录将只保留标记后的 PNG。需要原始 SVG 时，请先取消并另存原图。"
        : "This clip will keep only the annotated PNG. To keep the original SVG, cancel and save a copy first.";
    public static string LabelHint => IsChinese ? "输入文字后，点击图片放置标注" : "Enter text, then click the image to place it";
    public static string LabelText => IsChinese ? "文字" : "Text";
    public static string Lavender => IsChinese ? "淡紫" : "Lavender";
    public static string Lime => IsChinese ? "青柠" : "Lime";
    public static string LineSuffix => IsChinese ? "线条" : " line";
    public static string MacPath => IsChinese ? "Mac 路径" : "Mac path";
    public static string MarkupLimit => IsChinese ? "本次编辑已达 128 步，请先保存。" : "Limit of 128 edits reached. Save first.";
    public static string MatchesTotal => IsChinese ? "{0:N0} 处" : "Matches {0:N0}";
    public static string ManyMatches => IsChinese ? "10,000+ 处" : "10,000+ matches";
    public static string EditSection => IsChinese ? "分段编辑，保存全文" : "Edit by section, save all";
    public static string SectionHelp => IsChinese
        ? "查找、全部替换与保存作用于全文。Ctrl+A 选择当前段。长文以纯文本保存。"
        : "Find, Replace All and Save apply to the whole text. Ctrl+A selects this section. Long clips stay plain text.";
    public static string BackSection => IsChinese ? "上一段  Ctrl+Page Up" : "Previous section  Ctrl+Page Up";
    public static string ForwardSection => IsChinese ? "下一段  Ctrl+Page Down" : "Next section  Ctrl+Page Down";
    public static string SelectSection => IsChinese ? "选择当前段" : "Select section";
    public static string Medium => IsChinese ? "中" : "Medium";
    public static string Mint => IsChinese ? "薄荷" : "Mint";
    public static string NeedAnnotation => IsChinese ? "请先输入标注文字" : "Enter a label first";
    public static string NeedContent => IsChinese ? "请输入要保存的内容。" : "Enter content to save.";
    public static string NoHits => IsChinese ? "尚未命中" : "No matches yet";
    public static string NoNewRules => IsChinese
        ? "没有可新增的规则。保留本机条件和开关。"
        : "No new rules. Local conditions and settings will be kept.";
    public static string NoRulesIncluded => IsChinese ? "不含规则" : "No rules";
    public static string NotFound => IsChinese ? "未找到" : "Not found";
    public static string NotRead => IsChinese ? "未读取内容" : "Content not read";
    public static string Orange => IsChinese ? "橙色" : "Orange";
    public static string Oval => IsChinese ? "椭圆" : "Oval";
    public static string PasteAgain => IsChinese ? "剪贴板或光标已改变，请重新粘贴。" : "Clipboard or caret changed. Paste again.";
    public static string Peach => IsChinese ? "浅橙" : "Peach";
    public static string PendingConfirmation => IsChinese ? "等待确认" : "Awaiting confirmation";
    public static string PenHint => IsChinese ? "按住鼠标在图片上绘制" : "Drag to draw on the image";
    public static string Pink => IsChinese ? "粉色" : "Pink";
    public static string Processing => IsChinese ? "正在处理" : "Working";
    public static string ProcessingNow => IsChinese ? "正在处理…" : "Working…";
    public static string Purple => IsChinese ? "紫色" : "Purple";
    public static string Rectangle => IsChinese ? "矩形" : "Box";
    public static string Red => IsChinese ? "红色" : "Red";
    public static string RemoveRule => IsChinese ? "删除规则…" : "Delete rule…";
    public static string RemoveStyles => IsChinese
        ? "移除文字样式和内嵌图片  ·  Ctrl+Z 可撤销"
        : "Remove styles and embedded pictures  ·  Ctrl+Z to undo";
    public static string ReplacePng => IsChinese ? "替换为 PNG" : "Save as PNG";
    public static string ReplaceSvgQuestion => IsChinese ? "将 SVG 替换为 PNG？" : "Replace SVG with PNG?";
    public static string ReplaceVectorWarning => IsChinese
        ? "保存将用位图替换历史中的原始 SVG。"
        : "Saving replaces the original SVG in history with a bitmap.";
    public static string ResetAnnotations => IsChinese
        ? "清空本次标注并还原原图吗？"
        : "Clear these annotations and restore the original image?";
    public static string ResetImage => IsChinese ? "还原图片" : "Restore image";
    public static string ResetScale => IsChinese ? "恢复显示比例" : "Reset zoom";
    public static string ReviewCount => IsChinese ? "查看这 {0:N0} 条规则" : "Review rules ({0:N0})";
    public static string ReviewWhenReady => IsChinese
        ? "完成检查后可核对数量并确认操作。"
        : "Review counts and confirm once the check is complete.";
    public static string Rotate => IsChinese ? "旋转" : "Rotate";
    public static string RotateTip => IsChinese ? "顺时针旋转 90°  Ctrl+R" : "Rotate clockwise 90°  Ctrl+R";
    public static string RuleCounts => IsChinese
        ? "{0} {1:N0} 条，启用 {2:N0} 条，停用 {3:N0} 条。"
        : "{0} {1:N0} · Enabled {2:N0} · Disabled {3:N0}";
    public static string RulesActive => IsChinese ? "已启用 {0} / {1}" : "Enabled {0} / {1}";
    public static string RuleSkipTotals => IsChinese
        ? "\n重复 {0:N0} 条，不支持 {1:N0} 条，超限 {2:N0} 条。"
        : "\nDuplicates {0:N0} · Unsupported {1:N0} · Over limit {2:N0}";
    public static string RulesOverLimit => IsChinese
        ? "加上规则将超过 32 MiB。可以单独导出历史。"
        : "Including rules would exceed 32 MiB. Export history separately.";
    public static string RulesPlaintext => IsChinese
        ? "规则条件和应用标识会以明文写入 JSON。请先核对再勾选。"
        : "Conditions and app IDs will be written to JSON in plain text. Review before including them.";
    public static string RuleValueSuffix => IsChinese ? "的内容" : " value";
    public static string SameFormat => IsChinese ? "同名格式" : "Same name";
    public static string SamplePrefix => IsChinese ? "示例空间  ·  " : "Samples  ·  ";
    public static string SaveRules => IsChinese ? "保存 {0} 条规则" : "Save rules ({0})";
    public static string SaveToPrefix => IsChinese ? "保存到  ·  " : "Saving to  ·  ";
    public static string SavingShort => IsChinese ? "保存中…" : "Saving…";
    public static string ShapeHint => IsChinese ? "在图片上拖动绘制形状" : "Drag to draw a shape";
    public static string Silver => IsChinese ? "银灰" : "Silver";
    public static string SimSun => IsChinese ? "宋体" : "SimSun";
    public static string SkipExisting => IsChinese ? "跳过 {0} 条已有条件" : "Skip existing rules ({0})";
    public static string SkipMixed => IsChinese ? "也会跳过同时带有位图和文字的内容。" : "Also skips clips with both text and a bitmap.";
    public static string Sky => IsChinese ? "水蓝" : "Sky";
    public static string SuggestedClip => IsChinese ? "根据这条记录建议" : "Suggested for this clip";
    public static string SuggestedFile => IsChinese ? "根据第 {0} 个文件建议" : "Suggested for file {0}";
    public static string Thick => IsChinese ? "粗" : "Thick";
    public static string Thin => IsChinese ? "细" : "Thin";
    public static string TooLongAfterPaste => IsChinese
        ? "插入后超过 524,288 个字符。"
        : "Pasting would exceed 524,288 characters.";
    public static string Uncommitted => IsChinese ? "没有提交本次更改。" : "No changes were applied.";
    public static string Unsaved => IsChinese ? "   ·   未保存" : "   ·   Unsaved";
    public static string UnsupportedStyles => IsChinese
        ? "这条记录的格式无法预览。修改后将只保留文字，直接关闭可保留原始格式。"
        : "Can't preview this format. Editing keeps only text. Close without editing to keep the original format.";
    public static string Up => IsChinese ? "上移" : "Move up";
    public static string UsePlain => IsChinese ? "使用纯文本" : "Use plain text";
    public static string UseStyled => IsChinese ? "使用富文本" : "Use rich text";
    public static string White => IsChinese ? "白色" : "White";
    public static string WithRules => IsChinese ? "含 {0:N0} 条规则" : "Includes rules ({0:N0})";
    public static string YaHei => IsChinese ? "微软雅黑" : "Microsoft YaHei";
    public static string Yellow => IsChinese ? "黄色" : "Yellow";
}
