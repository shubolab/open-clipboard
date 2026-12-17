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
    private readonly Icon pausedIcon;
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
    internal bool Visible => tray.Visible;
    internal bool ShowsPause => tray.Icon == pausedIcon;

    internal static Icon PausedIcon()
    {
        using var stream = typeof(Tray).Assembly.GetManifestResourceStream("OpenClipboard.Art.Paused.ico");
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    public Tray(Dispatcher dispatcher, Action open, Action standalone, Action toggle, Action settings, Action record,
        Action saveCurrent, Action clearCurrent, Action database, Action inspector, Action<GuideSection> guide,
        Action<WatchMode> monitor, Action refreshLogin, Action toggleLogin, Action reviewRestart, Action exit)
    {
        icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        pausedIcon = PausedIcon();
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
        // Publish only after Update has applied the persisted capture state
        // and checked whether the preferred global shortcut was registered.
        tray = new NotifyIcon { Text = "Open Clipboard", ContextMenuStrip = menu };
        tray.MouseDown += (_, _) => LastClick = Cursor.Position;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) dispatcher.BeginInvoke(toggle);
        };
    }

    public void Update(string shortcut, Preferences preferences, string pauseKey, string clearKey, string inspectKey)
    {
        bool paused = preferences.Paused;
        bool visible = preferences.TrayVisible(shortcut);
        if (!visible && tray.Visible)
        {
            tray.Visible = false;
            LastClick = null;
        }
        foreach (ToolStripMenuItem option in interval.DropDownItems) option.Checked = (WatchMode)option.Tag == preferences.Watch;
        show.ShortcutKeyDisplayString = shortcut;
        pause.ShortcutKeyDisplayString = pauseKey;
        clear.ShortcutKeyDisplayString = clearKey;
        inspect.ShortcutKeyDisplayString = inspectKey;
        pause.Text = paused ? Words.Resume : Words.Pause;
        tray.Text = "Open Clipboard" + (paused ? Words.PausedSuffix : "") + (shortcut.Length == 0 ? "" : " · " + shortcut);
        var badge = paused ? pausedIcon : icon;
        if (tray.Icon != badge) tray.Icon = badge;
        if (visible && !tray.Visible) tray.Visible = true;
    }

    internal void SuggestRestart(bool show) => recovery.Visible = show;

    internal void UpdateLogin(LoginState state, bool busy)
    {
        login.Text = busy ? Words.UpdatingLogin : Words.LaunchAtLogin;
        login.Checked = state.Enabled;
        login.Enabled = !busy && state.CanChange;
        login.ToolTipText = state.Note;
    }

    public void Notice(string message)
    {
        if (tray.Visible) tray.ShowBalloonTip(2200, "Open Clipboard", message, ToolTipIcon.Info);
    }

    public void Dispose()
    {
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
        pausedIcon.Dispose();
    }
}
