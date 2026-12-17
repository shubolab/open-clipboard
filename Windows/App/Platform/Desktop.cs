using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class Desktop : IDisposable
{
    private readonly HwndSource source;
    private readonly IntPtr handle;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    internal ClipboardWatch Watch { get; }
    internal ShortcutBindings Bindings { get; }
    public string Shortcut => Bindings[GlobalAction.History];
    public event Action<GlobalAction>? ShortcutPressed;
    public event Action<uint>? Changed;
    public event Action? ThemeChanged;
    internal event Action? KeyboardLayoutChanged;
    public event Action? TimeChanged;
    public event Action<IntPtr>? Activating;
    public event Action? Resized;
    public event Action? Moved;
    internal event Func<bool, bool>? SettingsKey;
    private bool resizing, moving;

    public Desktop(IntPtr window, bool listen = true)
    {
        handle = window;
        Bindings = new ShortcutBindings((id, mods, key) => RegisterHotKey(handle, id, mods, key),
            id => UnregisterHotKey(handle, id));
        source = HwndSource.FromHwnd(window);
        source.AddHook(Message);
        uint current = SystemClipboard.Sequence;
        Watch = new ClipboardWatch(listen && AddClipboardFormatListener(window), current);
        timer.Tick += Tick;
        Schedule();
        ComponentDispatcher.ThreadFilterMessage += FilterSettings;
        int preference = 2;
        try { DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int)); }
        catch (DllNotFoundException) { }
    }

    internal void Configure(Preferences prefs)
    {
        Watch.Configure(prefs.Watch, prefs.Paused, SystemClipboard.Sequence);
        Schedule();
    }

    private void Schedule()
    {
        int interval = Watch.Milliseconds;
        if (interval == 0) { if (timer.IsEnabled) timer.Stop(); return; }
        var duration = TimeSpan.FromMilliseconds(interval);
        if (timer.Interval != duration) timer.Interval = duration;
        if (!timer.IsEnabled) timer.Start();
    }

    private void Tick(object? sender, EventArgs args) => CheckNow(true);

    internal void CheckNow(bool tick = false)
    {
        uint sequence = SystemClipboard.Sequence;
        bool changed = Watch.Observe(sequence, tick);
        Schedule();
        if (changed) Changed?.Invoke(sequence);
    }

    internal void Acknowledge(uint sequence)
    {
        Watch.Observe(sequence);
        Schedule();
    }

    // A Chinese input method may translate comma before WPF routes PreviewKeyDown.
    // Check just the literal shortcut on our own HWND. Never reinterpret an IME
    // message, a composed character or input intended for an editor or another app.
    private void FilterSettings(ref MSG msg, ref bool handled)
    {
        const int keyDown = 0x0100, comma = 0xBC;
        if (handled || msg.hwnd != handle || msg.message != keyDown || msg.wParam != (IntPtr)comma ||
            System.Windows.Input.Keyboard.Modifiers != ModifierKeys.Control) return;
        bool repeat = (msg.lParam.ToInt64() & (1L << 30)) != 0;
        if (SettingsKey?.Invoke(repeat) == true) handled = true;
    }

    private IntPtr Message(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0216) moving = true; // WM_MOVING during user placement only
        if (PanelPlacement.ResizeComplete(message, ref resizing)) Resized?.Invoke();
        else if (message == 0x0232 && moving) Moved?.Invoke();
        if (message == 0x0232) moving = false;
        switch (message)
        {
            case 0x0051: // WM_INPUTLANGCHANGE
                KeyboardLayoutChanged?.Invoke();
                break;
            case 0x0021: // WM_MOUSEACTIVATE, before the previous control loses focus.
                Activating?.Invoke(Foreground);
                break;
            case 0x0006 when (wParam.ToInt64() & 0xffff) != 0 && lParam != IntPtr.Zero:
                // WM_ACTIVATE supplies the previous window for keyboard activation.
                Activating?.Invoke(lParam);
                break;
            case 0x0312 when Bindings.Resolve(wParam.ToInt32(), unchecked((uint)lParam.ToInt64()) & ~0x4000u) is { } action:
                handled = true;
                ShortcutPressed?.Invoke(action);
                break;
            case 0x031D:
                // Some owners flush several formats before we pump the queue.
                // These notifications all refer to the same final clipboard.
                CheckNow();
                break;
            case 0x001E: // WM_TIMECHANGE, including a switch of the Windows time zone
                TimeChanged?.Invoke();
                break;
            case 0x001A:
                ThemeChanged?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        ComponentDispatcher.ThreadFilterMessage -= FilterSettings;
        Bindings.Dispose();
        timer.Stop();
        timer.Tick -= Tick;
        if (Watch.Registered) RemoveClipboardFormatListener(handle);
        source.RemoveHook(Message);
    }

    internal static IntPtr Foreground => GetForegroundWindow();

    // OLE holds mouse capture in the dragging UI thread. Some providers
    // relinquish it just before Drop, so remember this at DragEnter. Never
    // attribute an unattributed drop to the receiving panel process.
    internal static string DraggingProcess()
    {
        var gui = new GuiThreadInfo { size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        IntPtr source = GetGUIThreadInfo(0, ref gui) && gui.capture != IntPtr.Zero ? gui.capture : Foreground;
        if (source == IntPtr.Zero || SystemClipboard.GetWindowThreadProcessId(source, out uint id) == 0 ||
            id == GetCurrentProcessId()) return "";
        return SystemClipboard.ProcessName(source);
    }

    public static bool IsTarget(IntPtr target, IntPtr panel)
    {
        if (target == IntPtr.Zero || target == panel || !IsWindowVisible(target) ||
            IsIconic(target) || !IsWindowEnabled(target) || target == GetShellWindow()) return false;
        SystemClipboard.GetWindowThreadProcessId(target, out uint process);
        if (process == 0 || process == GetCurrentProcessId()) return false;
        var name = new StringBuilder(128);
        if (GetClassName(target, name, name.Capacity) == 0) return false;
        return name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "WorkerW" or "Progman" or "#32768");
    }

    internal sealed class Destination : IWordPasteTarget
    {
        public IntPtr Handle { get; }
        private readonly uint process, thread;
        private readonly IntPtr control;
        private readonly bool word;

        private Destination(IntPtr window)
        {
            Handle = window;
            thread = SystemClipboard.GetWindowThreadProcessId(window, out process);
            control = Foreground == window ? FocusedControl(thread) : IntPtr.Zero;
            word = WordPane() && SystemClipboard.ProcessName(window).Equals("WINWORD", StringComparison.OrdinalIgnoreCase);
        }

        public static Destination? Capture(IntPtr window, IntPtr panel) =>
            IsTarget(window, panel) ? new Destination(window) : null;

        private static IntPtr FocusedControl(uint id)
        {
            var info = new GuiThreadInfo { size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            return GetGUIThreadInfo(id, ref info) ? info.focus : IntPtr.Zero;
        }

        public bool Available => thread != 0 && process != 0 && IsTarget(Handle, IntPtr.Zero) &&
            SystemClipboard.GetWindowThreadProcessId(Handle, out uint pid) == thread && pid == process;

        // The innermost Word document window is _WwG. Reject the ribbon,
        // Find, dialogs and panes from other windows of the same process.
        // https://learn.microsoft.com/windows/win32/api/oleacc/nf-oleacc-accessibleobjectfromwindow
        private bool WordPane()
        {
            if (control == IntPtr.Zero || !IsChild(Handle, control) || !IsWindowVisible(control) ||
                !IsWindowEnabled(control) || SystemClipboard.GetWindowThreadProcessId(control, out uint pid) != thread ||
                pid != process) return false;
            var name = new StringBuilder(64);
            return GetClassName(control, name, name.Capacity) > 0 && name.ToString() == "_WwG";
        }

        public bool WordDocument => word && Available && WordPane();

        internal bool StillFocused => Foreground == Handle && Available &&
            (control == IntPtr.Zero || FocusedControl(thread) == control);

        public bool CanStart(IntPtr panel) => Foreground == panel && Available;

        // Compare timestamps for equality only. GetLastInputInfo can go
        // backwards, and two fields in a browser can share a single HWND.
        private static uint? InputStamp()
        {
            var info = new LastInput { size = Marshal.SizeOf(typeof(LastInput)) };
            return GetLastInputInfo(ref info) ? info.time : null;
        }

        public Func<bool> TrackInput()
        {
            IntPtr focus = FocusedControl(thread);
            uint? input = InputStamp();
            return () => input.HasValue && focus != IntPtr.Zero && input == InputStamp()
                && StillFocused && focus == FocusedControl(thread);
        }

        public Task WaitBetweenChecks(CancellationToken token) => Task.Delay(40, token);

        public Task<PasteOutcome> Deliver(IntPtr panel, uint sequence, bool automatic, CancellationToken token,
            bool direct = false, Func<bool>? uninterrupted = null) =>
            PasteDelivery.Complete(new Events(this, panel, sequence, direct, uninterrupted), automatic, token);

        // Recheck the document *after* Ctrl+V. Never queue Enter along
        // with paste: a modal dialog or user action can intervene.
        public Task<PasteOutcome> Paragraph(IntPtr panel, uint sequence, CancellationToken token, Func<bool> uninterrupted) =>
            PasteDelivery.Complete(new Events(this, panel, sequence, true,
                () => WordDocument && StillFocused && uninterrupted(), paragraph: true), true, token);

        private sealed class Events(Destination target, IntPtr panel, uint sequence, bool direct,
            Func<bool>? uninterrupted, bool paragraph = false) : IPasteEvents
        {
            public bool IsCurrent => target.Available && SystemClipboard.OwnedBy(panel) && SystemClipboard.Sequence == sequence;
            public PasteFocus Focus
            {
                get
                {
                    if (uninterrupted?.Invoke() == false) return PasteFocus.Other;
                    IntPtr current = Foreground;
                    if (current == IntPtr.Zero) return PasteFocus.None;
                    if (current == panel) return direct ? PasteFocus.Other : PasteFocus.Panel;
                    return current == target.Handle ? PasteFocus.Destination : PasteFocus.Other;
                }
            }
            public bool Ready =>
                !Held(0x10) && !Held(0x11) && !Held(0x12) && !Held(0x5B) && !Held(0x5C) && !Held(0x56) &&
                (!paragraph || !Held(0x0D)) && (target.control == IntPtr.Zero || FocusedControl(target.thread) == target.control);
            public void Activate() => SetForegroundWindow(target.Handle);
            public Task Wait(CancellationToken token) => Task.Delay(paragraph ? 80 : 16, token);
            public bool Send()
            {
                Input[] keys;
                if (paragraph)
                {
                    if (!direct || uninterrupted == null || !target.WordDocument) return false;
                    keys = [Key(0x0D), Key(0x0D, true)];
                }
                else
                {
                    // Resolve the target's input layout after focus has returned.
                    // A missing or ambiguous V mapping leaves a manual copy.
                    if (!KeyboardLayout.ForPaste(target.thread, out ushort ctrl, out ushort paste)) return false;
                    keys = [Key(0x11, scan: ctrl), Key(0x56, scan: paste), Key(0x56, true, paste), Key(0x11, true, ctrl)];
                }
                return IsCurrent && target.StillFocused && Ready && uninterrupted?.Invoke() != false &&
                    SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) == keys.Length;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public int size; public uint time; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int size, flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public int left, top, right, bottom;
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

    private static Input Key(ushort vk, bool released = false, ushort scan = 0) => new()
    {
        type = 1, data = new InputUnion { keyboard = new Keyboard { vk = vk, scan = scan, flags = released ? 2u : 0u } }
    };

    [DllImport("user32", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr handle, int id);
    [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern IntPtr GetShellWindow();
    [DllImport("user32")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32")] private static extern uint GetCurrentProcessId();
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
