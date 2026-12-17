namespace OpenClipboard;

public static partial class Words
{
    public static string AddedRules => IsChinese
        ? "新增 {0} 条规则，跳过 {1} 条重复条件"
        : "Add rules ({0}), skip duplicate conditions ({1})";
    public static string AddedSamples => IsChinese ? "已添加 {0} 条示例" : "Samples added · {0}";
    public static string AddExclusion => IsChinese ? "添加排除规则" : "Add exclusion rule";
    public static string AddExclusionMenu => IsChinese ? "添加排除规则…" : "Add exclusion rule…";
    public static string AdjustLimit => IsChinese ? "调整历史上限" : "Change history limits";
    public static string AllHistory => IsChinese ? "全部历史" : "All history";
    public static string AllHistoryScope => IsChinese
        ? "包含全部历史，忽略搜索词和选区。"
        : "Includes all history, regardless of search or selection.";
    public static string AllProtected => IsChinese ? "这些记录都在普通分组中，仍受保护。" : "Groups still protect all these clips.";
    public static string ApplyCleanup => IsChinese ? "应用并清理" : "Apply and delete";
    public static string BackToProgress => IsChinese ? "，返回操作窗口" : ", return to progress";
    public static string BackupDetails => IsChinese
        ? "含 {0:N0} 条置顶和 {1:N0} 条首页隐藏记录。\n保留标题、分组顺序、原始格式、文件路径和 {2:N0} 张图片快照。"
        : "Pinned {0:N0} · Hidden from All {1:N0}\nIncludes titles, group order, original formats, file paths and snapshots ({2:N0}).";
    public static string BackupExtension => IsChinese ? "请将归档保存为 .ocwin 文件。" : "Save the backup as an .ocwin file.";
    public static string BackupFilter => IsChinese
        ? "Open Clipboard 本机归档 (*.ocwin)|*.ocwin"
        : "Open Clipboard local backup (*.ocwin)|*.ocwin";
    public static string BackupSecurity => IsChinese
        ? "使用本机当前 Windows 账户加密。请妥善保存，重装系统或更换账户后可能无法恢复。"
        : "Encrypted for this Windows account on this PC. Store securely. Reinstalling Windows or changing accounts may prevent recovery.";
    public static string BackupSummary => IsChinese
        ? "备份 {0:N0} 条记录和 {1} 个分组"
        : "Back up clips ({0:N0}) and groups ({1})";
    public static string CapacityAfter => IsChinese
        ? "历史内容将减少 {0}，剩余 {1}。"
        : "This frees {0} and leaves {1} in history.";
    public static string ChangedExport => IsChinese ? "记录已改变，请重新导出。" : "Clips changed. Export again.";
    public static string ChangedReselect => IsChinese ? "记录已变化，请重新选择。" : "Clip changed. Select again.";
    public static string CheckBeforeReset => IsChinese
        ? "历史已变化，请重新核对后再重置。"
        : "History changed. Review it again before resetting.";
    public static string CheckHistory => IsChinese
        ? "历史已变化，请重新核对后再清理。"
        : "History changed. Review it again before clearing.";
    public static string CheckImportedRules => IsChinese
        ? "跨平台导入后请核对进程名、目录、格式名和正则语法。仅导入你信任的文件。"
        : "Check process names, folders, formats and regular expressions when switching platforms. Only import trusted files.";
    public static string Checking => IsChinese ? "正在检查" : "Checking";
    public static string CheckSelection => IsChinese ? "部分记录已变化，请核对选区。" : "Some clips changed. Review the selection.";
    public static string ChooseExcludedFolder => IsChinese ? "选择要排除的文件夹" : "Choose a folder to exclude";
    public static string ChooseJson => IsChinese ? "请选择 .json 文件。" : "Select a .json file.";
    public static string CleanupWarning => IsChinese
        ? "清理无法撤销。若确认期间历史有变化，将取消本次调整。"
        : "This cannot be undone. Cleanup will stop if history changes before you confirm.";
    public static string ClearClipboard => IsChinese ? "清空剪贴板" : "Clear clipboard";
    public static string ClearClipboardHelp => IsChinese
        ? "只移除现在可粘贴的内容，应用内历史记录和分组都将保留。"
        : "Removes only the current clipboard content. Clips and groups will stay in the app.";
    public static string ClearClipboardQuestion => IsChinese ? "清空当前系统剪贴板？" : "Clear the system clipboard?";
    public static string ClearClipboardWarning => IsChinese
        ? "无法撤销。如果确认前又复制了新内容，本次清空会取消。"
        : "This cannot be undone. Copying something else before confirmation cancels the action.";
    public static string ClearCurrent => IsChinese ? "清空当前剪贴板" : "Clear system clipboard";
    public static string ClearedRecent => IsChinese ? "已清空普通历史" : "Ungrouped history cleared";
    public static string ClearOnQuit => IsChinese ? "退出应用后清空" : "Cleared on exit";
    public static string ClearRecent => IsChinese ? "清空普通历史" : "Clear ungrouped history";
    public static string ClearRecentQuestion => IsChinese ? "删除 {0:N0} 条普通历史？" : "Delete ungrouped history ({0:N0})?";
    public static string ClearRecentWarning => IsChinese
        ? "无法撤销。系统剪贴板保持原样。"
        : "This cannot be undone. The system clipboard will stay unchanged.";
    public static string ClipboardCleared => IsChinese ? "已清空当前剪贴板" : "Clipboard cleared";
    public static string ClipboardRuleChanged => IsChinese ? "剪贴板或规则已更新，请重试" : "Clipboard or rules changed. Try again.";
    public static string ClipBudget => IsChinese ? "普通记录 {0:N0} 条 · 容量 {1}" : "Ungrouped {0:N0} · Storage {1}";
    public static string ClipCount => IsChinese ? "{0:N0} 条" : "{0:N0} total";
    public static string ConfirmExport => IsChinese ? "确认导出" : "Export";
    public static string ConfirmImport => IsChinese ? "确认导入" : "Import";
    public static string ConfirmMerge => IsChinese ? "确认合并" : "Merge";
    public static string DatabasePrefix => IsChinese ? "数据库  " : "Database  ";
    public static string DeleteEverything => IsChinese
        ? "永久删除全部 {0:N0} 条记录？"
        : "Permanently delete all clips ({0:N0})?";
    public static string DeleteForever => IsChinese ? "永久删除" : "Delete permanently";
    public static string EditExclusion => IsChinese ? "编辑排除规则" : "Edit exclusion rule";
    public static string EmptyHistoryExport => IsChinese
        ? "没有可导出的记录。本次只导出兼容的排除规则。"
        : "No clips are available for export. Only compatible rules will be exported.";
    public static string Exclusions => IsChinese ? "排除规则" : "Exclusion rules";
    public static string ExclusionSaved => IsChinese ? "排除规则已保存" : "Exclusion rule saved";
    public static string ExecutableFilter => IsChinese ? "Windows 应用程序 (*.exe)|*.exe" : "Windows apps (*.exe)|*.exe";
    public static string ExportContentRules => IsChinese ? "导出内容排除规则" : "Export content rules";
    public static string ExportedCount => IsChinese ? "已导出 {0:N0} 条记录" : "Clips exported · {0:N0}";
    public static string ExportedPrefix => IsChinese ? "已导出 " : "Exported ";
    public static string ExportGroupCounts => IsChinese
        ? "共 {0:N0} 个分组，含 {1:N0} 条首页隐藏记录。"
        : "Groups {0:N0} · Clips hidden from All {1:N0}";
    public static string ExportGroupToPasteNow => IsChinese ? "导出分组为 PasteNow 格式" : "Export group to PasteNow";
    public static string ExportLocal => IsChinese ? "导出本机归档" : "Export local backup";
    public static string ExportPlainJson => IsChinese ? "导出明文 JSON" : "Export unencrypted JSON";
    public static string ExportRuleCount => IsChinese ? "导出 {0} 条内容排除规则" : "Export content rules ({0})";
    public static string ExportSummary => IsChinese ? "导出 {0:N0} 条记录" : "Export clips ({0:N0})";
    public static string ExportToPasteNow => IsChinese ? "导出为 PasteNow 格式" : "Export to PasteNow";
    public static string ExtraCopies => IsChinese ? "多重分组会生成 {0:N0} 个副本。" : "Extra copies for multiple groups · {0:N0}";
    public static string ExtraMatchText => IsChinese
        ? "有 {0:N0} 条保留了智能分组所用的 PasteNow 匹配文本。"
        : "Clips retaining PasteNow text for smart groups · {0:N0}";
    public static string FileDuplicates => IsChinese
        ? "文件内重复 {0:N0} 条，转为文本 {1:N0} 条。"
        : "Duplicates in file {0:N0} · Converted to text {1:N0}";
    public static string FileOrderHint => IsChinese
        ? "按显示顺序取用文件。可在右键菜单选择完整路径。"
        : "Use files in display order. Right-click for full paths.";
    public static string FileSelectionHint => IsChinese
        ? "右键可将本机图片文件与文字合并，其他类型可以一起整理"
        : "Right-click to combine local images and text, or organize mixed clips";
    public static string FilterSelection => IsChinese
        ? "一次最多选择 10,000 条，请先搜索或切换分组。"
        : "Select up to 10,000 clips. Search or change groups first.";
    public static string FinishBeforeLink => IsChinese
        ? "请先完成当前操作，再打开条目链接。"
        : "Finish the current action before opening a clip link.";
    public static string FinishBeforeRestart => IsChinese
        ? "请先完成当前操作，再查看恢复建议。"
        : "Finish the current action before reviewing restart options.";
    public static string FinishCurrent => IsChinese ? "请先完成当前操作。" : "Finish the current action first.";
    public static string FloatHint => IsChinese
        ? "切回浮窗后可粘贴至上一个应用"
        : "Switch back to the floating panel to paste into the previous app";
    public static string FormatPrefix => IsChinese ? "格式 · " : "Format · ";
    public static string GroupScope => IsChinese
        ? "仅包含「{0}」整个分组，忽略搜索词和选区。"
        : "Includes all of “{0}”, regardless of search or selection.";
    public static string Hide => IsChinese ? "隐藏" : "Hide";
    public static string HideGrouped => IsChinese
        ? "另有 {0:N0} 条已分组记录只从首页隐藏。置顶内容保留。"
        : "Grouped clips ({0:N0}) will only be hidden from All. Pinned clips stay visible.";
    public static string HideQuickList => IsChinese ? "收起预览候选" : "Hide preview list";
    public static string ImagePdfHint => IsChinese
        ? "图片和 PDF 可按显示顺序一起拖出"
        : "Drag images and PDFs together in display order";
    public static string ImageSelectionHint => IsChinese ? "按显示顺序合并复制、保存或拖出" : "Copy, save or drag in display order";
    public static string ImportContentRules => IsChinese ? "导入内容排除规则" : "Import content rules";
    public static string ImportDetail => IsChinese
        ? "条目集中放在「{0}」并保留原日期。重复内容保留本地标题并合并分组和置顶。请仅导入可信文件。"
        : "Clips go into “{0}” with their original dates. Duplicates keep local titles and merge groups and pins. Only import trusted files.";
    public static string ImportedGroup => IsChinese ? "从 PasteNow 导入的条目" : "Imported from PasteNow";
    public static string ImportFailed => IsChinese ? "导入失败，请重试。" : "Import failed. Try again.";
    public static string ImportFromPasteNow => IsChinese ? "从 PasteNow 导入" : "Import from PasteNow";
    public static string ImportGroupsOnly => IsChinese
        ? "导入分组，不修改已有条目。请仅导入可信文件。"
        : "Import groups without changing existing clips. Only import trusted files.";
    public static string ImportInto => IsChinese ? "导入 {0:N0} 条到{1}" : "Import {0:N0} into {1}";
    public static string ImportLocal => IsChinese ? "导入本机归档" : "Import local backup";
    public static string ImportRulesOnly => IsChinese
        ? "可在设置的「内容排除规则」中查看。请仅导入可信文件。"
        : "View them under Content rules in Settings. Only import trusted files.";
    public static string ImportSummary => IsChinese
        ? "导入 {0:N0} 条记录和 {1:N0} 个分组"
        : "Import clips ({0:N0}) and groups ({1:N0})";
    public static string ImportTextLines => IsChinese ? "逐行导入文本" : "Import text by line";
    public static string KeepExistingRules => IsChinese
        ? "现有规则和启用状态会保留。新规则从下次复制开始生效。"
        : "Existing rules keep their enabled state. New rules apply from the next copy.";
    public static string KeptGroups => IsChinese
        ? "置顶和普通分组中的 {0:N0} 条记录都会保留。"
        : "All pinned and grouped clips ({0:N0}) will be kept.";
    public static string LineFilter => IsChinese
        ? "UTF-8 文本 (*.txt)|*.txt|所有文件 (*.*)|*.*"
        : "UTF-8 text (*.txt)|*.txt|All files (*.*)|*.*";
    public static string LineHelp => IsChinese
        ? "按原文顺序导入。已有内容会更新时间并保留标题和原分组。"
        : "Imports in file order. Existing clips get a new timestamp and keep their titles and groups.";
    public static string LineSummary => IsChinese
        ? "预计新增 {0:N0} 条，合并已有内容 {1:N0} 条。\n已忽略空行和 {2:N0} 个重复行。"
        : "New clips {0:N0} · Merged {1:N0}\nBlank lines and duplicate lines ({2:N0}) skipped.";
    public static string ListChanged => IsChinese ? "列表已变化，请重新打开后再修改。" : "List changed. Reopen it before editing.";
    public static string MatchTexts => IsChinese
        ? "另含 {0:N0} 条 PasteNow 匹配文本，可能与可见正文不同。"
        : "Separate PasteNow matching texts ({0:N0}) may differ from the visible content.";
    public static string MemoryDemo => IsChinese ? "内存示例空间" : "In-memory samples";
    public static string MergeDetails => IsChinese
        ? "归档时间  {0:yyyy-MM-dd HH:mm}\n预计新增 {1:N0} 条，合并已有内容 {2:N0} 条。含 {3:N0} 张图片快照。"
        : "Backup date  {0:yyyy-MM-dd HH:mm}\nNew clips {1:N0} · Merged {2:N0} · Image snapshots {3:N0}";
    public static string MergeHelp => IsChinese
        ? "保留本地标题和设置。重复内容合并分组与置顶状态。"
        : "Keep local titles and settings. Duplicates merge group memberships and pins.";
    public static string MergeSummary => IsChinese ? "合并 {0:N0} 条记录和 {1} 个分组" : "Merge clips ({0:N0}) and groups ({1})";
    public static string MixedSelectionHint => IsChinese
        ? "文字和图片按显示顺序合并，每条之间换行"
        : "Merge in display order with a new line between clips";
    public static string NarrowSelection => IsChinese
        ? "一次最多选择 10,000 条，请缩小范围。"
        : "Select up to 10,000 clips. Narrow the selection.";
    public static string NewRules => IsChinese ? "新增 {0:N0} 条排除规则" : "Add exclusion rules ({0:N0})";
    public static string NoClipAvailable => IsChinese ? "没有可用的记录，剪贴板已保留。" : "No available clips. Clipboard unchanged.";
    public static string NoHistoryChanges => IsChinese ? "此次不会更改历史记录或分组。" : "History and groups will stay unchanged.";
    public static string NoPins => IsChinese
        ? "这个分组中没有置顶记录。其他分组和剪贴板内容都会保留。"
        : "This group has no pinned clips. Other groups and the clipboard will stay unchanged.";
    public static string NoRecent => IsChinese ? "没有可清理的普通记录" : "No ungrouped clips to clear";
    public static string NoShare => IsChinese
        ? "无法打开 Windows 共享，请复制或另存。"
        : "Can't open Windows Share. Copy or save instead.";
    public static string OrganizeSelection => IsChinese
        ? "多种类型的记录可以一起整理"
        : "Organize clips of different types together";
    public static string PasteNowFilter => IsChinese
        ? "PasteNow 历史 (*.json)|*.json"
        : "PasteNow history (*.json)|*.json";
    public static string PinnedRemoved => IsChinese ? "已移除置顶分组" : "Pinned group removed";
    public static string PinRemovalHelp => IsChinese
        ? "再次置顶或恢复默认分组可找回标签，原有名称和置顶关系会丢失。"
        : "Pinning another clip or restoring default groups brings the tab back. Its name and pins will be lost.";
    public static string PlainJsonWarning => IsChinese
        ? "JSON 未加密，任何拿到文件的人都能读取内容。请存放在安全位置。不会导出累计统计。"
        : "This JSON is unencrypted. Anyone with the file can read it. Store it securely. Usage counts are excluded.";
    public static string PlannedContent => IsChinese
        ? "预计新增 {0:N0} 条，合并本地 {1:N0} 条。"
        : "New clips {0:N0} · Merge with local clips {1:N0}";
    public static string PreparingShare => IsChinese ? "正在准备共享…" : "Preparing to share…";
    public static string PreviewChanged => IsChinese ? "预览的记录已变化，请重新选择。" : "This clip changed. Select it again.";
    public static string HideWarning => IsChinese
        ? "下次清理预计从「全部」隐藏 {0:N0} 条，分组中仍可查看。"
        : "Next cleanup may hide {0:N0} clips from All. They’ll stay in their groups.";
    public static string PurgeWarning => IsChinese
        ? "其中 {0:N0} 条已超过保留时长，下次清理将被移除。"
        : " Clips older than the retention period ({0:N0}) will be removed on the next cleanup.";
    public static string QuickRuleTip => IsChinese
        ? "从这条记录勾选多项条件。Alt + 右键或 Ctrl+Shift+F10 可编辑单项。"
        : "Select several conditions from this clip. Alt + right-click or Ctrl+Shift+F10 to edit one.";
    public static string RemoveGroup => IsChinese ? "移除分组" : "Remove group";
    public static string RemoveGroupConfirm => IsChinese ? "移除「{0}」分组？" : "Remove “{0}”?";
    public static string RemoveOlder => IsChinese ? "清理 {0:N0} 条普通记录？" : "Delete older ungrouped clips ({0:N0})?";
    public static string RemovePinnedGroup => IsChinese ? "移除置顶分组" : "Remove pinned group";
    public static string ReopenClip => IsChinese ? "记录已改变，请重新打开。" : "This clip changed. Reopen it.";
    public static string RequestJson => IsChinese ? "请将文件保存为 .json 格式。" : "Save as a .json file.";
    public static string ResetDb => IsChinese ? "重置数据库" : "Reset database";
    public static string ResetDetails => IsChinese
        ? "包括置顶和首页隐藏的记录。自建分组和使用统计也会清空，默认分组将恢复。"
        : "Includes pinned and hidden clips. Custom groups and usage counts will be cleared and default groups restored.";
    public static string ResetDone => IsChinese ? "已重置数据库" : "Database reset";
    public static string ResetHelp => IsChinese
        ? "无法撤销，建议先导出归档。偏好设置、排除规则和当前系统剪贴板会保留。"
        : "This cannot be undone. Export a backup first. Preferences, exclusion rules and the current system clipboard will stay unchanged.";
    public static string RestartDisabled => IsChinese ? "已关闭意外退出提示" : "Restart prompt disabled";
    public static string RestartEnabled => IsChinese ? "已开启意外退出提示" : "Restart prompt enabled";
    public static string RestartUpdateError => IsChinese
        ? "Windows 暂时无法更改恢复设置"
        : "Windows couldn't update restart settings";
    public static string RestoreDown => IsChinese ? "向下还原" : "Restore down";
    public static string RuleChanged => IsChinese ? "规则已更改，请重新打开。" : "This rule changed. Reopen it.";
    public static string RuleExportContents => IsChinese
        ? "包含规则名称、匹配条件与启用状态。不会导出历史记录、命中统计或单独的应用排除列表。"
        : "Includes rule names, conditions and enabled state. History, match counts and the separate app exclusion list stay private.";
    public static string RuleExported => IsChinese ? "已导出 {0} 条内容排除规则" : "Content rules exported · {0}";
    public static string RuleFileFilter => IsChinese
        ? "Open Clipboard 内容排除规则 (*.json)|*.json"
        : "Open Clipboard content rules (*.json)|*.json";
    public static string RuleFileWarning => IsChinese
        ? "JSON 文件未加密，匹配条件可能含有私密文字。请妥善保存。"
        : "This JSON is unencrypted. Conditions may contain private text. Store the file securely.";
    public static string RuleLimit => IsChinese
        ? "已有 128 条规则，请先移除不再使用的规则。"
        : "Limit of 128 rules reached. Remove unused rules first.";
    public static string RulesImported => IsChinese ? "已添加 {0} 条内容排除规则" : "Content rules added · {0}";
    public static string RulesOnlyExport => IsChinese ? "仅导出排除规则" : "Export exclusion rules only";
    public static string RulesOnlyImport => IsChinese ? "仅导入排除规则" : "Import exclusion rules only";
    public static string SamplesExpired => IsChinese ? "示例撤销时间已过" : "The undo period for samples expired";
    public static string SamplesSkipped => IsChinese
        ? "已撤销 {0} 条，跳过已使用或移除的示例"
        : "Removed {0}. Used or deleted samples skipped.";
    public static string SamplesUndone => IsChinese ? "已撤销 {0} 条示例" : "Samples removed · {0}";
    public static string SelectApplication => IsChinese ? "选择应用程序" : "Select an application";
    public static string SelectedCount => IsChinese ? "已选 {0:N0}" : "Selected {0:N0}";
    public static string OutsideCount => IsChinese ? "已选 {0:N0} · 屏外 {1:N0}" : "{0:N0} selected · {1:N0} offscreen";
    public static string OutsideShort => IsChinese ? "屏外 {1}/{0}" : "{1}/{0} offscreen";
    public static string LocateCurrent => IsChinese ? "回到选区" : "Show selection";
    public static string LocateOutside => IsChinese ? "定位屏外的选中项，保留原选区" : "Show an offscreen item without changing the selection";
    public static string SelectFile => IsChinese ? "选择文件" : "Choose file";
    public static string SelectionChangedAgain => IsChinese
        ? "选区内的记录已变化，请重新选择。"
        : "Selected clips changed. Select again.";
    public static string SeriesHint => IsChinese
        ? "按显示顺序逐张粘贴，间隔约一秒。Ctrl+C 合并复制。"
        : "Paste in order, about one second apart. Ctrl+C copies together.";
    public static string Show => IsChinese ? "显示" : "Show";
    public static string ShowQuickList => IsChinese ? "显示预览候选" : "Show preview list";
    public static string SidebarShortcut => IsChinese ? "分组侧栏  Ctrl+B" : " group sidebar  Ctrl+B";
    public static string SinglePane => IsChinese ? "当前屏幕空间不足，已保留单栏预览" : "Not enough screen space. Using one pane.";
    public static string SkipUnsupported => IsChinese
        ? "将跳过 {0:N0} 条不支持的记录和 {1:N0} 个分组。"
        : "Will skip unsupported clips ({0:N0}) and groups ({1:N0}).";
    public static string MarkedClips => IsChinese
        ? "已按隐私或临时标记过滤 {0:N0} 条。"
        : "Filtered private or temporary clips · {0:N0}";
    public static string UnsupportedClips => IsChinese
        ? "已跳过 {0:N0} 条格式不支持或不完整的记录。"
        : "Unsupported or incomplete clips · {0:N0}";
    public static string SmartGroupsSkipped => IsChinese
        ? "不兼容的 {0:N0} 个智能分组将跳过。"
        : "Incompatible smart groups to skip · {0:N0}";
    public static string SmartOnly => IsChinese ? "智能分组只显示符合条件的记录。" : " Only matching clips appear in smart groups.";
    public static string SomeProtected => IsChinese
        ? "其中 {0:N0} 条仍受普通分组保护，其余 {1:N0} 条将按普通历史规则清理。"
        : "Groups still protect {0:N0}. Standard retention applies to the remaining {1:N0}.";
    public static string SuggestionOff => IsChinese ? "已关闭恢复建议，可在通用设置中更改" : "Suggestion hidden. Change it in General.";
    public static string SummaryClips => IsChinese ? "{0:N0} 条记录" : "clips ({0:N0})";
    public static string SummaryRules => IsChinese ? "{0:N0} 条排除规则" : "exclusion rules ({0:N0})";
    public static string TextFallbackCounts => IsChinese
        ? "转为文本的文件路径 {0:N0} 条，富文本 {1:N0} 条。"
        : "Converted to text · File paths {0:N0} · Rich text {1:N0}";
    public static string TextOrderHint => IsChinese
        ? "按显示顺序取用，文字以换行连接"
        : "Use clips in display order, separated by new lines";
    public static string UndoDelete => IsChinese ? "撤销删除" : "Undo delete";
    public static string UnpinAndRemove => IsChinese ? "取消置顶并移除" : "Unpin and remove";
    public static string UnpinCount => IsChinese
        ? "取消 {0:N0} 条记录的置顶并清除手动排序。原记录保留。{1}"
        : "Unpin {0:N0} and clear manual ordering. The clips themselves will stay. {1}";
    public static string UnpinnedCount => IsChinese ? "已取消 {0:N0} 条置顶，原记录已保留" : "Unpinned {0:N0}. Original clips kept.";
    public static string UnpinnedPolicy => IsChinese
        ? "这些记录将按普通历史规则清理。"
        : "Regular retention will apply to these clips.";
    public static string WidenHint => IsChinese ? "拉宽独立窗口即可使用分组侧栏" : "Widen the main window to show the group sidebar";
}
