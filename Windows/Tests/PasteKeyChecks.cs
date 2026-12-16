using System;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPasteKeys(string path)
    {
        const ModifierKeys ctrl = ModifierKeys.Control, alt = ModifierKeys.Alt, shift = ModifierKeys.Shift;
        var p = new Preferences { FormatKey = (TextModifier)99 };
        p.Validate();
        Check(p.FormatKey == TextModifier.Shift, "unknown text modifier falls back to legacy Windows behavior");
        foreach (var (key, flag) in new[] { (TextModifier.Shift, shift), (TextModifier.Control, ctrl),
            (TextModifier.Alt, alt), (TextModifier.Off, ModifierKeys.None) })
        foreach (bool plain in new[] { false, true })
        {
            p.FormatKey = key;
            p.PlainText = plain;
            var action = p.PasteKeys;
            Check(action.Enter(0, out var text) && text == plain && action.ForPointer(0) == plain,
                "ordinary Enter and double-click respect default " + key);
            Check(action.Copy(ctrl, out text) && text == plain, "ordinary Ctrl+C always respects default " + key);
            Check(action.Enter(shift, out text) && text == (key != TextModifier.Shift || !plain),
                "Shift+Enter plain unless it toggles " + key);
            Check(action.Copy(ctrl | shift, out text) && text == (key != TextModifier.Shift || !plain),
                "Ctrl+Shift+C plain unless it toggles " + key);
            Check(!action.Enter(alt | ctrl, out _) && !action.Copy(alt, out _) && !action.Copy(alt | ctrl | shift, out _),
                "leave unrelated chords available");
            if (flag != 0)
                Check(action.Enter(flag, out text) && text != plain && action.ForPointer(flag) != plain &&
                    action.Copy(ctrl | flag, out text) && text == (flag == ctrl ? plain : !plain), "switch format " + key);
            else Check(!action.Enter(alt, out _) && !action.Enter(ctrl, out _) && !action.Copy(ctrl | alt, out _),
                "off neither steals other modifiers nor treats no modifier as a switch");
            foreach (var number in new[] { NumberModifier.Alt, NumberModifier.Control, NumberModifier.ControlAlt })
            {
                p.Numbers = number;
                action = p.PasteKeys;
                var digit = HotKeys.Modifier(number);
                bool shared = (digit & flag) != 0;
                Check(action.Shared == shared && action.Number(digit, out text) && text == (shared ? !plain : plain),
                    $"default digit format {key}/{number}");
                Check(action.Number(digit | flag, out text) && text == (flag == 0 ? plain : !plain),
                    $"alternate digit format {key}/{number}");
                Check(!action.Number(digit | ModifierKeys.Windows, out _) &&
                    !action.Number(ModifierKeys.None, out _), "do not intercept Win or unmodified digits");
                Check(PanelKeys.Reserved(p, HotKeys.ModifierName(digit | flag) + " + 8"), "panel reserves active digit chord");
            }
        }
        p = new Preferences { FormatKey = TextModifier.Alt, HotKey = "Ctrl + Alt + C", Numbers = NumberModifier.Control };
        using (var history = new History(path)) history.Save(p);
        using (var history = new History(path)) Check(history.Settings.FormatKey == TextModifier.Alt,
            "format modifier persists with settings");
        Check(HotKeys.Conflict(p, GlobalAction.Plain, "Ctrl + Alt + NumPad5") != null &&
            HotKeys.Conflict(p, GlobalAction.Plain, "Ctrl + Shift + NumPad5") == null &&
            PanelKeys.Conflict(p, PanelAction.Next, "Ctrl + Alt + 8") != null, "reserve only active alternate digits");
        Check(HotKeys.Reserved(p, "Ctrl + Alt + C") && PanelKeys.Reserved(p, "Ctrl + Alt + C") &&
            PanelKeys.Resolve(p, ctrl | alt, Key.C) == null, "alternate copy preempts panel or global actions");
        using var active = new ShortcutBindings((_, _, _) => true, _ => { });
        Check(active.Apply(p) && active[GlobalAction.History] == HotKeys.Default && !active.NeedsRetry(p),
            "temporarily avoid the copy chord, don't spin a retry");
        var restore = p.Clone();
        restore.FormatKey = TextModifier.Off;
        Check(active.Apply(restore, p) && active[GlobalAction.History] == p.HotKey &&
            !HotKeys.Reserved(restore, "Ctrl + Alt + NumPad5"), "turning off the modifier restores other actions");
        PanelKeys.Set(restore, PanelAction.Next, "Ctrl + Alt + 5");
        Check(PanelKeys.Resolve(restore, ctrl | alt, Key.D5) == PanelAction.Next, "released local alternate key works");
        restore.FormatKey = TextModifier.Alt;
        Check(PanelKeys.Active(restore, PanelAction.Next) == "" && PanelKeys.Get(restore, PanelAction.Next) != "",
            "switching the modifier keeps the assignment while paused");
    }
}
