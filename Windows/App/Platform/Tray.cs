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
    private readonly ToolStripMenuItem show = new("打开历史");
    private readonly ToolStripMenuItem pause = new("暂停记录");
    private readonly ToolStripMenuItem clear = new("清空当前剪贴板…");
    private readonly ToolStripMenuItem interval = new("监视间隔");
    private readonly ToolStripMenuItem login = new("登录 Windows 时启动") { Enabled = false };
    private readonly ToolStripMenuItem recovery = new("查看意外退出恢复建议…") { Visible = false };
    private readonly ToolStripMenuItem inspect = new("剪贴板查看器");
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
        menu.Items.Add("打开独立窗口", null, (_, _) => dispatcher.BeginInvoke(standalone));
        menu.Items.Add("数据库视图", null, (_, _) => dispatcher.BeginInvoke(database));
        inspect.Click += (_, _) => dispatcher.BeginInvoke(inspector);
        menu.Items.Add(inspect);
        menu.Items.Add("保存当前剪贴板", null, (_, _) => dispatcher.BeginInvoke(saveCurrent));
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
        menu.Items.Add("设置", null, (_, _) => dispatcher.BeginInvoke(settings));
        menu.Items.Add("欢迎使用 Open Clipboard", null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Welcome));
        menu.Items.Add("常用操作", null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Keys));
        menu.Items.Add("更新记录", null, (_, _) => dispatcher.BeginInvoke(guide, GuideSection.Changes));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出 Open Clipboard", null, (_, _) => dispatcher.BeginInvoke(exit));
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
        pause.Text = paused ? "继续记录" : "暂停记录";
        tray.Text = "Open Clipboard" + (paused ? " · 已暂停" : " · " + shortcut);
    }

    internal void SuggestRestart(bool show) => recovery.Visible = show;

    internal void UpdateLogin(LoginState state, bool busy)
    {
        login.Text = busy ? "正在更改启动项…" : "登录 Windows 时启动";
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
