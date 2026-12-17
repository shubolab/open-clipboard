using System.Windows.Input;

namespace OpenClipboard.Core;

// Zero preserves the Shift behavior of profiles created before this preference existed.
internal enum TextModifier { Shift, Alt, Control, Off }

// Resolve the output at key-down, before a search, delayed clipboard read or
// focus transfer can change either the settings or Keyboard.Modifiers.
internal readonly struct PasteKeys(Preferences settings)
{
    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys Shift = ModifierKeys.Shift;
    internal bool Plain { get; } = settings.PlainText;
    internal ModifierKeys Digits { get; } = HotKeys.Modifier(settings.Numbers);
    internal ModifierKeys Switch { get; } = settings.FormatKey switch
    {
        TextModifier.Alt => ModifierKeys.Alt, TextModifier.Control => Ctrl,
        TextModifier.Off => ModifierKeys.None, _ => Shift
    };

    internal string Alternate => Plain ? Words.OriginalFormat : Words.PlainText;
    internal string Name => HotKeys.ModifierName(Switch);
    internal bool Shared => (Digits & Switch) != 0;
    internal string EnterHint => Switch != 0 ? Name + "+Enter" : Plain ? "" : "Shift+Enter";
    internal string CopyHint => Switch != 0 && Switch != Ctrl ? "Ctrl+" + Name + "+C" : Plain ? "" : "Ctrl+Shift+C";

    internal bool ForPointer(ModifierKeys mods) => Switch != 0 && mods == Switch ? !Plain : Plain;

    internal bool Enter(ModifierKeys mods, out bool plain)
    {
        plain = mods == Shift && Switch != Shift ? true : ForPointer(mods);
        return mods == 0 || mods == Shift || mods == Switch;
    }

    internal bool Copy(ModifierKeys mods, out bool plain)
    {
        // Ctrl+C always means the default, including when Ctrl itself switches formats.
        plain = Plain;
        if (mods == Ctrl) return true;
        if (mods != (Ctrl | Shift) && mods != (Ctrl | Switch)) return false;
        plain = mods == (Ctrl | Shift) && Switch != Shift || !Plain;
        return true;
    }

    internal bool Number(ModifierKeys mods, out bool plain)
    {
        // If the number chord already includes the format key, it always toggles.
        plain = (mods & Switch) != 0 ? !Plain : Plain;
        return mods == Digits || mods == (Digits | Switch);
    }

    internal bool Reserved(ModifierKeys mods, Key key) =>
        key == Key.C && Copy(mods, out _) || HotKeys.NumberIndex(key) >= 0 && Number(mods, out _);

    internal string DigitHint
    {
        get
        {
            string label = HotKeys.ModifierName(Digits);
            string format = Shared ? string.Format(Words.UsesQuickFormat, Alternate) : Switch != 0 ? string.Format(Words.UseFormat, Name, Alternate) : Words.DefaultFormat;
            return string.Format(Words.ShowNumbers, label) + (Words.IsChinese ? "" : " ") + format;
        }
    }
}
