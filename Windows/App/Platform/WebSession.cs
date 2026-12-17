using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// One named InPrivate profile per live preview. No ordinary Edge profile,
// browser extension, app scripting bridge or background clipboard access.
internal sealed class WebSession : IDisposable
{
    private static bool loaderLocated;
    private readonly string profile = "Preview" + Guid.NewGuid().ToString("N");
    private readonly string root;
    private CoreWebView2? core;
    private bool disposed, initializing, automatic, reported;
    private ulong latest;
    private Uri? navigation;
    private ulong? attachment;
    private CancellationTokenSource? pendingFailure;
    internal WebView2 View { get; }
    internal event Action<string>? Failed;
    internal event Action<Uri, bool>? Progress;
    internal event Action? Closed;
    internal event Action? TitleChanged;

    internal string? Title
    {
        get
        {
            try { return core != null && !disposed ? TitleResponse.Clean(core.DocumentTitle) : null; }
            catch (Exception) { return null; }
        }
    }

    internal WebSession(string? directory = null)
    {
        root = Path.GetFullPath(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClipboard", "WebView2"));
        if (!loaderLocated)
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(AppDomain.CurrentDomain.BaseDirectory);
            loaderLocated = true;
        }
        View = new WebView2 { AllowExternalDrop = false };
        System.Windows.Automation.AutomationProperties.SetName(View, Words.WebPreview);
    }

