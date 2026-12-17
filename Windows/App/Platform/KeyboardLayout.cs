using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OpenClipboard.Platform;

// Windows shortcuts use virtual keys. Provide a matching scan code to
// applications which also inspect the physical key (e.g. a web editor).
// Never use KEYEVENTF_SCANCODE: a layout change could turn V into punctuation.
internal static class KeyboardLayout
{
    private const uint ToKey = 1, ToCharacter = 2, ToScan = 4;

    internal static bool ForPaste(uint thread, out ushort control, out ushort paste)
    {
        var layout = GetKeyboardLayout(thread);
        control = paste = 0;
        return layout != IntPtr.Zero && Scan(0x11, layout, MapVirtualKeyExW, out control) &&
            Scan('V', layout, MapVirtualKeyExW, out paste) && control != paste;
    }

    internal static bool Scan(ushort key, IntPtr layout, Func<uint,uint,IntPtr,uint> map, out ushort scan)
    {
        scan = 0;
        uint code = map(key, ToScan, layout);
        if (code is 0 or > 0x7f || map(code, ToKey, layout) != key) return false;
        scan = (ushort)code;
        return true;
    }

    internal static string Display(string name) =>
        name.Length > 0 && name[name.Length - 1] is '[' or ']' or ',' or '/'
            ? Display(name, GetKeyboardLayout(0), MapVirtualKeyExW) : name;

    // OEM punctuation varies by layout. Leave dead keys untouched.
    // ToUnicode could mutate the user's current composition.
    internal static string Display(string name, IntPtr layout, Func<uint,uint,IntPtr,uint> map)
    {
        if (name.Length == 0 || layout == IntPtr.Zero) return name;
        uint vk = name[name.Length - 1] switch { '[' => 0xdb, ']' => 0xdd, ',' => 0xbc, '/' => 0xbf, _ => 0u };
        if (vk == 0) return name;
        uint raw = map(vk, ToCharacter, layout);
        if (raw is < 0x21 or > 0xffff) return name;
        char ch = (char)raw;
        if (char.IsWhiteSpace(ch) || char.IsControl(ch) || char.IsSurrogate(ch) ||
            char.GetUnicodeCategory(ch) is UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned) return name;
        return name.Substring(0, name.Length - 1) + char.ToUpperInvariant(ch);
    }

    [DllImport("user32")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32", ExactSpelling = true)] private static extern uint MapVirtualKeyExW(uint code, uint conversion, IntPtr layout);
}
