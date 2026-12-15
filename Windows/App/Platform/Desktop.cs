using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class Desktop : IDisposable
{
    private readonly HwndSource source;
    private readonly IntPtr handle;
    private int hotKeyId;
    public string Shortcut { get; private set; } = "";
    public event Action? Toggle;
    public event Action<uint>? Changed;
    public event Action? ThemeChanged;

    public Desktop(IntPtr window)
    {
        handle = window;
        source = HwndSource.FromHwnd(window);
        source.AddHook(Message);
        if (!AddClipboardFormatListener(window)) throw new Win32Exception();
        int preference = 2;
        try { DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int)); }
        catch (DllNotFoundException) { }
    }

    public bool Register(string key)
    {
        if (key == Shortcut) return true;
        int next = hotKeyId == 1 ? 2 : 1;
        uint modifiers = key.StartsWith("Alt", StringComparison.Ordinal) ? 0x0005u : 0x0003u;
        uint vk = key.EndsWith("Space", StringComparison.Ordinal) ? 0x20u : key[key.Length - 1];
        if (!RegisterHotKey(handle, next, modifiers | 0x4000, vk)) return false;
        if (hotKeyId != 0) UnregisterHotKey(handle, hotKeyId);
        hotKeyId = next;
        Shortcut = key;
        return true;
    }

    private IntPtr Message(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0312 when wParam.ToInt32() == hotKeyId:
                handled = true;
                Toggle?.Invoke();
                break;
            case 0x031D:
                Changed?.Invoke(SystemClipboard.Sequence);
                break;
            case 0x001A:
                ThemeChanged?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (hotKeyId != 0) UnregisterHotKey(handle, hotKeyId);
        RemoveClipboardFormatListener(handle);
        source.RemoveHook(Message);
    }

    internal static IntPtr Foreground => GetForegroundWindow();

    public static bool IsTarget(IntPtr target, IntPtr panel)
    {
        if (target == IntPtr.Zero || target == panel || !IsWindowVisible(target)) return false;
        SystemClipboard.GetWindowThreadProcessId(target, out uint process);
        return process != 0 && process != GetCurrentProcessId() && target != GetShellWindow();
    }

    public static async Task<bool> Paste(IntPtr target, uint processId, uint sequence, CancellationToken token)
    {
        if (token.IsCancellationRequested || !IsTarget(target, IntPtr.Zero) || sequence != SystemClipboard.Sequence) return false;
        SystemClipboard.GetWindowThreadProcessId(target, out uint process);
        if (process != processId) return false;
        if (Foreground != target && !SetForegroundWindow(target)) return false;
        for (int attempt = 0; attempt < 25; attempt++)
        {
            await Task.Delay(16);
            if (token.IsCancellationRequested || sequence != SystemClipboard.Sequence ||
                (Foreground != IntPtr.Zero && Foreground != target)) return false;

            if (Foreground != target || Held(0x10) || Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C)) continue;
            SystemClipboard.GetWindowThreadProcessId(target, out process);
            if (processId != process || Foreground != target) return false;
            var keys = new[] { Key(0x11), Key(0x56), Key(0x56, true), Key(0x11, true) };
            return SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) == keys.Length;
        }
        return false;
    }

    private static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    // INPUT is sized by its largest union member (MOUSEINPUT), even when
    // injecting a keyboard event. The union starts on a pointer boundary.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint type; public InputUnion data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public Keyboard keyboard;
        [FieldOffset(0)] public Mouse mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Keyboard { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Mouse { public int x, y; public uint data, flags, time; public UIntPtr extra; }

    private static Input Key(ushort vk, bool released = false) => new()
    {
        type = 1, data = new InputUnion { keyboard = new Keyboard { vk = vk, flags = released ? 2u : 0u } }
    };

    [DllImport("user32", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr handle, int id);
    [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern IntPtr GetShellWindow();
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32")] private static extern uint GetCurrentProcessId();
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
