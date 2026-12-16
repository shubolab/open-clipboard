using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private Uri? initialAddress, webAddress;
    private WebSession? web;
    internal Row? WebRow { get; private set; }
    private MainWindow? webPanel;
    private Core.Clip? naming;
    internal bool SingleLink => initialAddress != null;
    private DispatcherTimer? webTimeout;
    private bool webRequested, automatic;
    internal WebSession? Session => web;
    internal string? WebDataFolder { get; set; }

    private void BindWeb(MainWindow panel)
    {
        if (WebAddress.Parse(CurrentTarget) is not Uri uri) return;
        initialAddress = uri;
        webPanel = panel;
        Address.Visibility = Visibility.Collapsed;
        WebTools.Visibility = Visibility.Visible;
        ShowOrigin(uri);
        WebState.Text = "加载后访问网站";
        OpenWeb.ToolTip = "在默认浏览器中打开  Ctrl+O";
        SizeChanged += (_, _) => FitWeb();
        Loaded += async (_, _) =>
        {
            FitWeb();
            if (!panel.LoadWebPages || !WebAddress.Automatic(uri)) return;
            // Do not contact pages skipped while moving through history.
            await Task.Delay(280);
            if (!webRequested && IsLoaded && IsVisible && panel.LoadWebPages && !FindBar.IsVisible &&
                !HasManualSelection && !Dispatcher.HasShutdownStarted) StartWeb(true);
        };
        Unloaded += (_, _) => StopWeb();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopWeb(); };
    }

    private void FitWeb()
    {
        bool small = ActualHeight < 345;
        Summary.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        WebTools.Padding = small ? new Thickness(9, 5, 9, 5) : new Thickness(12, 9, 12, 9);
        WebTools.Margin = new Thickness(0, 0, 0, small ? 5 : 10);
        OpenWeb.Content = ActualWidth < 346 ? "外部打开" : "浏览器打开";
    }

    private void ShowOrigin(Uri address)
    {
        WebHost.Text = (address.Scheme == Uri.UriSchemeHttps ? "" : "http://") + address.IdnHost +
            (address.IsDefaultPort ? "" : ":" + address.Port);
        WebHost.ToolTip = FileLabel.Tip(address.AbsoluteUri);
    }

    private void WebClicked(object sender, RoutedEventArgs e) => ToggleWeb();

    private void ToggleWeb()
    {
        if (web != null) { StopWeb(); Body.Focus(); }
        else StartWeb(false);
    }

    internal void StopAutomaticWeb()
    {
        if (automatic) StopWeb();
    }

    private async void StartWeb(bool auto)
    {
        if (initialAddress == null || web != null || !IsVisible || !IsLoaded) return;
        webRequested = true;
        automatic = auto;
        if (FindBar.IsVisible) CloseFind();
        WebError.Visibility = Visibility.Collapsed;
        WebToggle.Content = "显示网址";
        WebToggle.ToolTip = "关闭网页并返回原网址  F4";
        WebState.Text = "正在加载…";
        if (!auto) WebToggle.Focus();
        else if (Body.IsKeyboardFocusWithin) { Focusable = true; Focus(); }
        ViewStyles(false);
        WebSession? created = null;
        try
        {
            var session = created = web = new WebSession(WebDataFolder);
            session.View.DefaultBackgroundColor = RichFlow.Dark
                ? System.Drawing.Color.FromArgb(34, 36, 49) : System.Drawing.Color.White;
            session.Progress += (address, busy) =>
            {
                if (web != session) return;
                if (webAddress?.AbsoluteUri != address.AbsoluteUri) ++targetVersion;
                webAddress = address;
                ShowOrigin(address);
                webTimeout?.Stop();
                if (busy) webTimeout?.Start();
                WebSound.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
                UpdateWebTitle();
                WebState.Text = busy ? "正在加载…" : "临时会话";
            };
            session.TitleChanged += () => { if (web == session) UpdateWebTitle(); };
            session.Failed += reason => { if (web == session) StopWeb(reason); };
            session.Closed += () => { if (web == session) StopWeb(); };
            webTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
            webTimeout.Tick += (_, _) =>
            {
                if (web == session) StopWeb("加载超时，请稍后重试或在浏览器中打开。");
            };
            webTimeout.Start();
            Matches.Visibility = Body.Visibility = FindButton.Visibility = Visibility.Collapsed;
            WebCard.Visibility = Visibility.Visible;
            WebSurface.Content = session.View;
            await session.Open(initialAddress, auto, RichFlow.Dark);
        }
        catch (Exception)
        {
            if (web == created) StopWeb("无法启动网页预览。请检查 Microsoft Edge WebView2 运行时，或在浏览器中打开。");
        }
    }

    private void StopWeb(string? message = null)
    {
        if (initialAddress == null || web == null && message == null) return;
        automatic = false;
        webTimeout?.Stop();
        webTimeout = null;
        var closing = web;
        web = null;
        ++targetVersion;
        webAddress = null;
        closing?.Dispose();
        WebSurface.Content = null;
        EndNaming(false);
        WebTitle.Visibility = WebCard.Visibility = WebSound.Visibility = Visibility.Collapsed;
        WebTitle.ToolTip = null;
        AudioIcon.Kind = "Muted";
        WebSound.ToolTip = "取消网页静音";
        Body.Visibility = FindButton.Visibility = Visibility.Visible;
        Matches.Visibility = terms.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WebToggle.Content = message == null ? "加载网页" : "重试";
        WebToggle.ToolTip = "用临时会话加载网页  F4";
        WebState.Text = message == null ? "加载后访问网站" : "未加载";
        WebError.Text = message ?? "";
        WebError.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        ShowOrigin(initialAddress);
    }

    private void SoundClicked(object sender, RoutedEventArgs e)
    {
        if (web == null) return;
        try
        {
            web.Muted = !web.Muted;
            AudioIcon.Kind = web.Muted ? "Muted" : "Sound";
            WebSound.ToolTip = web.Muted ? "取消网页静音" : "将网页静音";
        }
        catch (Exception) { StopWeb("网页连接已断开，请重试。"); }
    }

    private bool HandleWebKey(KeyEventArgs e, Key key, ModifierKeys mods)
    {
        if (initialAddress == null) return false;
        if (naming != null)
        {
            if (key == Key.Escape) { CancelWebName(); e.Handled = true; }
            else if (key == Key.Enter && WebInput.IsKeyboardFocusWithin && mods == ModifierKeys.None)
            {
                if (!e.IsRepeat && WebNaming.IsEnabled) SaveTitleClicked(this, e);
                e.Handled = true;
            }
            return true;
        }
        if (key == Key.T && mods == ModifierKeys.Control && WebTitle.IsVisible)
        {
            if (!e.IsRepeat)
            {
                var session = web;
                Dispatcher.BeginInvoke(new Action(() => { if (web == session && IsVisible) BeginNaming(); }));
            }
            e.Handled = true;
            return true;
        }
        if (key == Key.F4 && mods == ModifierKeys.None && !FindBar.IsVisible)
        {
            e.Handled = true;
            if (!e.IsRepeat)
            {
                if (web != null && FromBrowser(e))
                {
                    // Leave the native AcceleratorKeyPressed callback before
                    // disposing its controller. A switch to another row wins.
                    var session = web;
                    Dispatcher.BeginInvoke(new Action(() => { if (web == session && IsVisible) ToggleWeb(); }));
                }
                else ToggleWeb();
            }
            return true;
        }
        if (web == null) return false;
        if (key == Key.O && mods == ModifierKeys.Control) return false;
        if (key == Key.Escape && mods == ModifierKeys.None) return false;
        // Skip history actions without setting Handled. The WebView2 control
        // will forward unhandled accelerators back to the focused HTML field.
        return FromBrowser(e);
    }

    // Native child HWND focus does not reliably set IsKeyboardFocusWithin
    // on the WPF host. The WebView2 adapter raises PreviewKeyDown itself.
    private bool FromBrowser(KeyEventArgs e) => web != null &&
        (ReferenceEquals(e.OriginalSource, web.View) || ReferenceEquals(e.Source, web.View) ||
         web.View.IsKeyboardFocusWithin);

    private string? SuggestedTitle => WebSound.Visibility == Visibility.Visible && webAddress == initialAddress &&
        web?.Title is string title && title != initialAddress?.AbsoluteUri ? title : null;

    private void UpdateWebTitle()
    {
        var title = SuggestedTitle;
        WebTitle.Visibility = title == null ? Visibility.Collapsed : Visibility.Visible;
        WebTitle.ToolTip = title == null ? null : FileLabel.Tip("用网页标题命名  Ctrl+T\n" + title);
    }

    private void WebTitleClicked(object sender, RoutedEventArgs e) => BeginNaming();

    private void BeginNaming()
    {
        if (webPanel == null || WebRow == null || naming != null || SuggestedTitle is not string proposed) return;
        var item = naming = WebRow.Clip;
        webPanel.CancelTitle(item.Id);
        WebInput.Text = proposed;
        NamingNote.Text = item.Title.Length == 0 ? "确认后保存到历史，原网址不变。" : "将替换当前标题「" + item.Title + "」";
        NamingNote.ToolTip = FileLabel.Tip(NamingNote.Text);
        WebNaming.Visibility = Visibility.Visible;
        WebActions.Visibility = Visibility.Collapsed;
        WebInput.Focus();
        WebInput.SelectAll();
    }

    private void DiscardTitleClicked(object sender, RoutedEventArgs e) => EndNaming();
    internal bool CancelWebName()
    {
        if (naming == null) return false;
        if (WebNaming.IsEnabled) EndNaming();
        return true;
    }

    private void EndNaming(bool focus = true)
    {
        naming = null;
        WebInput.Clear();
        NamingNote.Text = "";
        NamingNote.ToolTip = null;
        WebNaming.IsEnabled = true;
        WebNaming.Visibility = Visibility.Collapsed;
        WebActions.Visibility = Visibility.Visible;
        if (focus) (WebTitle.IsVisible ? WebTitle : WebToggle).Focus();
    }

    private async void SaveTitleClicked(object sender, RoutedEventArgs e)
    {
        if (naming is not { } expected || webPanel == null || !WebNaming.IsEnabled) return;
        string value = WebInput.Text.Trim();
        if (value.Length == 0) { NamingNote.Text = "请填写标题，或按 Esc 取消。"; WebInput.Focus(); return; }
        WebNaming.IsEnabled = false;
        try
        {
            await webPanel.ModifyLibrary(store => { store.Rename(expected, value); return true; });
            if (naming != expected || !IsVisible) return;
            EndNaming();
            WebState.Text = "标题已保存";
        }
        catch (Exception error)
        {
            if (naming != expected) return;
            WebNaming.IsEnabled = true;
            NamingNote.Text = MainWindow.FailureMessage(error);
            NamingNote.ToolTip = FileLabel.Tip(NamingNote.Text);
        }
    }

    private void BrowserClicked(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BrowserMenu, Placement = PlacementMode.Bottom };
        var current = webAddress ?? initialAddress;
        void Add(string label, bool edge)
        {
            var item = new MenuItem { Header = label, IsEnabled = !edge || Exports.EdgePath() != null };
            item.Click += (_, _) =>
            {
                if (IsVisible && current != null && current.AbsoluteUri == (webAddress ?? initialAddress)?.AbsoluteUri) OpenTarget(edge);
            };
            menu.Items.Add(item);
        }
        Add("使用默认浏览器打开", false);
        Add("使用 Microsoft Edge 打开", true);
        menu.IsOpen = true;
    }
}
