namespace OpenClipboard;

public static partial class Words
{
    public static string CustomizeTools => IsChinese ? "自定工具栏…" : "Customize toolbar…";
    public static string ToolPalette => IsChinese ? "自定工具栏" : "Customize toolbar";
    public static string CurrentEditorOnly => IsChinese ? "仅此窗口" : "This window only";
    public static string ArrangeTools => IsChinese ? "拖动排序，空格切换显示，Alt + ↑ / ↓ 移动" : "Drag to reorder, Space to toggle, Alt + ↑ / ↓ to move";
    public static string FormatSwitch => IsChinese ? "切换文本格式" : "Text mode";
    public static string FontControls => IsChinese ? "字体与字号" : "Font and size";
    public static string EmphasisControls => IsChinese ? "文字样式" : "Text styles";
    public static string ColorControls => IsChinese ? "颜色与高亮" : "Color and highlight";
    public static string UndoControls => IsChinese ? "撤销与重做" : "Undo and redo";
    public static string FixedSpacing => IsChinese ? "固定间距" : "Fixed space";
    public static string FlexibleSpacing => IsChinese ? "弹性间距" : "Flexible space";
    public static string MoveTitleSave => IsChinese ? "按 ← 或 → 在标题栏和工具栏之间移动保存按钮" : "Use ← or → to move Save between the title bar and toolbar";
    public static string TitleBarSave => IsChinese ? "放在标题栏" : "In title bar";
    public static string ToolFind => IsChinese ? "查找" : "Find";
    public static string ToolSaveHint => IsChinese ? "隐藏保存按钮后仍可按 Ctrl + S" : "Ctrl + S still saves when the button is hidden";
    public static string ToolRichOnly => IsChinese ? "富文本" : "Rich text";
}
