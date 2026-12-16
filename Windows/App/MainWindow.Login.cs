using System;
using System.Threading.Tasks;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly ILoginStartup? login;
    private LoginState loginState;
    private bool changingLogin, quitAfterLogin;
    private int loginRevision;

    private void ShowLogin()
    {
        tray?.UpdateLogin(loginState, changingLogin);
        if (Page.Content is SettingsPage settings) settings.ShowLogin(loginState, changingLogin);
    }

    private async void RefreshLogin()
    {
        if (exiting) return;
        ShowLogin();
        if (login == null || changingLogin) return;
        int revision = ++loginRevision;
        LoginState current;
        try { current = await Task.Run(login.Query); }
        catch (Exception) { current = new(LoginStatus.Unavailable); }
        if (exiting || revision != loginRevision) return;
        loginState = current;
        ShowLogin();
    }

    internal async void ToggleLogin()
    {
        if (exiting || requestingExit || changingLogin || login == null || !loginState.CanChange)
        {
            ShowLogin();
            return;
        }
        ++loginRevision;
        changingLogin = true;
        ShowLogin();
        bool enabled = !loginState.Enabled;
        try { loginState = await Task.Run(() => login.Set(enabled)); }
        catch (Exception) { loginState = new(LoginStatus.Unavailable); }
        changingLogin = false;
        if (exiting) return;
        ShowLogin();
        if (quitAfterLogin) { quitAfterLogin = false; Exit(); return; }
        bool applied = loginState.Status == (enabled ? LoginStatus.On : LoginStatus.Off);
        if (applied) Notice(enabled ? Words.LoginOn : Words.LoginOff);
        else if (Page.Content is not SettingsPage || !IsVisible) Notice(loginState.Note);
    }
}
