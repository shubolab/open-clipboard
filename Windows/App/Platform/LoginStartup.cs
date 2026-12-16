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
        LoginStatus.Loading => "正在读取 Windows 启动设置…",
        LoginStatus.Off => "开启后，登录当前账户时在托盘后台运行。",
        LoginStatus.On => "已添加到启动文件夹。可在 Windows 的启动应用中管理。",
        LoginStatus.Missing => "未找到启动快捷方式。请先关闭此项，再重新开启。",
        LoginStatus.Conflict => "启动文件夹已有同名快捷方式，已保留原文件。",
        LoginStatus.Portable => "免安装版不会添加启动项。安装 MSI 后可开启。",
        LoginStatus.Demo => "示例空间不会更改 Windows 启动项。",
        _ => "暂时无法读取 Windows 安装状态。请稍后重新进入设置。"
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
                if (old == 0) return new(previous.Status, "无法打开 Windows Installer。请稍后重试。");
                uint result;
                try { result = MsiConfigureFeature(product, Feature, enabled ? Local : Absent); }
                finally { MsiSetInternalUI(old, IntPtr.Zero); }
                var actual = Inspect(out _);
                if (result is 0 or 3010 && actual.Enabled == enabled) return actual;
                return new(actual.Status, result switch
                {
                    1618 => "Windows 正在安装其他应用。请稍后重试。",
                    1612 or 1706 => "安装源不可用。请用当前版本的 MSI 重新安装。",
                    _ => $"未能更改启动项。请稍后重试（{result}）。"
                });
            }
            catch (Exception) { return new(LoginStatus.Unavailable); }
        }
    }
}
