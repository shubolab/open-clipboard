using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void RunIsolated()
    {
        using var current = Process.GetCurrentProcess();
        using var child = Process.Start(new ProcessStartInfo(current.MainModule.FileName, "--clipboard")
        {
            UseShellExecute = false
        });
        if (!child.WaitForExit(20000))
        {
            child.Kill();
            throw new TimeoutException("Clipboard test exceeded 20s.");
        }
        Check(child.ExitCode == 0, "isolated clipboard process");
    }

    private static void CheckClipboard()
    {
        // A separate window station has its own clipboard. Never fall back to
        // the interactive station, even when running in unattended builds.
        var station = CreateWindowStation("OpenClipboard.Test." + Guid.NewGuid().ToString("N"), 0, 0x37f, IntPtr.Zero);
        if (station == IntPtr.Zero || !SetProcessWindowStation(station) || GetProcessWindowStation() != station)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Private station unavailable");
        var desktop = CreateDesktop("Test", IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        Exception? error = null;
        var worker = new System.Threading.Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                CheckPrivateDesktop();
            }
            catch (Exception e) { error = e; }
        });
        worker.Start();
        worker.Join();
        if (error != null) throw new Exception("Private desktop test failed", error);
    }

    private static void CheckPrivateDesktop()
    {
        var owner = CreateWindowEx(0, "STATIC", "Owner", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Check(owner != IntPtr.Zero, "test owner");
        Preferences prefs = new();
        Entry? Read() => SystemClipboard.Read(SystemClipboard.Sequence, prefs, IntPtr.Zero);
        void Write(Entry item, bool text = false)
        {
            var sequence = SystemClipboard.Write(owner, item, SystemClipboard.Sequence, text);
            Check(sequence == SystemClipboard.Sequence, "sequence after close");
        }

        var item = Text("hello\r\n🎈第二行  ");
        Write(item);
        Check(Read()?.Item.Text == item.Item.Text, "native Unicode");
        Check(SystemClipboard.Read(SystemClipboard.Sequence, prefs, owner) == null, "ignore own changes");
        prefs.Paused = true;
        Check(Read() == null, "paused");
        prefs.Paused = false;
        prefs.Exclusions = Process.GetCurrentProcess().ProcessName + ".EXE";
        Check(Read() == null, "source privacy");
        prefs.Exclusions = "";
        uint stale = SystemClipboard.Sequence;
        Write(Text("new"));
        Fails<ClipboardChangedException>(() => SystemClipboard.Write(owner, item, stale), "stale write");
        Fails<OperationCanceledException>(() => SystemClipboard.Write(owner, item, SystemClipboard.Sequence, false, () => true), "cancelled write");
        Check(Read()?.Item.Text == "new", "preserve newer data");
        var paths = new[] { @"E:\路径\file.txt", @"C:\folder with space\2.png" };
        var files = new Entry(Clip.FromFiles(paths, "explorer"));
        Write(files);
        Check(Read()?.Item.Text == files.Item.Text && Read()?.Item.Kind == Kind.Files, "native files");
        prefs.Files = false;
        Check(Read() == null, "files disabled");
        Write(files, true);
        Check(Read()?.Item.Kind == Kind.Text && Read()?.Item.Text == files.Item.Text, "paths as text");
        var png = Pixels();
        Write(new Entry(Clip.FromImage(png, "app"), png));
        Check(Read()?.Item.Width == 2, "native PNG");
        prefs.Images = false;
        Check(Read() == null, "images disabled");
        prefs.Images = true;
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [8] = Pictures.AsDib(png) }, SystemClipboard.Sequence);
        Check(Read()?.Item.Width == 2, "native DIB");

        foreach (string flag in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "Clipboard Viewer Ignore" })
        {
            SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]>
            {
                [13] = Encoding.Unicode.GetBytes("ignore this\0"),
                [SystemClipboard.RegisterClipboardFormat(flag)] = new byte[4]
            }, SystemClipboard.Sequence);
            Check(Read() == null, "respect " + flag);
        }
        DestroyWindow(owner);
        Console.WriteLine($"PASS isolated Win32 clipboard ({checks} assertions)");
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
    [DllImport("user32", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr handle);
}
