using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationRestartSettings(IntPtr process, StringBuilder command, ref uint size, out uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLink(string path, string target, IntPtr security);

    private static void CheckRestart(string path)
    {
        // This API only affects the test executable, never the installed app.
        using var process = Process.GetCurrentProcess();
        var registration = new RestartRegistration();
        var args = new StringBuilder(1024);
        int Inspect(out uint flags)
        {
            uint length = (uint)args.Capacity;
            return GetApplicationRestartSettings(process.Handle, args, ref length, out flags);
        }
        const int missing = unchecked((int)0x80070490);
        Check(Inspect(out _) == missing, "test process starts unregistered");
        try
        {
            Check(registration.Set(true) && Inspect(out uint flags) == 0 && flags == 12 &&
                args.ToString() == "--background", "OS registers only crash and hang restart to the tray");
            Check(registration.Set(true) && Inspect(out _) == 0, "repeat activation updates same process");
        }
        finally { Check(registration.Set(false), "unregister test process"); }
        Check(Inspect(out _) == missing && registration.Set(false), "disable and disable again");
        Directory.CreateDirectory(path);
        string marker = Path.Combine(path, RunMarker.Name);
        Check(RunMarker.Begin(Path.Combine(path, "absent")) == null, "unavailable profile is non-fatal");
        using (var first = RunMarker.Begin(path))
        {
            Check(first?.Interrupted == false, "first launch");
            Check(RunMarker.Begin(path) == null, "concurrent instance cannot mislabel a live session");
        }
        byte[] interrupted = File.ReadAllBytes(marker);
        Check(interrupted.Length == 40 && Encoding.ASCII.GetString(interrupted, 0, 8) == "OCWIN01\n" &&
            Guid.TryParseExact(Encoding.ASCII.GetString(interrupted, 8, 32), "N", out _), "identifier only");
        using (var second = RunMarker.Begin(path)) Check(second?.Interrupted == true, "incomplete exit detected");
        Check(!File.ReadAllBytes(marker).SequenceEqual(interrupted), "fresh marker on next launch");
        using (var next = RunMarker.Begin(path)) next!.Complete();
        Check(!File.Exists(marker), "clean exit deletes the opened file");
        using (var clean = RunMarker.Begin(path))
        {
            Check(clean?.Interrupted == false, "clean session does not suggest recovery");
            clean!.Complete();
        }
        foreach (var bytes in new[] { Array.Empty<byte>(), new byte[40], new byte[64],
            Encoding.ASCII.GetBytes("OCWIN01\n" + new string('x', 32)) })
        {
            File.WriteAllBytes(marker, bytes);
            Check(RunMarker.Begin(path) == null && File.ReadAllBytes(marker).SequenceEqual(bytes), "foreign content untouched");
        }
        File.WriteAllBytes(marker, interrupted);
        string other = Path.Combine(path, "link");
        if (CreateHardLink(other, marker, IntPtr.Zero))
            Check(RunMarker.Begin(path) == null && File.ReadAllBytes(other).SequenceEqual(interrupted), "refuse hard-linked file");
    }
}
