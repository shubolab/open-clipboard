using System;
using System.Runtime.InteropServices;

namespace OpenClipboard.Platform;

internal enum RestartStatus { Off, Suggest, Ready, Failed, Temporary, Demo }

internal interface IRestartRegistration
{
    bool Set(bool enabled);
}

// Registration lasts for this process only. Let Windows offer a restart
// for crashes and hangs. Never restart for installation or system updates.
internal sealed class RestartRegistration : IRestartRegistration
{
    internal const string Arguments = "--background";
    internal const uint NoUpdates = 4 | 8; // RESTART_NO_PATCH | RESTART_NO_REBOOT
    private const int NotFound = unchecked((int)0x80070490);

    public bool Set(bool enabled)
    {
        try
        {
            int hr = enabled ? RegisterApplicationRestart(Arguments, NoUpdates) : UnregisterApplicationRestart();
            return hr == 0 || !enabled && hr == NotFound;
        }
        catch (Exception error) when (error is ExternalException or EntryPointNotFoundException or System.Security.SecurityException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegisterApplicationRestart(string arguments, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int UnregisterApplicationRestart();
}
