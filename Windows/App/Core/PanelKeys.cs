using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace OpenClipboard.Core;

internal enum PanelAction { Previous, Next, Choose, Reset }

// These are local to the history browser. Never register them with Windows.
// Alternate bracket bindings follow the default only, so clearing or replacing
// a binding also retires the old alias.
internal static class PanelKeys
{
    internal static readonly PanelAction[] Actions = [PanelAction.Previous, PanelAction.Next, PanelAction.Choose, PanelAction.Reset];
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;

    internal static string Label(PanelAction action) => action switch
    {
        PanelAction.Previous => Words.PreviousGroup, PanelAction.Next => Words.NextGroup,
        PanelAction.Choose => Words.QuickGroup, _ => Words.ResetView
    };

    internal static string Default(PanelAction action) => action switch
    {
        PanelAction.Previous => "Ctrl + Shift + Tab", PanelAction.Next => "Ctrl + Tab",
        PanelAction.Choose => "", _ => "Ctrl + R"
    };

    internal static void KeepLegacyGroupShortcut(Preferences p)
    {
        if (p.PanelBindings?.ContainsKey(nameof(PanelAction.Choose)) != true)
            Set(p, PanelAction.Choose, "Ctrl + J");
    }

    internal static string Alias(PanelAction action) => action switch
    {
        PanelAction.Previous => "Ctrl + Shift + [", PanelAction.Next => "Ctrl + Shift + ]", _ => ""
    };

    internal static string Get(Preferences p, PanelAction action) =>
        p.PanelBindings != null && p.PanelBindings.TryGetValue(action.ToString(), out var name) ? name ?? "" : Default(action);

    internal static void Set(Preferences p, PanelAction action, string name)
    {
        if (name == Default(action))
        {
            p.PanelBindings?.Remove(action.ToString());
            if (p.PanelBindings?.Count == 0) p.PanelBindings = null;
        }
        else (p.PanelBindings ??= new Dictionary<string, string>())[action.ToString()] = name;
    }

    // Allow a small set of single-modifier bindings in the panel. Editing,
    // IME, system, history actions and ordinary typed characters keep priority.
    internal static string Format(ModifierKeys mods, Key key)
    {
        if (key is Key.F1 or Key.F4 or Key.F10 || (mods & ModifierKeys.Windows) != 0) return "";
        if (mods == ModifierKeys.None) return key is >= Key.F2 and <= Key.F11 && key != Key.F3 ? key.ToString() : "";
        if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) return "";
        if (key == Key.Tab) return mods is ModifierKeys.Control or CtrlShift ? HotKeys.ModifierName(mods) + " + Tab" : "";
        if (key is Key.OemOpenBrackets or Key.OemCloseBrackets)
            return HotKeys.ModifierName(mods) + " + " + (key == Key.OemOpenBrackets ? "[" : "]");
        if (mods is not (ModifierKeys.Control or ModifierKeys.Alt)) return HotKeys.Format(mods, key);
        if (key is >= Key.A and <= Key.Z)
        {
            if (mods == ModifierKeys.Control && "ABCDEFGHIMNOPSTVWXYZ".Contains(key.ToString())) return "";
        }
        else if (key is >= Key.D0 and <= Key.D9) return HotKeys.ModifierName(mods) + " + " + (key - Key.D0);
        else if (key is not (>= Key.NumPad0 and <= Key.NumPad9 or >= Key.F2 and <= Key.F11)) return "";
        return HotKeys.ModifierName(mods) + " + " + key;
    }

    private static bool Parse(string name, out ModifierKeys mods, out Key key) =>
        HotKeys.Parse(name, Format, out mods, out key);

    private static bool Reserved(Preferences p, ModifierKeys mods, Key key) =>
        p.PasteKeys.Reserved(mods, key) ||
        key is >= Key.D1 and <= Key.D3 && mods == (p.Numbers == NumberModifier.Control ? ModifierKeys.Alt : ModifierKeys.Control);

    internal static bool Reserved(Preferences p, string value) =>
        Parse(value, out var mods, out var key) && Reserved(p, mods, key);

    internal static string Active(Preferences p, PanelAction action)
    {
        string name = Get(p, action);
        return Reserved(p, name) ? "" : name;
    }

    internal static PanelAction? Owner(Preferences p, string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var action in Actions)
        {
            var key = Get(p, action);
            if (value == key || key == Default(action) && value == Alias(action)) return action;
        }
        return null;
    }

    internal static PanelAction? Resolve(Preferences p, ModifierKeys mods, Key key) =>
        Reserved(p, mods, key) ? null : Owner(p, Format(mods, key));

    internal static string? Conflict(Preferences p, PanelAction action, string value)
    {
        if (value == "") return null;
        if (!Parse(value, out var mods, out var key)) return Words.ReservedCombo;
        if (Reserved(p, mods, key)) return Words.PanelKeyConflict;
        foreach (var other in HotKeys.Actions)
            if (HotKeys.Get(p, other) == value) return Words.GlobalConflictPrefix + HotKeys.Label(other) + Words.KeyConflictEnd;
        foreach (var other in Actions)
        {
            if (other == action) continue;
            var assigned = Get(p, other);
            if (value == assigned || assigned == Default(other) && value == Alias(other) ||
                value == Default(action) && Alias(action) != "" && Alias(action) == assigned)
                return Words.ConflictPrefix + Label(other) + Words.ClearConflictSuffix;
        }
        return null;
    }

    internal static void Normalize(Preferences p)
    {
        if (p.PanelBindings == null) return;
        var occupied = new HashSet<string>(HotKeys.Actions.Select(a => HotKeys.Get(p, a)));
        var stored = p.PanelBindings;
        p.PanelBindings = null;
        foreach (var action in Actions)
        {
            string name = stored.TryGetValue(action.ToString(), out var value) && value != null &&
                (value == "" || Parse(value, out _, out _)) ? value : Default(action);
            if (name != "" && (!occupied.Add(name) || name == Default(action) && Alias(action) != "" && !occupied.Add(Alias(action))))
                name = "";
            Set(p, action, name);
        }
    }
}
