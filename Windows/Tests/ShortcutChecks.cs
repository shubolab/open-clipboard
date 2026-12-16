using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckShortcuts(string path)
    {
        CheckPasteKeys(path);
        foreach (var value in HotKeys.Options)
            Check(HotKeys.TryParse(value, out var mods, out var key) && value == HotKeys.Format(mods, key), "legacy binding " + value);
        foreach (var bad in new string?[] { null, "", "Ctrl + V", "Alt + F4", "Ctrl + Shift + V", "Ctrl + Shift + C",
            "Ctrl + Alt + F12", "Ctrl + Alt + Windows", "Ctrl + Ctrl + V", "Alt + Ctrl + V", "Ctrl + Shift + O",
            "Ctrl + Alt + 68", "Ctrl + Alt + D4", "Ctrl + Alt + Shift + none", "Ctrl + Alt + Delete" })
            Check(!HotKeys.TryParse(bad, out _, out _), "no malformed or protected binding " + bad);

        var p = new Preferences { PauseKey = "Ctrl + Alt + 0", QuickKey = "Ctrl + Alt + Shift + V",
            PointerKey = "Ctrl + Alt + Shift + NumPad2", QuickFromView = true };
        Check(HotKeys.Conflict(p, GlobalAction.History, p.QuickKey) != null, "reject duplicate key");
        Check(HotKeys.Conflict(p, GlobalAction.Plain, "Alt + Shift + 9") != null, "reserve alternate digit");
        Check(HotKeys.Conflict(p, GlobalAction.Plain, "Alt + Shift + NumPad0") != null, "reserve alternate keypad zero");
        Check(HotKeys.Conflict(p, GlobalAction.Plain, "Ctrl + Alt + Shift + 7") == null, "other numbers available");
        Check(HotKeys.NumberIndex(Key.D1) == 0 && HotKeys.NumberIndex(Key.NumPad9) == 8 &&
            HotKeys.NumberIndex(Key.D0) == 9 && HotKeys.NumberIndex(Key.NumPad0) == 9 &&
            HotKeys.NumberIndex(Key.V) == -1, "top and keypad digits");
        using (var history = new History(path)) history.Save(p);
        using (var history = new History(path))
            Check(history.Settings.QuickFromView && HotKeys.Actions.All(a => HotKeys.Get(p, a) == HotKeys.Get(history.Settings, a)),
                "independent shortcut persistence");
        var legacy = new Preferences { QuickKey = null!, HotKey = "Ctrl + V", PauseKey = HotKeys.Default, Numbers = (NumberModifier)57 };
        legacy.Validate();
        Check(legacy.QuickKey == "" && legacy.PauseKey == "" && legacy.HotKey == HotKeys.Default &&
            legacy.Numbers == NumberModifier.Alt, "legacy and invalid keys repaired");

        var used = new Dictionary<int, uint>();
        uint blocked = ('V' << 16) | 3;
        using var bindings = new ShortcutBindings((id, mod, key) =>
        {
            if ((mod & 0x4000) == 0) throw new Exception("missing MOD_NOREPEAT");
            uint msg = (key << 16) | (mod & 7);
            if (msg == blocked || used.ContainsValue(msg)) return false;
            used.Add(id, msg);
            return true;
        }, id => used.Remove(id));
        Check(bindings.Apply(p) && bindings[GlobalAction.History] == HotKeys.Options[1] &&
            bindings.NeedsRetry(p) && used.Count == 4, "fallback without losing optional actions");
        var fallback = used.Single(pair => pair.Value == ('C' << 16 | 3));
        Check(bindings.Resolve(fallback.Key, fallback.Value) == GlobalAction.History &&
            bindings.Resolve(fallback.Key, blocked) == null, "ignore mismatched WM_HOTKEY");
        blocked = 0;
        Check(bindings.Apply(p) && !bindings.NeedsRetry(p) && used.Count == 4 &&
            bindings.Resolve(fallback.Key, fallback.Value) == null, "recover preferred and drop stale messages");
        var change = p.Clone();
        change.HotKey = "Ctrl + Alt + B";
        change.QuickKey = "Ctrl + Alt + Q";
        blocked = ('Q' << 16) | 3;
        Check(!bindings.Apply(change, p) && used.Count == 4 && bindings[GlobalAction.History] == p.HotKey &&
            bindings[GlobalAction.Plain] == p.QuickKey, "roll back partial registration");
        change = p.Clone();
        change.Numbers = NumberModifier.ControlAlt;
        Check(bindings.Apply(change, p) && used.Count == 2 && !bindings.NeedsRetry(change)
            && bindings[GlobalAction.Pause] == "" && bindings[GlobalAction.Pointer] == "", "numbers preempt all overlapping globals");
        Check(bindings.Apply(p, change) && used.Count == 4, "recover after digit setting changes");
        change = p.Clone();
        change.QuickKey = "";
        Check(bindings.Apply(change, p) && used.Count == 3 && bindings[GlobalAction.Plain] == "", "clear optional action");
        bindings.Dispose();
        Check(used.Count == 0, "release all shortcuts");
    }
}
