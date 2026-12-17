namespace OpenClipboard;

public static partial class Words
{
    public static string FloatingTitle => IsChinese ? "浮窗标题栏" : "Panel title bar";
    public static string BothButtons => IsChinese ? "同时显示" : "Both";
    public static string WindowButton => IsChinese ? "独立窗口" : "Window";
    public static string PinButton => IsChinese ? "图钉" : "Pin";
    public static string WindowButtonHelp => IsChinese
        ? "右键齿轮可固定浮窗。固定后，图钉会临时代替独立窗口按钮，方便取消固定。"
        : "Right-click Settings to keep the panel open. The pin replaces the window button until you unpin.";
    public static string PinButtonHelp => IsChinese
        ? "点图钉可连续粘贴。按 Ctrl + Shift + Space 或右键齿轮打开独立窗口。"
        : "Pin the panel to paste repeatedly. Press Ctrl + Shift + Space or right-click Settings for the main window.";
    public static string BothButtonsHelp => IsChinese
        ? "在浮窗里可以打开独立窗口，也可以点图钉保持浮窗打开。"
        : "Open the main window or pin the panel to keep it open.";
    public static string ShowTray => IsChinese ? "显示系统托盘图标" : "Show the system tray icon";
    public static string TrayActiveHelp => IsChinese
        ? "右键可暂停记录或打开工具。暂停后图标变为琥珀色。"
        : "Right-click to pause recording or open tools. The icon turns amber while paused.";
    public static string TrayHiddenHelp => IsChinese
        ? "应用仍在后台运行。按 {0} 或重新打开应用进入历史。"
        : "The app keeps running in the background. Use {0} or reopen the app to see history.";
    public static string TrayFallbackHelp => IsChinese
        ? "当前历史快捷键不可用，暂时显示图标。快捷键恢复后会自动隐藏。"
        : "The chosen shortcut is unavailable. The icon stays visible until the shortcut works again.";
    public static string TrayPositionChange => IsChinese
        ? "隐藏图标时，「任务栏旁」会改为「鼠标旁」。"
        : "Hiding the icon moves the panel from the taskbar to the pointer.";
    public static string HideBackgroundTip => IsChinese ? "隐藏窗口  Esc" : "Hide window  Esc";
    public static string RecallWithoutTray => IsChinese
        ? "历史快捷键优先唤回独立窗口。按 Ctrl + Shift + Space 切回浮窗粘贴。"
        : "The history shortcut recalls the main window. Press Ctrl + Shift + Space to return to the panel for pasting.";
    public static string CaptureKeys => IsChinese
        ? "也可在历史面板右键点击齿轮暂停或继续记录。"
        : "You can also right-click Settings in history to pause or resume recording.";
    public static string WelcomePanelResume => IsChinese
        ? "在「设置 → 隐私」中继续记录，或先试用示例。"
        : "Resume in Settings → Privacy, or try the samples first.";
}
