using System;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Platform;

internal sealed class Tray : IDisposable
{
    private readonly Icon icon;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem show = new(Words.OpenHistory);
    private readonly ToolStripMenuItem pause = new(Words.Pause);
    private readonly ToolStripMenuItem clear = new(Words.ClearCurrentMenu);
    private readonly ToolStripMenuItem interval = new(Words.WatchInterval);
    private readonly ToolStripMenuItem login = new(Words.LaunchAtLogin) { Enabled = false };
    private readonly ToolStripMenuItem recovery = new(Words.RestartMenu) { Visible = false };
    private readonly ToolStripMenuItem inspect = new(Words.Inspector);
    internal Point? LastClick { get; private set; }

    public Tray(Dispatcher dispatcher, Action open, Action standalone, Action toggle, Action settings, Action record,
        Action saveCurrent, Action clearCurrent, Action database, Action inspector, Action<GuideSection> guide,
        Action<WatchMode> monitor, Action refreshLogin, Action toggleLogin, Action reviewRestart, Action exit)
    {
        icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        show.Click += (_, _) => dispatcher.BeginInvoke(open);
        pause.Click += (_, _) => dispatcher.BeginInvoke(record);
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.Opening += (_, _) => refreshLogin();
        menu.Items.Add(show);
        menu.Items.Add(Words.Standalone, null, (_, _) => dispatcher.BeginInvoke(standalone));
        menu.Items.Add(Words.DatabaseView, null, (_, _) => dispatcher.BeginInvoke(database));
        inspect.Click += (_, _) => dispatcher.BeginInvoke(inspector);
        menu.Items.Add(inspect);
        menu.Items.Add(Words.SaveClipboardNow, null, (_, _) => dispatcher.BeginInvoke(saveCurrent));
        clear.Click += (_, _) => dispatcher.BeginInvoke(clearCurrent);
        menu.Items.Add(clear);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(pause);
        foreach (WatchMode mode in Enum.GetValues(typeof(WatchMode)))
        {
            var option = new ToolStripMenuItem(ClipboardWatch.Label(mode)) { Tag = mode };
            option.Click += (_, _) => dispatcher.BeginInvoke(monitor, mode);
            interval.DropDownItems.Add(option);
        }
        menu.Items.Add(interval);
        login.Click += (_, _) => dispatcher.BeginInvoke(toggleLogin);
        menu.Items.Add(login);
        recovery.Click += (_, _) => dispatcher.BeginInvoke(reviewRestart);
        menu.Items.Add(recovery);
        menu.Items.Add(Words.Settings, null, (_, _) => dispatcher.BeginInvoke(settings));
        menu.Items.Add(Words.Welcome, null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Welcome));
        menu.Items.Add(Words.CommonActions, null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Keys));
        menu.Items.Add(Words.Changes, null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Changes));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Words.Quit, null, (_, _) => dispatcher.BeginInvoke(exit));
        tray = new NotifyIcon { Icon = icon, Text = "Open Clipboard", ContextMenuStrip = menu, Visible = true };
        tray.MouseDown += (_, _) => LastClick = Cursor.Position;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) dispatcher.BeginInvoke(toggle);
        };
    }

    public void Update(string shortcut, bool paused, string pauseKey, string clearKey, string inspectKey, WatchMode mode)
    {
        foreach (ToolStripMenuItem option in interval.DropDownItems) option.Checked = (WatchMode)option.Tag == mode;
        show.ShortcutKeyDisplayString = shortcut;
        pause.ShortcutKeyDisplayString = pauseKey;
        clear.ShortcutKeyDisplayString = clearKey;
        inspect.ShortcutKeyDisplayString = inspectKey;
        pause.Text = paused ? Words.Resume : Words.Pause;
        tray.Text = "Open Clipboard" + (paused ? Words.PausedSuffix : " · " + shortcut);
    }

    internal void SuggestRestart(bool show) => recovery.Visible = show;

    internal void UpdateLogin(LoginState state, bool busy)
    {
        login.Text = busy ? Words.UpdatingLogin : Words.LaunchAtLogin;
        login.Checked = state.Enabled;
        login.Enabled = !busy && state.CanChange;
        login.ToolTipText = state.Note;
    }

    public void Notice(string message) => tray.ShowBalloonTip(2200, "Open Clipboard", message, ToolTipIcon.Info);

    public void Dispose()
    {
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
