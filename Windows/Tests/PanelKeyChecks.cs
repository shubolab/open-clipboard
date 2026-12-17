using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPanelKeys(string path)
    {
        CheckLayoutKeys();
        const ModifierKeys ctrl = ModifierKeys.Control, alt = ModifierKeys.Alt, shift = ModifierKeys.Shift;
        var p = new Preferences();
        PanelAction? Resolve(ModifierKeys mods, Key key) => PanelKeys.Resolve(p, mods, key);
        Check(Resolve(ctrl, Key.Tab) == PanelAction.Next && Resolve(ctrl | shift, Key.Tab) == PanelAction.Previous &&
            Resolve(ctrl | shift, Key.OemCloseBrackets) == PanelAction.Next && Resolve(ctrl | shift, Key.OemOpenBrackets) == PanelAction.Previous &&
            Resolve(ctrl, Key.J) == null && Resolve(ctrl, Key.R) == PanelAction.Reset, "Windows local defaults and aliases");
        using (var db = new History(path))
            Check(PanelKeys.Get(db.Settings, PanelAction.Choose) == "", "new profile leaves picker unassigned");
        using (var db = new History(path))
            Check(PanelKeys.Get(db.Settings, PanelAction.Choose) == "", "reopening does not restore obsolete default");
        foreach (string? old in new string?[] { null, "", "Alt + J" })
        {
            string json = old == null ? "{}" :
                "{\"PanelBindings\":[{\"Key\":\"Choose\",\"Value\":\"" + old + "\"}]}";
            using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var prefs = (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(bytes);
            prefs.Validate();
            Check(PanelKeys.Get(prefs, PanelAction.Choose) == (old ?? "Ctrl + J"), "migrate legacy picker binding");
            using (var db = new History(path)) db.Save(prefs);
            using (var db = new History(path))
            {
                Check(PanelKeys.Get(db.Settings, PanelAction.Choose) == (old ?? "Ctrl + J"), "keep assigned or cleared after upgrade");
                var cleared = db.Settings.Clone();
                PanelKeys.Set(cleared, PanelAction.Choose, "");
                db.Save(cleared);
            }
            using (var db = new History(path))
                Check(PanelKeys.Get(db.Settings, PanelAction.Choose) == "", "clear after migration survives reopening");
        }
        Check(PanelKeys.Conflict(p, PanelAction.Reset, "Ctrl + J") == null, "unclaimed chord is available for other actions");
        PanelKeys.Set(p, PanelAction.Choose, "Ctrl + J");
        foreach (var value in new[] { "Ctrl + C", "Ctrl + Shift + C", "Ctrl + Shift + V", "Ctrl + X", "Ctrl + Z", "Ctrl + A",
            "Ctrl + Shift + Space", "Ctrl + F", "Ctrl + E", "Ctrl + P", "Ctrl + S", "Ctrl + Shift + N", "Ctrl + ,", "Ctrl + Delete",
            "Ctrl + Shift + I", "Alt + Space", "Alt + Tab", "Alt + F4", "Windows + J", "Shift + J", "J", "F1", "F10",
            "F12", "Ctrl + Alt + V", "Alt + 0", "Alt + Shift + NumPad1", "Ctrl + 1", "Ctrl + J", "Ctrl + Shift + ]",
            "Ctrl + Shift + Tab", "Ctrl + Ctrl + J", "Alt + Ctrl + H", "Ctrl + 73", "Shift + 1" })
            Check(PanelKeys.Conflict(p, PanelAction.Reset, value) != null, "protect active bindings " + value);
        foreach (var value in new[] { "Ctrl + K", "Alt + J", "F6", "Ctrl + [", "Alt + Shift + ]", "Ctrl + Alt + Shift + B",
            "Ctrl + 9", "Ctrl + NumPad3", "Ctrl + Alt + D", "" })
            Check(PanelKeys.Conflict(p, PanelAction.Reset, value) == null, "valid local shortcut " + value);
        PanelKeys.Set(p, PanelAction.Next, "");
        Check(Resolve(ctrl, Key.Tab) == null && Resolve(ctrl | shift, Key.OemCloseBrackets) == null, "clearing disables alternate chord");
        PanelKeys.Set(p, PanelAction.Previous, "Alt + J");
        PanelKeys.Set(p, PanelAction.Choose, "Ctrl + Alt + C");
        PanelKeys.Set(p, PanelAction.Reset, "Ctrl + 9");
        Check(Resolve(alt, Key.J) == PanelAction.Previous && Resolve(ctrl | shift, Key.OemOpenBrackets) == null &&
            Resolve(ctrl, Key.R) == null && Resolve(ctrl, Key.D9) == PanelAction.Reset, "remapping removes all old bindings");
        var changed = p.Clone();
        PanelKeys.Set(changed, PanelAction.Next, "Ctrl + Tab");
        Check(Resolve(ctrl, Key.Tab) == null && PanelKeys.Resolve(changed, ctrl, Key.Tab) == PanelAction.Next,
            "editing preferences does not change original");
        Check(HotKeys.Conflict(p, GlobalAction.Pause, "Ctrl + Alt + C") != null &&
            PanelKeys.Conflict(p, PanelAction.Reset, "Alt + J") != null, "reject conflict in either direction");
        using var bindings = new ShortcutBindings((_, _, vk) => vk != 'V', _ => { });
        Check(bindings.Apply(p) && bindings[GlobalAction.History] == "Ctrl + Alt + Space", "fallback skips local keys");
        p.Numbers = NumberModifier.Control;
        Check(Resolve(ctrl, Key.D9) == null && PanelKeys.Get(p, PanelAction.Reset) == "Ctrl + 9" &&
            PanelKeys.Active(p, PanelAction.Reset) == "", "suspend local digit chord");
        using (var store = new History(path)) store.Save(p);
        using (var store = new History(path))
        {
            p = store.Settings.Clone();
            Check(Resolve(alt, Key.J) == PanelAction.Previous && Resolve(ctrl, Key.Tab) == null &&
                Resolve(ctrl | alt, Key.C) == PanelAction.Choose && Resolve(ctrl, Key.D9) == null, "persist overrides and suspension");
            p.Numbers = NumberModifier.Alt;
            Check(Resolve(ctrl, Key.D9) == PanelAction.Reset, "reclaim suspended digit");
        }
        p.PanelBindings = new Dictionary<string, string> { ["Previous"] = "Ctrl + Alt + V", ["Next"] = "x",
            ["Choose"] = "Ctrl + Tab", ["future"] = "Ctrl + R", ["Reset"] = null! };
        p.Validate();
        Check(Resolve(ctrl | alt, Key.V) == null && Resolve(ctrl, Key.Tab) == PanelAction.Next && Resolve(ctrl, Key.R) == PanelAction.Reset &&
            PanelKeys.Get(p, PanelAction.Choose) == "" && p.PanelBindings?.Count == 1, "normalize conflicting or malformed legacy input");
        foreach (var action in PanelKeys.Actions) PanelKeys.Set(p, action, PanelKeys.Default(action));
        Check(p.PanelBindings == null && Resolve(ctrl, Key.J) == null, "restore all defaults");
    }
}
