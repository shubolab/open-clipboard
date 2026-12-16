using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private sealed class LoginFixture : ILoginStartup
    {
        internal LoginStatus Status = LoginStatus.Off;
        internal int Queries, Changes;
        internal bool Fail;
        internal ManualResetEventSlim? Gate;
        public LoginState Query() { Interlocked.Increment(ref Queries); return new(Status); }
        public LoginState Set(bool enabled)
        {
            Interlocked.Increment(ref Changes);
            Gate?.Wait(2000);
            if (Fail) return new(Status, "Windows 正在安装其他应用。请稍后重试。");
            Status = enabled ? LoginStatus.On : LoginStatus.Off;
            return new(Status);
        }
    }

    private static void CheckLoginUi(MainWindow panel, LoginFixture provider, Action<string> render)
    {
        panel.Settings();
        var page = (SettingsPage)panel.Page.Content;
        page.SelectSection(SettingsSection.General);
        WaitFor(() => page.Login.IsEnabled && page.Login.IsChecked == false, "sign-in starts off");
        using var gate = provider.Gate = new ManualResetEventSlim(false);
        page.Login.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => provider.Changes == 1 && !page.Login.IsEnabled, "changing sign-in does not block WPF");
        panel.ToggleLogin();
        Check(page.LoginNote.Text.Contains("正在更改") && page.Login.IsChecked == false, "no speculative success");
        panel.ShowHistory();
        panel.Settings();
        page = (SettingsPage)panel.Page.Content;
        Check(!page.Login.IsEnabled && page.LoginNote.Text.Contains("正在更改"), "no duplicate activation on navigation");
        gate.Set();
        WaitFor(() => page.Login.IsEnabled && page.Login.IsChecked == true && provider.Changes == 1,
            "only one request and completion targets the reopened page");
        Check(page.LoginNote.Text.Contains("启动文件夹") && page.LoginNote.Text ==
            System.Windows.Automation.AutomationProperties.GetItemStatus(page.Login), "sign-in state exposed to accessibility");
        panel.ShowHistory();
        panel.Settings();
        page = (SettingsPage)panel.Page.Content;
        page.SelectSection(SettingsSection.General);
        render("login-enabled");
        provider.Fail = true;
        panel.ToggleLogin();
        WaitFor(() => page.Login.IsEnabled && page.LoginNote.Text.Contains("稍后重试"), "sign-in errors offer retry");
        Check(page.Login.IsChecked == true, "retain real enabled state after failed disable");
        provider.Fail = false;
        panel.ToggleLogin();
        WaitFor(() => page.Login.IsEnabled && page.Login.IsChecked == false, "tray action refreshes settings");
        panel.ShowHistory();
        provider.Gate = null;
    }

    private static void CheckDemoLogin(SerialWorker worker)
    {
        using var history = History.Demo([]);
        var login = new LoginFixture();
        var panel = new MainWindow(history, worker, login: login) { Left = -23500, Top = -23500,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        panel.Show();
        panel.Settings();
        panel.ToggleLogin();
        Pump();
        var page = (SettingsPage)panel.Page.Content;
        Check(!page.Login.IsEnabled && page.LoginNote.Text.Contains("示例空间") && login.Queries == 0 && login.Changes == 0,
            "demo cannot read or alter Windows startup registration");
        panel.Disconnect();
        panel.Close();
    }

    // The test product has its own component, key, install root and
    // non-executable shortcut folder. It cannot address the production app.
    private static int InspectTestStartup(Guid id, string action)
    {
        string name = "OpenClipboard.SignInTest." + id.ToString("N");
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        string program = Path.Combine(root, "Open Clipboard", "OpenClipboard.exe");
        var login = new LoginStartup(id.ToString("B").ToUpperInvariant(),
            @"HKEY_CURRENT_USER\Software\shubolab\" + name, program,
            action == "conflict" ? program : Path.Combine(root, "TestLinks", "Open Clipboard (shubolab).lnk"));
        var state = action switch
        {
            "enable" => login.Set(true),
            "disable" => login.Set(false),
            "conflict" => login.Set(true),
            _ => login.Query()
        };
        var expected = action switch
        {
            "enable" => LoginStatus.On,
            "disable" => LoginStatus.Off,
            _ => (LoginStatus)Enum.Parse(typeof(LoginStatus), action, true)
        };
        Console.WriteLine($"Test feature {action} -> {state.Status} {state.Error}");
        return state.Status == expected && string.IsNullOrEmpty(state.Error) ? 0 : 1;
    }
}
