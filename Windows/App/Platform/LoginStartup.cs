using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OpenClipboard.Platform;

internal enum LoginStatus { Loading, Off, On, Missing, Conflict, Portable, Demo, Unavailable }

internal readonly struct LoginState(LoginStatus status, string error = "")
{
    internal LoginStatus Status { get; } = status;
    internal string Error { get; } = error;
    internal bool Enabled => Status is LoginStatus.On or LoginStatus.Missing;
    internal bool CanChange => Status is LoginStatus.Off or LoginStatus.On or LoginStatus.Missing;
    internal string Note => Error is { Length: > 0 } ? Error : Status switch
    {
        LoginStatus.Loading => Words.ReadingStartup,
        LoginStatus.Off => Words.LaunchHelp,
        LoginStatus.On => Words.StartupAdded,
        LoginStatus.Missing => Words.MissingShortcut,
        LoginStatus.Conflict => Words.StartupExists,
        LoginStatus.Portable => Words.PortableStartup,
        LoginStatus.Demo => Words.DemoStartup,
        _ => Words.InstallerStatus
    };
}

internal interface ILoginStartup
{
    LoginState Query();
    LoginState Set(bool enabled);
}

// Optional MSI feature. A normal uninstall removes the shortcut, an upgrade
// migrates it, and a copied ZIP or demo cannot change the installed app.
internal sealed class LoginStartup(string component, string key, string executable, string shortcut) : ILoginStartup
{
    private const string Feature = "StartOnSignIn";
    private const int Absent = 2, Local = 3;
    private const uint NoUi = 2;
    private static readonly object Gate = new();

    internal static LoginStartup Installed() => new("{8979AC9A-4505-453F-B730-A5D3802594C5}",
        @"HKEY_CURRENT_USER\Software\shubolab\OpenClipboard", typeof(App).Assembly.Location,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
            "Open Clipboard (shubolab).lnk"));

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductCode(string componentCode, StringBuilder productCode);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern int MsiQueryFeatureState(string productCode, string feature);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiConfigureFeature(string productCode, string feature, int state);
    [DllImport("msi.dll")]
    private static extern uint MsiSetInternalUI(uint level, IntPtr owner);

    private LoginState Inspect(out string code)
    {
        code = "";
        if (!string.Equals(Registry.GetValue(key, "InstalledApp", null) as string, executable, StringComparison.OrdinalIgnoreCase))
            return new(LoginStatus.Portable);
        var product = new StringBuilder(39);
        if (MsiGetProductCode(component, product) != 0 || !Guid.TryParseExact(product.ToString(), "B", out _))
            return new(LoginStatus.Unavailable);
        code = product.ToString();
        if (!Path.IsPathRooted(shortcut)) return new(LoginStatus.Unavailable);
        bool present = File.Exists(shortcut);
        return MsiQueryFeatureState(code, Feature) switch
        {
            Absent => new(present || Directory.Exists(shortcut) ? LoginStatus.Conflict : LoginStatus.Off),
            Local => new(present ? LoginStatus.On : LoginStatus.Missing),
            _ => new(LoginStatus.Unavailable)
        };
    }

    public LoginState Query()
    {
        lock (Gate)
        {
            try { return Inspect(out _); }
            catch (Exception) { return new(LoginStatus.Unavailable); }
        }
    }

    public LoginState Set(bool enabled)
    {
        lock (Gate)
        {
            try
            {
                var previous = Inspect(out string product);
                if (!previous.CanChange || previous.Enabled == enabled) return previous;
                uint old = MsiSetInternalUI(NoUi, IntPtr.Zero);
                if (old == 0) return new(previous.Status, Words.NoInstaller);
                uint result;
                try { result = MsiConfigureFeature(product, Feature, enabled ? Local : Absent); }
                finally { MsiSetInternalUI(old, IntPtr.Zero); }
                var actual = Inspect(out _);
                if (result is 0 or 3010 && actual.Enabled == enabled) return actual;
                return new(actual.Status, result switch
                {
                    1618 => Words.InstallerBusy,
                    1612 or 1706 => Words.MissingInstaller,
                    _ => string.Format(Words.StartupFailedCode, result)
                });
            }
            catch (Exception) { return new(LoginStatus.Unavailable); }
        }
    }
}
