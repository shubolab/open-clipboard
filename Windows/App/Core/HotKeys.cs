using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace OpenClipboard.Core;

internal enum NumberModifier { Alt, Control, ControlAlt }
internal enum GlobalAction { History, Plain, Pause, Pointer, ClearClipboard, ClearHistory, Inspector }

// WPF ModifierKeys and the Win32 MOD_* flags have the same low four bits.
// Persist canonical names, never a localized keyboard name or WPF enum number.
internal static class HotKeys
{
    public const string Default = "Ctrl + Alt + V";
    public static readonly string[] Options = [Default, "Ctrl + Alt + C", "Ctrl + Alt + Space", "Alt + Shift + V"];
    public static readonly GlobalAction[] Actions = [GlobalAction.History, GlobalAction.Plain, GlobalAction.Pause, GlobalAction.Pointer,
        GlobalAction.ClearClipboard, GlobalAction.ClearHistory, GlobalAction.Inspector];
    private const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
    private const ModifierKeys AllMods = CtrlAlt | ModifierKeys.Shift;
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
    private const ModifierKeys AltShift = ModifierKeys.Alt | ModifierKeys.Shift;

    public static string Label(GlobalAction action) => action switch
    {
        GlobalAction.History => "显示剪贴板历史",
        GlobalAction.Plain => "快速粘贴为纯文本",
        GlobalAction.Pause => "暂停或继续记录",
        GlobalAction.Pointer => "在鼠标旁显示",
        GlobalAction.ClearClipboard => "清空当前剪贴板",
        GlobalAction.Inspector => "打开剪贴板查看器",
        _ => "清空普通历史"
    };

    public static string Get(Preferences p, GlobalAction action) => action switch
    {
        GlobalAction.History => p.HotKey,
        GlobalAction.Plain => p.QuickKey,
        GlobalAction.Pause => p.PauseKey,
        GlobalAction.Pointer => p.PointerKey,
        GlobalAction.ClearClipboard => p.ClearClipboardKey,
        GlobalAction.Inspector => p.InspectorKey,
        _ => p.ClearHistoryKey
    };

    public static void Set(Preferences p, GlobalAction action, string key)
    {
        switch (action)
        {
            case GlobalAction.History: p.HotKey = key; break;
            case GlobalAction.Plain: p.QuickKey = key; break;
            case GlobalAction.Pause: p.PauseKey = key; break;
            case GlobalAction.Pointer: p.PointerKey = key; break;
            case GlobalAction.ClearClipboard: p.ClearClipboardKey = key; break;
            case GlobalAction.ClearHistory: p.ClearHistoryKey = key; break;
            case GlobalAction.Inspector: p.InspectorKey = key; break;
        }
    }

    public static ModifierKeys Modifier(NumberModifier value) => value switch
    {
        NumberModifier.Control => ModifierKeys.Control,
        NumberModifier.ControlAlt => CtrlAlt,
        _ => ModifierKeys.Alt
    };

    public static string ModifierName(ModifierKeys mods) => string.Join(" + ", new[]
    {
        (mods & ModifierKeys.Control) != 0 ? "Ctrl" : "",
        (mods & ModifierKeys.Alt) != 0 ? "Alt" : "",
        (mods & ModifierKeys.Shift) != 0 ? "Shift" : ""
    }.Where(k => k.Length != 0));

    public static int NumberIndex(Key key)
    {
        int digit = key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            _ => -1
        };
        return digit < 0 ? -1 : (digit + 9) % 10;
    }

    public static bool IsNumberCombo(NumberModifier setting, ModifierKeys mods) =>
        (mods & ~ModifierKeys.Shift) == Modifier(setting);

    public static bool Reserved(Preferences p, string name) =>
        TryParse(name, out var mods, out var key) && NumberIndex(key) >= 0 && IsNumberCombo(p.Numbers, mods);

    public static string Format(ModifierKeys mods, Key key)
    {
        if (mods is not (CtrlAlt or CtrlShift or AltShift or AllMods)) return "";
        if (key is not (>= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9
            or >= Key.F1 and <= Key.F11 or Key.Space)) return "";
        // Keep Windows, common editing, browser, accessibility and panel
        // combinations local to their applications.
        if (key is Key.F4 or Key.F10 || mods == CtrlShift &&
            (key == Key.Space || key is >= Key.A and <= Key.Z && "ABCDFGHILMNOPRSTVWXYZ".Contains(key.ToString()))) return "";
        string suffix = key is >= Key.D0 and <= Key.D9 ? (key - Key.D0).ToString() : key.ToString();
        return ModifierName(mods) + " + " + suffix;
    }

    public static bool TryParse(string? text, out ModifierKeys mods, out Key key) =>
        Parse(text, Format, out mods, out key);

    internal static bool Parse(string? text, Func<ModifierKeys, Key, string> format, out ModifierKeys mods, out Key key)
    {
        key = Key.None;
        mods = ModifierKeys.None;
        if (string.IsNullOrEmpty(text) || text!.Length > 40) return false;
        string[] parts = text.Split([" + "], StringSplitOptions.None);
        if (parts.Length > 4) return false;
        for (int i = 0; i < parts.Length - 1; ++i)
            mods |= parts[i] switch { "Alt" => ModifierKeys.Alt, "Ctrl" => ModifierKeys.Control,
                "Shift" => ModifierKeys.Shift, _ => ModifierKeys.None };
        string value = parts[parts.Length - 1];
        if (value.Length == 1 && value[0] is >= '0' and <= '9') key = Key.D0 + (value[0] - '0');
        else if (value == "[") key = Key.OemOpenBrackets;
        else if (value == "]") key = Key.OemCloseBrackets;
        else if (!Enum.TryParse(value, out key)) return false;
        return format(mods, key) == text;
    }

    public static string? Conflict(Preferences p, GlobalAction action, string value)
    {
        if (value == "" && action != GlobalAction.History) return null;
        if (!TryParse(value, out _, out _)) return "该组合受保护或不支持，请换一个组合。";
        if (Reserved(p, value)) return "此组合用于数字快选，请换键或修改快选修饰键。";
        if (PanelKeys.Owner(p, value) is { } local) return "已用于候选面板的「" + PanelKeys.Label(local) + "」。";
        foreach (var other in Actions)
            if (other != action && Get(p, other) == value) return "已用于「" + Label(other) + "」，请换一个组合。";
        return null;
    }

    public static void Normalize(Preferences p)
    {
        var assigned = new HashSet<string>();
        foreach (var action in Actions)
        {
            string? value = Get(p, action);
            if (!TryParse(value, out _, out _) || !assigned.Add(value))
            {
                value = action == GlobalAction.History ? Default : "";
                assigned.Add(value);
            }
            Set(p, action, value);
        }
    }
}
