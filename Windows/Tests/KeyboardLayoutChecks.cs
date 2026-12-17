using System;
using System.Runtime.InteropServices;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    [DllImport("user32")] private static extern int GetKeyboardLayoutList(int capacity, [Out] IntPtr[] layouts);
    [DllImport("user32", ExactSpelling = true)] private static extern uint MapVirtualKeyExW(uint code, uint mode, IntPtr layout);

    private static void CheckLayoutKeys()
    {
        Check(KeyboardLayout.ForPaste(0, out ushort control, out ushort paste) &&
            control != 0 && paste != 0 && paste != control, "current keyboard maps Ctrl and V");
        var layouts = new IntPtr[128];
        int count = GetKeyboardLayoutList(layouts.Length, layouts);
        int mapped = 0;
        for (int i = 0; i < count; i++)
        {
            if (!KeyboardLayout.Scan('V', layouts[i], MapVirtualKeyExW, out ushort v)) continue;
            Check(MapVirtualKeyExW(v, 1, layouts[i]) == 'V', "active layout round trip");
            ++mapped;
        }
        Check(mapped > 0, "checked an active layout without changing the input language");
        Console.WriteLine($"Ctrl+V keyboard scans {control:X2}/{paste:X2}, V mapped on {mapped}/{count} loaded layouts");
        IntPtr fake = new(7);
        uint Map(uint key, uint mode, IntPtr layout)
        {
            Check(layout == fake, "use the target application layout");
            return (key, mode) switch
            {
                ('V', 4) => 0x34, (0x34, 1) => 'V', // ANSI period position on Dvorak
                (0xdb, 2) => 'ü', (0xdd, 2) => '+', (0xbf, 2) => ':', (0xbc, 2) => '，',
                _ => throw new InvalidOperationException()
            };
        }
        Check(KeyboardLayout.Scan('V', fake, Map, out ushort position) && position == 0x34,
            "V can be on a different physical key");
        Check(!KeyboardLayout.Scan('V', fake, (_, mode, _) => mode == 4 ? 0x34u : '.', out var conflict) && conflict == 0,
            "never inject a different command on an inconsistent mapping");
        foreach (uint code in new uint[] { 0, 0xe01d, 0xe100, 0x10000034, 0x80, 0x100 })
            Check(!KeyboardLayout.Scan('V', fake, (_, _, _) => code, out var bad) && bad == 0, "unsupported scan");
        Check(KeyboardLayout.Display("Alt+[", fake, Map) == "Alt+Ü" &&
            KeyboardLayout.Display("Ctrl + Shift + ]", fake, Map) == "Ctrl + Shift + +" &&
            KeyboardLayout.Display("Ctrl+,", fake, Map) == "Ctrl+，" &&
            KeyboardLayout.Display("Ctrl + /", fake, Map) == "Ctrl + :", "OEM punctuation follows active input language");
        foreach (string binding in new[] { "", "Ctrl + Shift + Tab", "Ctrl+R", "Alt + J", "Ctrl+Alt+V", "Ctrl+1", "F9" })
            Check(KeyboardLayout.Display(binding, fake, Map) == binding, "logical keys stay stable");
        foreach (uint invalid in new uint[] { 0, 0x8000005e, '\n', ' ', 0x200d, 0xd800, 0xffff })
            Check(KeyboardLayout.Display("Ctrl + ]", fake, (_, _, _) => invalid) == "Ctrl + ]",
                "dead and unprintable keys retain the canonical shortcut");
    }
}