    internal async Task Open(Uri uri, bool auto, bool dark)
    {
        if (disposed || initializing || core != null || WebAddress.Parse(uri.AbsoluteUri) == null ||
            auto && !WebAddress.Automatic(uri)) throw new InvalidOperationException(Words.InvalidUrl);
        initializing = true;
        automatic = auto;
        try
        {
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--autoplay-policy=user-gesture-required",
                AllowSingleSignOnUsingOSPrimaryAccount = false,
                AreBrowserExtensionsEnabled = false,
                EnableTrackingPrevention = true
            };
            var env = await CoreWebView2Environment.CreateAsync(null, root, options);
            if (disposed) return;
            if (!string.Equals(root, Path.GetFullPath(env.UserDataFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Words.WebProfileUnavailable);
            var setup = env.CreateCoreWebView2ControllerOptions();
            setup.ProfileName = profile;
            setup.IsInPrivateModeEnabled = true;
            await View.EnsureCoreWebView2Async(env, setup);
            core = View.CoreWebView2;
            if (disposed) return;
            if (!OwnProfile()) throw new InvalidOperationException(Words.TemporaryWebError);
            Configure(core, dark);
            core.Navigate(uri.AbsoluteUri);
        }
        finally
        {
            initializing = false;
            if (disposed) Release();
        }
    }

    private bool OwnProfile() => core != null && core.Profile.IsInPrivateModeEnabled &&
        string.Equals(core.Profile.ProfileName, profile, StringComparison.OrdinalIgnoreCase);

    private void Configure(CoreWebView2 page, bool dark)
    {
        var settings = page.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        page.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Strict;
        page.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        page.IsMuted = true;
        page.NewWindowRequested += (_, e) => e.Handled = true;
        page.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        page.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        page.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
        page.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        page.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            e.Handled = true;
        };
        page.ScreenCaptureStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        page.NotificationReceived += (_, e) => e.Handled = true;
        page.SaveAsUIShowing += (_, e) => { e.Cancel = true; e.SuppressDefaultDialog = true; };
        page.WebResourceResponseReceived += (_, e) =>
        {
            if (disposed || reported || navigation == null) return;
            try
            {
                if (!SameResource(navigation, e.Request.Uri)) return;
                var headers = e.Response.Headers;
                if (headers.Contains("Content-Disposition") && Attachment(headers.GetHeader("Content-Disposition")))
                    attachment = latest;
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                ArgumentException or InvalidOperationException)
            {
                // Missing response metadata must never disable the independent
                // download cancellation handler below.
            }
        };
        page.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
            Error(Words.NoDownload);
        };
        page.DocumentTitleChanged += (_, _) => Later(() => TitleChanged?.Invoke());
        page.WindowCloseRequested += (_, _) => Later(() => Closed?.Invoke());
        page.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                Error(Words.WebInterrupted);
        };
        page.FrameNavigationStarting += (_, e) =>
        {
            if (disposed || WebAddress.Parse(e.Uri) == null && e.Uri != "about:blank" &&
                !e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        page.NavigationStarting += (_, e) =>
        {
            if (disposed || reported) { e.Cancel = true; return; }
            var address = WebAddress.Parse(e.Uri);
            if (address == null || automatic && !WebAddress.Automatic(address))
            {
                e.Cancel = true;
                Error(Words.RedirectStopped);
                return;
            }
            pendingFailure?.Cancel();
            latest = e.NavigationId;
            navigation = address;
            attachment = null;
            Later(() => Progress?.Invoke(address, true));
        };
        page.SourceChanged += (_, e) =>
        {
            // Same-document transitions (fragments and history.pushState)
            // don't necessarily raise NavigationCompleted.
            if (!disposed && !reported && !e.IsNewDocument && WebAddress.Parse(page.Source) is Uri address &&
                (!automatic || WebAddress.Automatic(address)))
                Later(() => Progress?.Invoke(address, false));
        };
        page.NavigationCompleted += (_, e) =>
        {
            if (disposed || reported || latest != e.NavigationId) return;
            if (e.IsSuccess && WebAddress.Parse(page.Source) is Uri address)
                Later(() => Progress?.Invoke(address, false));
            else _ = NavigationFailed(e.NavigationId);
        };
    }

    internal bool Muted
    {
        get => core?.IsMuted ?? true;
        set { if (!disposed && core != null) core.IsMuted = value; }
    }

    // Disposing during a WebView2 callback or while the controller is being
    // created can race its owning STA. Never navigate once cancellation wins.
    private void Later(Action action)
    {
        if (disposed || View.Dispatcher.HasShutdownStarted) return;
        View.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) action(); }));
    }

    internal static bool SameResource(Uri navigation, string url) =>
        WebAddress.Parse(url) is Uri address && navigation.Equals(address);

    internal static bool Attachment(string header)
    {
        int end = header.IndexOf(';');
        return (end == -1 ? header : header.Substring(0, end)).Trim().Equals("attachment", StringComparison.OrdinalIgnoreCase);
    }

    private async Task NavigationFailed(ulong id)
    {
        // Attachment navigation is reported as ConnectionAborted. DownloadStarting
        // can arrive much later. Keep its cancellation handler alive instead of
        // tearing down the view with a misleading network error after 250 ms.
        pendingFailure?.Cancel();
        using var request = pendingFailure = new CancellationTokenSource();
        try
        {
            await Task.Delay(250, request.Token);
            if (disposed || reported || id != latest) return;
            if (attachment != id) { Error(Words.PageFailed); return; }
            await Task.Delay(TimeSpan.FromSeconds(12), request.Token);
            if (!disposed && !reported && id == latest) Error(Words.NoDownload);
        }
        catch (OperationCanceledException) { }
        finally { if (pendingFailure == request) pendingFailure = null; }
    }

    private void Error(string message)
    {
        if (reported || disposed) return;
        reported = true;
        pendingFailure?.Cancel();
        Later(() => Failed?.Invoke(message));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pendingFailure?.Cancel();
        Progress = null;
        Closed = null;
        TitleChanged = null;
        Failed = null;
        if (!initializing) Release();
    }

    private void Release()
    {
        try
        {
            core?.Stop();
            // Only remove our random, verified InPrivate profile. The runtime
            // owns on-disk cleanup after the last browser process exits.
            if (OwnProfile()) core!.Profile.Delete();
        }
        catch (Exception) { /* A crashed browser may already be gone. */ }
        finally
        {
            core = null;
            View.Dispose();
        }
    }
}
