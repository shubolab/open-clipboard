namespace OpenClipboard;

public static partial class Words
{
    public static string AddedManually => IsChinese ? "  ·  手动添加" : "  ·  Added manually";
    public static string AddNewGroupHelp => IsChinese
        ? "新建普通分组并加入所选记录"
        : "Create a regular group and add the selected clips";
    public static string AddSelected => IsChinese ? "添加到分组  ·  已选 {0:N0} 条" : "Add to group  ·  {0:N0} selected";
    public static string All => IsChinese ? "全部" : "All";
    public static string AlreadyExcluded => IsChinese ? "这些应用已在排除列表中" : "These apps are already excluded";
    public static string AnotherName => IsChinese ? "试试其他名称" : "Try another name";
    public static string AppMatchCount => IsChinese
        ? "当前结果已选 {0:N0} / {1:N0}，共选 {2:N0} 个应用"
        : "Selected {0:N0} / {1:N0} here · {2:N0} total";
    public static string AppNameLimit => IsChinese
        ? "智能分组的应用名合计最多 1,024 个字符。"
        : "App names in one smart group can total up to 1,024 characters.";
    public static string AppsSelected => IsChinese ? "已选 {0:N0} 个应用" : "Selected {0:N0}";
    public static string BodyHelp => IsChinese
        ? "按 PasteNow 正文匹配，导入的摘要可能与原文不同。"
        : "Matches the PasteNow body. Imported excerpts may differ from the original.";
    public static string BodyIncludes => IsChinese ? "正文包含" : "Body contains";
    public static string BodySize => IsChinese
        ? "正文条件最多 4096 个 UTF-8 字节。"
        : "Body conditions allow up to 4,096 UTF-8 bytes.";
    public static string ChangeConditionSuffix => IsChinese ? " · 更改条件" : " · Change condition";
    public static string Checklist => IsChinese ? "旅行清单" : "Packing list";
    public static string ChooseAppOrSuffix => IsChinese ? "请填写应用或文件扩展名。" : "Enter an app or file extension.";
    public static string ChooseGroupKeys => IsChinese ? "↑ ↓ 选择   ·   Enter 确认" : "↑ ↓ Select   ·   Enter to choose";
    public static string FindGroupTip => IsChinese ? "查找分组  Ctrl+F" : "Find a group  Ctrl+F";
    public static string LeaveEveryGroup => IsChinese ? "移出全部" : "Remove all";
    public static string ChooseHistory => IsChinese ? "从历史中选择" : "Choose from history";
    public static string ChooseKind => IsChinese ? "请选择内容类型。" : "Choose a content type.";
    public static string City => IsChinese ? "城里" : "in town";
    public static string Color => IsChinese ? "颜色" : "Color";
    public static string CommonDays => IsChinese ? "常用天数…" : "Days…";
    public static string CommonTypes => IsChinese ? "常用类型…" : "Types…";
    public static string Composing => IsChinese ? "输入中…" : "Typing…";
    public static string ConditionSuffix => IsChinese ? " · 条件内容" : " · Value";
    public static string ContentType => IsChinese ? "内容类型" : "Content type";
    public static string CreatedDate => IsChinese ? "创建日期" : "Date copied";
    public static string CreateGroupHelp => IsChinese ? "可新建普通分组" : "Create a regular group";
    public static string Current => IsChinese ? "当前" : "Current";
    public static string DateExample => IsChinese ? "指定日期，例如 2026-12-16" : "Date, e.g. 2026-12-16";
    public static string DateHelp => IsChinese
        ? "沿用 PasteNow 日期边界，昨天和指定日期包括次日零点。"
        : "Uses PasteNow boundaries. Yesterday and specific dates include midnight on the next day.";
    public static string DateRange => IsChinese ? "日期范围" : "Date range";
    public static string DayRange => IsChinese ? "请输入 0 到 365000 的整数。" : "Enter a whole number from 0 to 365000.";
    public static string DaysExample => IsChinese ? "天数，例如 7" : "Days, e.g. 7";
    public static string DaysHelp => IsChinese ? "从当前时刻倒推，每天按 24 小时计。" : "Counts back in 24-hour periods from now.";
    public static string DaySuffix => IsChinese ? " 天" : " days";
    public static string DeselectAll => IsChinese ? "取消全选" : "Deselect all";
    public static string DeselectMatches => IsChinese ? "取消选择结果" : "Clear results";
    public static string DoesNotIncludeText => IsChinese ? "文字不包含" : "Text excludes";
    public static string DrawNote => IsChinese ? "停下来画一幅速写。" : " I stopped for a quick sketch.";
    public static string EnterAllConditions => IsChinese ? "请填写每条筛选条件。" : "Complete every condition.";
    public static string Extension => IsChinese ? "文件扩展名" : "File extension";
    public static string ExtensionHelp => IsChinese
        ? "任一文件符合即可。多个扩展名用逗号分隔。"
        : "Matches any file. Separate extensions with commas.";
    public static string ExtensionSize => IsChinese
        ? "扩展名最多 1024 个 UTF-8 字节。"
        : "Extensions allow up to 1,024 UTF-8 bytes.";
    public static string Favorite => IsChinese
        ? "把喜欢的文字、图片和链接收藏起来。"
        : "Save your favorite text, images and links in one place.";
    public static string File => IsChinese ? "文件" : "File";
    public static string FileExample => IsChinese ? "例如 pdf, png, jpg" : "pdf, png, jpg";
    public static string Filtering => IsChinese ? "正在筛选…" : "Filtering…";
    public static string FirstExtension => IsChinese ? "首个文件后缀" : "First file suffix";
    public static string Friday => IsChinese
        ? "周五下午三点在湖畔咖啡馆见，记得带上新做的设计稿。"
        : "Meet at Lakeside Café on Friday at 3 pm. Bring the new designs.";
    public static string GroupMembers => IsChinese
        ? "{0}   ·   已加入 {1:N0} / {2:N0} 条，选择后{3}"
        : "{0}   ·   {1:N0} / {2:N0} added   ·   {3}";
    public static string GroupNameLength => IsChinese
        ? "分组名称需要 1 到 40 个字符。"
        : "Group names must be 1 to 40 characters.";
    public static string HiddenHome => IsChinese ? "首页已隐藏" : "Hidden from All";
    public static string HiddenSuffix => IsChinese ? "  ·  首页已隐藏" : "  ·  Hidden from All";
    public static string HistorySearch => IsChinese ? "历史搜索" : "History search";
    public static string HistorySearchHelp => IsChinese
        ? "用空格分隔关键词，标题、正文和来源可分别命中。"
        : "Separate words with spaces. They can match different parts of a clip, its title or its source.";
    public static string Image => IsChinese ? "图片" : "Image";
    public static string IncludesText => IsChinese ? "文字包含" : "Text contains";
    public static string InvalidDate => IsChinese ? "请使用有效日期，例如 2026-12-16。" : "Enter a valid date such as 2026-12-16.";
    public static string InvalidGroup => IsChinese ? "分组规则无效。" : "Invalid group rules.";
    public static string Items => IsChinese ? "\r\n相机、充电线、移动电源、耳机、" : "\r\nCamera, charger, power bank, headphones, ";
    public static string Joined => IsChinese ? "✓  已加入" : "✓  Added";
    public static string JoinedStatus => IsChinese ? "已加入 {0:N0} / {1:N0} 条" : "{0:N0} / {1:N0} added";
    public static string KeepSelection => IsChinese ? "保留所选记录" : "Keep selected clips";
    public static string Lakeside => IsChinese ? "湖畔" : "at the lake";
    public static string Link => IsChinese ? "链接" : "Link";
    public static string MatchAll => IsChinese ? "符合所有条件" : "Match all conditions";
    public static string MatchAny => IsChinese ? "符合任一条件" : "Match any condition";
    public static string MatchCount => IsChinese ? "当前匹配 {0:N0} 条记录" : "Matches · {0:N0}";
    public static string MorningNote => IsChinese
        ? "沿着石板路向前，转过一排梧桐。晨光穿过树叶，在白墙上留下浅浅的影子。"
        : "I followed the cobbled lane past the plane trees. Morning light filtered through the leaves, casting faint shadows on the white wall.";
    public static string Mountain => IsChinese ? "山间" : "in the mountains";
    public static string NewGroupMenu => IsChinese ? "新建分组…" : "New group…";
    public static string NoGroupHelp => IsChinese
        ? "取消置顶并移出所有普通分组，保留记录"
        : "Unpin and remove from all regular groups. Keep the clips.";
    public static string None => IsChinese ? "无" : "None";
    public static string NotSelectedSuffix => IsChinese ? "，未选" : ", unselected";
    public static string PartialJoin => IsChinese ? "−  部分加入" : "−  Some";
    public static string PastDays => IsChinese ? "最近 N 天" : "Last N days";
    public static string PdfPrefix => IsChinese ? "PDF 文档  ·  " : "PDF  ·  ";
    public static string PinGroup => IsChinese ? "置顶分组" : "Pinned group";
    public static string PinGroupHelp => IsChinese
        ? "改名会保留已置顶的记录和手动排序。将记录拖到此分组或按 Ctrl + P 即可置顶。"
        : "Renaming keeps your pinned clips and their order. Drag a clip here or press Ctrl + P to pin it.";
    public static string Pixels => IsChinese ? "{0} × {1} 像素" : "{0} × {1} pixels";
    public static string PreserveSpace => IsChinese ? "保留两端空格" : "Keep surrounding spaces";
    public static string RichSuffix => IsChinese ? " · 富文本" : " · Rich text";
    public static string RichText => IsChinese ? "富文本" : "Rich text";
    public static string SaveKeys => IsChinese ? "Enter 保存   ·   Esc 返回" : "Enter to save   ·   Esc to go back";
    public static string SearchExample => IsChinese ? "例如 记事本 设计" : "e.g. Notepad design";
    public static string SearchGroupsHelp => IsChinese ? "输入名称筛选分组" : "Filter groups by name";
    public static string SelectAll => IsChinese ? "全选" : "Select all";
    public static string SelectedSuffix => IsChinese ? "，已选" : ", selected";
    public static string SelectMatches => IsChinese ? "全选结果" : "Select results";
    public static string ShortDate => IsChinese ? "M 月 d 日" : "MMM d";
    public static string Sketchbook => IsChinese ? "速写本" : "sketchbook";
    public static string SnapshotMark => IsChinese ? " · 有快照" : " · Snapshot";
    public static string SnapshotTotal => IsChinese ? " · {0} 张快照" : " · {0} snapshots";
    public static string SourceApp => IsChinese ? "来源应用" : "Source app";
    public static string SourceCount => IsChinese ? "{0}  ·  {1:N0} 条记录" : "{0}  ·  Clips {1:N0}";
    public static string SourceExample => IsChinese ? "例如 chrome, notepad.exe" : "e.g. chrome, notepad.exe";
    public static string SpecificDate => IsChinese ? "指定日期…" : "Specific date…";
    public static string Stop => IsChinese ? "第 {0} 站    {1}的清晨\r\n" : "Stop {0}    Morning {1}\r\n";
    public static string SuffixExample => IsChinese ? "一个后缀，例如 pdf 或 tar.gz" : "One suffix, e.g. pdf or tar.gz";
    public static string SuffixHelp => IsChinese
        ? "只检查第一个文件，兼容 PasteNow 导入的文件路径。"
        : "Only checks the first file. Supports paths imported from PasteNow.";
    public static string TargetCount => IsChinese ? "{0} 个{1}" : "{0} {1}s";
    public static string TextExample => IsChinese ? "输入标题或正文中的关键词" : "Words in the title or text";
    public static string ThisMonth => IsChinese ? "本月" : "This month";
    public static string ThisWeek => IsChinese ? "本周" : "This week";
    public static string ThisYear => IsChinese ? "今年" : "This year";
    public static string Today => IsChinese ? "今天" : "Today";
    public static string TooManyApps => IsChinese ? "超出上限，请减少选择" : "Select fewer apps";
    public static string TravelNotes => IsChinese ? "旅行手记" : "Travel notes";
    public static string TypeExample => IsChinese ? "例如 public.image" : "e.g. public.image";
    public static string TypeByHand => IsChinese ? "手动输入标识…" : "Enter a type ID…";
    public static string TypeTextHelp => IsChinese
        ? "包括纯文本、富文本和含文字标题的链接。一条记录可同时出现在多个分组。"
        : "Includes plain text, rich text and links with text titles. A clip can appear in several groups.";
    public static string TypeImageHelp => IsChinese
        ? "包括图片、图片组和首个文件带图片快照的记录。只检查已保存的格式。"
        : "Includes images, image sets and files with a snapshot of the first image. Only saved formats are checked.";
    public static string TypeLinkHelp => IsChinese
        ? "匹配带网址格式的记录。带文字标题的链接也可能出现在「文本」里。"
        : "Finds clips with a URL format. A titled link can also appear in Text.";
    public static string TypeFileHelp => IsChinese
        ? "包括文件和从其他平台迁入的文件引用。筛选时不会打开文件。"
        : "Includes files and imported file references. Filtering never opens the files.";
    public static string SinceMidnight => IsChinese
        ? "从本机今天零点开始，跨天后自动更新。"
        : "Starts at local midnight and updates when the day changes.";
    public static string TypeSize => IsChinese
        ? "类型标识不能有空白，最多 512 字节。"
        : "Type identifiers allow up to 512 bytes and cannot contain spaces.";
    public static string UniformHelp => IsChinese
        ? "精确匹配 PasteNow 主类型或次类型，区分大小写。"
        : "Matches the exact PasteNow primary or secondary type, including case.";
    public static string UniformType => IsChinese ? "类型标识" : "Type ID";
    public static string UnpinRemove => IsChinese ? "取消置顶并移出分组" : "Unpin and remove from groups";
    public static string Yesterday => IsChinese ? "昨天" : "Yesterday";
    public static string YesterdayPrefix => IsChinese ? "昨天 " : "Yesterday ";
}
