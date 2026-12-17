using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow : Window
{
    private readonly History history;
    private readonly SerialWorker worker;
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer activityDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly DispatcherTimer retention = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer retryKeys = new() { Interval = TimeSpan.FromSeconds(30) };
    private Preferences preferences;
    internal bool LoadWebPages => preferences.LoadWebPages;
    internal bool NotificationsUnavailable => desktop?.Watch.Registered == false;
    private readonly SourceIcons sourceIcons;
    private Clip[] items;
    private string filter = Filter.All;
    private ClipGroup[] groups;
    private ClipGroup[] visibleGroups;
    private ClipGroup ActiveGroup => visibleGroups.FirstOrDefault(g => g.Key == filter) ?? visibleGroups[0];
    private Row? Selected => List.SelectedItem as Row;
    private long? SelectedId => Selected?.Clip.Id;
    private string Shortcut => desktop?.Shortcut ?? preferences.HotKey;
    private bool CanPaste => !standalone && (editorTarget?.CanInsert == true || target?.Available == true) && preferences.AutoPaste;
    private string TargetName => editorTarget != null ? Words.TextEditor : Row.DisplaySource(SystemClipboard.ProcessName(target?.Handle ?? IntPtr.Zero)) is { Length: > 0 } name ? name : Words.LastApp;
    private Tray? tray;
    private Desktop? desktop;
    private IntPtr handle;
    private Desktop.Destination? target;
    private bool followTarget, handingOff;
    private long? mouseDownId;
    private bool exiting, writing, loading, menuOpen, transient, composingSearch;
    private bool inEditor => Page.Content is DetailPage { Editing: true } or TitlePage or GroupEditor or ExclusionEditor or QuickRulePage;
    private CancellationTokenSource? pending;
    private CancellationTokenSource? searchToken;
    private int reading;
    private bool Busy => loading || reading > 0;
    private Removal? removed;
    private long[]? confirmingDelete;
    private Action? undo;
    private int request;
    private DateTime lastHide = DateTime.MinValue;

    internal TargetOpener Targets { get; }
    internal CardThumbnails CardThumbnails { get; }

    internal MainWindow(History history, SerialWorker worker, TargetOpener? targets = null, ILoginStartup? login = null,
        SourceIcons? icons = null, IRestartRegistration? restart = null, bool interrupted = false, Func<DateTime>? localNow = null)
    {
        this.localNow = localNow ?? (() => DateTime.Now);
        Targets = targets ?? new TargetOpener();
        this.history = history;
        sourceIcons = icons ?? new SourceIcons();
        this.login = history.IsDemo ? null : login;
        loginState = new(history.IsDemo ? LoginStatus.Demo : login == null ? LoginStatus.Portable : LoginStatus.Loading);
        this.worker = worker;
        CardThumbnails = new CardThumbnails(ReadSnapshot);
        preferences = history.Settings.Clone();
        this.restart = history.IsDemo ? null : restart;
        restartSuggestion = interrupted;
        if (preferences.OfferRestart) ApplyRestart(true);
        items = history.Items;
        groups = history.Groups;
        hideExtraGroups = preferences.HideExtraGroups;
        visibleGroups = NavigationGroups();
        layout = history.Layout;
        filter = StartGroup;
        InitializeComponent();
        if (history.IsDemo)
        {
            Title = Words.DemoTitle;
            Heading.Text = Words.Demo;
            Heading.ToolTip = Words.DemoHelp;
        }
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            if (List.Tag != null) NumberVisibleRows();
            QueueSelectionStatus();
        }));
        List.IsVisibleChanged += (_, _) => QueueSelectionStatus();
        Footer.IsVisibleChanged += (_, _) => QueueSelectionStatus();
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            ++mouseGesture;
            if (e.ClickCount == 1)
            {
                dragStart = e.GetPosition(this);
                var row = Ancestor<Button>(e.OriginalSource) == null
                    ? Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext as Row : null;
                mouseDownId = row?.Clip.Id;
                doubleSelection = row != null && Multiple && List.SelectedItems.Contains(row) ? SelectionFor(row) : null;
            }
            CancelSelection();
        };
        Search.PreviewMouseLeftButtonDown += (_, _) => { CancelSelection(); pending?.Cancel(); };
        TextCompositionManager.AddPreviewTextInputStartHandler(Search, (_, _) =>
        {
            composingSearch = true;
            Targets.Cancel(this);
            CancelSelection();
            pending?.Cancel();
        });
        Search.AddHandler(TextCompositionManager.TextInputEvent,
            new TextCompositionEventHandler((_, _) => composingSearch = false), true);
        Search.LostKeyboardFocus += (_, _) => composingSearch = false;
        Brand.Source = Examples.Art("Brand");
        Illustration.Source = Examples.Art("Welcome");
        BuildTabs();
        activityDelay.Tick += (_, _) => { activityDelay.Stop(); UpdateActivity(show: true); };
        toastTimer.Tick += (_, _) => ClearNotice();
        undoTimer.Tick += (_, _) => ForgetUndo();
        sampleUndoTimer.Tick += (_, _) => ForgetSampleUndo();
        clock.Tick += (_, _) => CheckCalendar();
        IsVisibleChanged += (_, _) =>
        {
            ScheduleCalendar();
            if (IsVisible && !HistorySuspended)
            {
                if (!switchingMode && List.ItemsSource == null) Refresh();
            }
            else follow.Stop();
            UpdateActivity();
        };
        // Keep the footer accurate as the user moves between applications.
        // Poll only while a pinned shortcut panel is visible in the background.
        follow.Tick += (_, _) =>
        {
            if (!Topmost || !followTarget || !IsVisible || IsActive || exiting) { follow.Stop(); return; }
            if (writing || menuOpen) return;
            IntPtr previous = Desktop.Foreground;
            if (previous == handle || previous == IntPtr.Zero || previous == target?.Handle && target.Available) return;
            if (editorTarget != null && new WindowInteropHelper(editorTarget).Handle == previous) return;
            CaptureDestination(previous, true);
            UpdateStatus();
        };
        Activated += (_, _) => follow.Stop();
        SizeChanged += (_, _) => { AdjustEmpty(); UpdateFrame(); FitQuickList(); };
        QuickPane.SizeChanged += (_, _) => QuickList.Narrow = QuickListColumn.ActualWidth < 372;
        ResultsSurface.SizeChanged += (_, _) => FitFooter();
        StateChanged += (_, _) => StateChangedByUser();
        Deactivated += (_, _) =>
        {
            CancelPreviewDrag();
            if (!switchingMode && returnTarget != null)
            {
                returnTarget = null;
                UpdateFrame();
            }
            CancelSelection();
            if (Page.Content is ShortcutPage keys) keys.StopRecording();
            List.Tag = null;
            if (Topmost && followTarget && IsVisible && !exiting) follow.Start();
            if (handingOff || switchingMode || openingPicker || draggedRows != null || draggedTab != null) return;
            pending?.Cancel();
            if (transient && !Topmost && !menuOpen && !choosingFile && Page.Content == null && !exiting && IsVisible)
                Dismiss();
        };
        Closing += OnClosing;
        UpdateStatus();
    }

    internal void Connect()
    {
        retention.Tick += async (_, _) =>
        {
            if (preferences.Retention == 0 || exiting) return;
            try
            {
                var snapshot = await worker.Run(() => history.Prune(DateTime.UtcNow) ? history.Items : null);
                if (exiting || snapshot == null) return;
                ApplySnapshot(snapshot, groups);
                if (IsVisible) Refresh(SelectedId);
            }
            catch (Exception error) { ShowFailure(error); }
        };
        retention.Start();
        var listener = AttachClipboard();
        retryKeys.Tick += (_, _) =>
        {
            if (!exiting && RegisterShortcuts(preferences)) UpdateStatus();
        };
        RegisterShortcuts(preferences);
        listener.ShortcutPressed += OnShortcut;
        listener.ThemeChanged += () =>
        {
            if (preferences.Theme == "System") Theme.Apply(preferences.Theme);
        };
        tray = new Tray(Dispatcher, () => Open(fromTray: !RecallWindow), () => Open(), () => Toggle(false),
            () => { Open(); if (!inEditor) Settings(); }, TogglePause,
            SaveCurrent, () => ConfirmClear(true), () => ShowDatabase(), () => ShowInspector(),
            section => { Open(); if (!inEditor) Guide(section); }, SetWatch, RefreshLogin, ToggleLogin, ReviewRestart, Exit);
        RefreshLogin();
        UpdateStatus();
        ObserveMemory();
        if (items.Any(c => c.NeedsBookmarkIndex)) IndexPreviousBookmarks();
    }

    private async void IndexPreviousBookmarks()
    {
        try
        {
            while (!exiting)
            {
                var batch = await worker.Run(() =>
                {
                    var result = history.IndexBookmarks();
                    return (result.More, result.Found, history.Items);
                });
                if (exiting) return;
                if (batch.Found > 0)
                {
                    ApplySnapshot(batch.Items, groups);
                    if (IsVisible) Refresh(SelectedId, resumeOffset: Scroller?.VerticalOffset);
                }
                else items = batch.Items;
                if (!batch.More) return;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        catch (Exception) { /* An unreadable old attachment must not interrupt clipboard capture. */ }
    }

    private void SetWatch(WatchMode mode)
    {
        if (exiting || preferences.Watch == mode) return;
        var next = preferences.Clone();
        next.Watch = mode;
        _ = SavePreferences(next);
    }

    internal Desktop AttachClipboard(bool listen = true)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        handle = new WindowInteropHelper(this).EnsureHandle();
        desktop = new Desktop(handle, listen);
        desktop.Configure(preferences);
        desktop.SettingsKey += SettingsFromKeyboard;
        desktop.KeyboardLayoutChanged += () => Dispatcher.BeginInvoke(new Action(RefreshKeyboardLabels));
        RefreshKeyboardLabels();
        desktop.Resized += SaveWindowSize;
        desktop.Moved += SaveWindowOrigin;
        desktop.Changed += sequence => Capture(sequence, false);
        desktop.TimeChanged += SystemTimeChanged;
        desktop.Activating += previous =>
        {
            // Only a pinned panel opened via the global shortcut follows focus.
            // No system-wide focus hook, and no stale target from a tray launch.
            if (!Topmost || !followTarget || !IsVisible || exiting || menuOpen || previous == handle) return;
            if (handingOff) pending?.Cancel();
            if (target?.Handle == previous && target.Available && Desktop.Foreground != previous) return;
            CaptureDestination(previous, true);
            UpdateStatus();
        };
        return desktop;
    }

    internal void Disconnect()
    {
        exiting = true;
        memorySignals?.Dispose();
        memorySignals = null;
        CardThumbnails.Clear();
        CancelPreviewDrag();
        (Page.Content as DetailPage)?.CancelPicture();
        CancelTitles();
        foreach (var preview in previews.Values.ToArray()) preview.Close();
        database?.Stop();
        inspector?.Stop();
        pending?.Cancel();
        searchToken?.Cancel();
        countWork?.Cancel();
        desktop?.Dispose();
        desktop = null;
        tray?.Dispose();
        tray = null;
        clock.Stop();
        retention.Stop();
        retryKeys.Stop();
        follow.Stop();
        toastTimer.Stop();
        activityDelay.Stop();
        undoTimer.Stop();
        sampleUndoTimer.Stop();
    }

    private bool RegisterShortcuts(Preferences next, Preferences? previous = null)
    {
        if (desktop == null) return true;
        if (!desktop.Bindings.Apply(next, previous)) return false;
        retryKeys.IsEnabled = desktop.Bindings.NeedsRetry(next);
        return true;
    }

    private void OnShortcut(GlobalAction action)
    {
        if (markup != null && action == GlobalAction.History) { ActivateEditor(); return; }
        if (exiting || choosingFile || menuOpen) return;
        if (Page.Content is ShortcutPage { Recording: true } listener && IsActive)
        {
            listener.CaptureBinding(ActiveBinding(action));
            return;
        }
        switch (action)
        {
            case GlobalAction.History: Toggle(true); break;
            case GlobalAction.Plain: _ = QuickPaste(); break;
            case GlobalAction.Pause: TogglePause(); break;
            case GlobalAction.Pointer: Open(true, forcePointer: true); break;
            case GlobalAction.ClearClipboard: ConfirmClear(true); break;
            case GlobalAction.ClearHistory: ConfirmClear(false); break;
            case GlobalAction.Inspector: ShowInspector(); break;
        }
    }

    private bool RecallWindow => preferences.RecallStandalone && standalone && (IsVisible || HistorySuspended);

    internal void Toggle(bool fromKeyboard)
    {
        if (exiting || ActivateFileTransfer() || ActivateEditor() || choosingFile) return;
        if (RecallWindow)
        {
            if (!fromKeyboard && IsVisible && !HistorySuspended)
            {
                if (writing || menuOpen || draggedRows != null || draggedTab != null) return;
                SuspendHistory();
                Hide();
                ClearNotice();
                return;
            }
            if (fromKeyboard && IsVisible && IsActive && !HistorySuspended) return;
            var previous = fromKeyboard ? Desktop.Destination.Capture(Desktop.Foreground, handle) : null;
            Open();
            if (previous != null && IsVisible && standalone && Page.Content == null)
            {
                returnTarget = previous;
                UpdateFrame();
            }
            return;
        }
        if (IsVisible && IsActive && !inEditor && !Topmost)
        {
            Dismiss();
            return;
        }
        if (!fromKeyboard && (DateTime.UtcNow - lastHide).TotalMilliseconds < 250) return;
        Open(fromKeyboard, !fromKeyboard);
    }

    internal void Open(bool rememberTarget = false, bool fromTray = false, bool forcePointer = false, ClipLink? link = null,
        bool floating = false)
    {
        if (exiting || ActivateFileTransfer() || ActivateEditor()) return;
        if (choosingFile)
        {
            if (TransferHost.Content != null) Activate();
            else if (inspector?.TransferHost.Content != null) inspector.Activate();
            else database?.ActivateTransfer();
            return;
        }
        // Moving an active popup must not replace its original destination
        // with our own HWND, reset a selection, or select all search text.
        if (forcePointer && IsVisible && transient && handle != IntPtr.Zero && (IsActive || Desktop.Foreground == handle))
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            readerAnchor = null;
            PanelPlacement.Apply(handle, IntPtr.Zero, layout, false, PanelAnchor.Pointer);
            UpdatePreviewNavigation(opening: true);
            return;
        }
        pending?.Cancel();
        returnTarget = null;
        transient = rememberTarget || fromTray || floating;
        var previous = Desktop.Foreground;
        followTarget = rememberTarget;
        if (!rememberTarget || !Topmost || previous != handle)
            CaptureDestination(previous, rememberTarget);
        bool resuming = !IsVisible;
        bool changing = standalone == transient;
        switchingMode = true;
        try
        {
            if (changing) ChangeMode();
            if (changing || forcePointer) WindowState = WindowState.Normal;
            else if (WindowState == WindowState.Minimized)
                WindowState = standalone && maximizedBeforeMinimize ? WindowState.Maximized : WindowState.Normal;
            if ((resuming && !HistorySuspended || changing || forcePointer) && handle != IntPtr.Zero)
            {
                var mode = forcePointer ? PanelAnchor.Pointer : standalone ? PanelAnchor.Previous :
                    fromTray && preferences.Anchor != PanelAnchor.Previous ? PanelAnchor.Taskbar : preferences.Anchor;
                ShowInTaskbar = standalone || preferences.FloatInTaskbar;
                if (WindowState == WindowState.Normal)
                {
                    readerAnchor = null;
                    PanelPlacement.Apply(handle, target?.Handle ?? IntPtr.Zero, layout, standalone, mode,
                        fromTray ? tray?.LastClick : null);
                    if (Page.Content is DetailPage) UpdatePreviewNavigation(opening: true);
                }
            }
            if (resuming) Show();
            UpdateFrame();
        }
        finally { switchingMode = false; }
        if (handle != IntPtr.Zero)
        {
            Activate();
            Desktop.SetForegroundWindow(handle);
        }
        if (rememberTarget && Page.Content is GuidePage) ShowHistory();
        bool waking = HistorySuspended;
        if (waking)
        {
            if (link == null) ResumeHistory();
            else { suspended = null; ScheduleCalendar(); }
        }
        if (Page.Content == null)
        {
            CancelSelection();
            if (link != null) SelectLinked(link);
            else if (resuming && !waking) Reopen();
            if (!waking || !List.IsKeyboardFocusWithin) FocusBrowser(selectSearch: !waking);
        }
        if (retryKeys.IsEnabled) RegisterShortcuts(preferences);
        UpdateStatus();
        if (link != null) return;
        if (ShowRecoveryNotice()) return;
        if (Shortcut != preferences.HotKey)
            Notice(Shortcut == "" ? Words.HotkeyConflict : Words.FallbackKey + Shortcut);
        else if (history.IsDemo && !transient) Notice(Words.DemoToast);
    }

    private void Dismiss(long[]? confirmed = null)
    {
        Targets.Cancel(this);
        CancelShare(this);
        if (TransferHost.Content is ISheet sheet) { sheet.RequestCancel(); return; }
        if (inspector?.TransferHost.Content is ISheet raw) { raw.RequestCancel(); return; }
        if (!MayDiscard()) return;
        if (IsVisible) RememberView(confirmed);
        returnTarget = null;
        target = null;
        editorTarget = null;
        followTarget = false;
        var reader = Page.Content as DetailPage;
        if (Page.Content != null) ShowHistory();
        reader?.ReleasePreview();
        lastHide = DateTime.UtcNow;
        Hide();
        ClearNotice();
        suspended = resumingView = null;
        ReleaseResults();
        filter = Filter.All;
        Search.Clear();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!exiting && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            Dismiss();
        }
    }

    internal async void Exit()
    {
        if (exiting || requestingExit) return;
        if (transfer != null)
        {
            requestingExit = true;
            try { if (!await StopFileTransfer()) return; }
            finally { requestingExit = false; }
        }
        if (changingLogin)
        {
            quitAfterLogin = true;
            Notice(Words.QuitAfterLogin);
            return;
        }
        if (markup != null)
        {
            var editor = markup;
            editor.Close();
            if (editor.IsVisible) return;
        }
        if (TransferHost.Content is ISheet sheet) { sheet.RequestCancel(); return; }
        if (database?.TransferHost.Content is ISheet dataSheet) { dataSheet.RequestCancel(); return; }
        if (inspector?.TransferHost.Content is ISheet inspectorSheet) { inspectorSheet.RequestCancel(); return; }
        if (requestingExit || !MayDiscard()) return;
        requestingExit = true;
        try
        {
            ++opening;
            foreach (var draft in editors.ToArray())
                if (!await draft.RequestClose()) return;
        }
        finally { requestingExit = false; }
        exiting = true;
        Application.Current.Shutdown();
    }

    private readonly DiagnosticLog diagnostics = new();

    internal void RefreshKeyboardLabels()
    {
        if (exiting) return;
        string comma = KeyboardLayout.Display("Ctrl+,");
        System.Windows.Automation.AutomationProperties.SetAcceleratorKey(SettingsButton, comma);
        SettingsButton.ToolTip = Words.SettingsTip.Replace("Ctrl+,", comma);
        UpdateGroupKeys();
        if (Page.Content is SettingsPage settings) settings.ShowFooter.ToolTip = KeyboardLayout.Display("Ctrl + /");
        if (Page.Content is ShortcutPage shortcuts) shortcuts.Sync(preferences);
        if (Page.Content is GuidePage guide) guide.Sync(preferences);
    }

    private void UpdateStatus()
    {
        PreviewColors.Configure(!preferences.OriginalRichColors);
        if (desktop != null)
        {
            desktop.Configure(preferences);
            diagnostics.Settings(true, preferences.Paused, Shortcut.Length > 0, Shortcut == preferences.HotKey,
                preferences.AutoPaste, desktop.Watch);
        }
        diagnostics.Restart(RestartState);
        tray?.SuggestRestart(CanSuggestRestart);
        UpdateGroupKeys();
        Footer.Visibility = preferences.HideFooter ? Visibility.Collapsed : Visibility.Visible;
        RecordDot.SetResourceReference(ShapeFill, preferences.Paused ? "Amber" : "Success");
        RecordStatus.Text = preferences.Paused ? Words.PausedShort : Words.Recording;
        RecordButton.ToolTip = preferences.Paused ? Words.ResumeClipboard : Words.PauseClipboard;
        System.Windows.Automation.AutomationProperties.SetName(RecordButton, (string)RecordButton.ToolTip);
        tray?.Update(Shortcut, preferences, ActiveBinding(GlobalAction.Pause), ActiveBinding(GlobalAction.ClearClipboard),
            ActiveBinding(GlobalAction.Inspector));
        HideWindow.ToolTip = preferences.TrayVisible(Shortcut) ? Words.HideTip : Words.HideBackgroundTip;
        System.Windows.Automation.AutomationProperties.SetName(HideWindow, (string)HideWindow.ToolTip);
        if (Page.Content is SettingsPage settings) settings.Sync(preferences);
        if (Page.Content is ShortcutPage shortcuts) shortcuts.Sync(preferences);
        if (Page.Content is PrivacyPage rules) rules.Sync(preferences);
        if (Page.Content is GuidePage guide) guide.Sync(preferences);
        SetConfirmation();
        FitFooter();
        if (Page.Content is DetailPage detail) SetPreviewDestination(detail);
        FitWindowButtons();
        if (Topmost) StayButton.SetResourceReference(BackgroundProperty, "AccentSoft"); else StayButton.ClearValue(BackgroundProperty);
        StayButton.SetResourceReference(ForegroundProperty, Topmost ? "Accent" : "Secondary");
        StayButton.ToolTip = standalone ? (Topmost ? Words.UnpinWindow : Words.PinnedWindow) :
            (Topmost ? Words.Unstick : Words.Sticky);
        System.Windows.Automation.AutomationProperties.SetName(StayButton, (string)StayButton.ToolTip);
    }

    private static readonly DependencyProperty ShapeFill = System.Windows.Shapes.Shape.FillProperty;

    private void UpdateActivity(bool show = false)
    {
        if (!IsVisible || HistorySuspended || exiting || !Busy && !writing)
        {
            activityDelay.Stop();
            Activity.Visibility = Visibility.Collapsed;
        }
        else if (show || Activity.Visibility == Visibility.Visible)
        {
            Activity.Text = reading > 0 ? Words.ReadingClipboard : writing ? pasteProgress ?? Words.LoadingClip :
                Search.Text.Trim().Length > 0 ? Words.Searching : Words.LoadingHistory;
            Activity.Visibility = Visibility.Visible;
        }
        else if (!activityDelay.IsEnabled) activityDelay.Start();
    }

    internal async void Refresh(long? select = null, long[]? confirmed = null, double? resumeOffset = null,
        bool? reverse = null, bool holdViewport = false)
    {
        if (HistorySuspended || !IsVisible || exiting) return;
        Targets.Cancel(this);
        searchToken?.Cancel();
        int version = ++request;
        if (holdViewport) anchoredRequest = version;
        var now = localNow();
        var entries = items;
        var category = ActiveGroup;
        if (resumingView is { } waking && (waking.View.Section != category.Key || waking.View.Search != Search.Text))
            resumingView = null;
        if (IsVisible && layout.LastGroup != category.Key) RememberLayout(layout.With(group: category.Key));
        ApplyLayout();
        // WPF collapses an extended selection on the first click of a double
        // click. Restore what was actually delivered, including after reordering.
        var group = confirmed ?? (select != null && Multiple ? OrderedSelection().Select(r => r.Clip.Id).ToArray() : null);
        bool reversed = reverse ?? (Multiple && List.SelectionLead < anchor);
        string query = Search.Text.Trim();
        foreach (var tab in Tabs.Children.OfType<Button>().Concat(SideTabs.Children.OfType<Button>()))
        {
            bool active = (string)tab.Tag == category.Key;
            tab.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
            if (active) tab.SetResourceReference(BackgroundProperty, "AccentSoft");
            else tab.ClearValue(BackgroundProperty);
            tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        CountSidebar();
        RevealGroup();
        Row[] rows;
        if (ClipLink.Exact(query, history.IsDemo) == null &&
            (entries.Length > 50 || entries.Any(c => c.Text.Length > 32768)))
        {
            loading = true;
            UpdateActivity();
            List.IsHitTestVisible = Empty.IsHitTestVisible = false;
            var cancellation = searchToken = new CancellationTokenSource();
            var token = cancellation.Token;
            try
            {
                if (query != "") await Task.Delay(35, token);
                rows = await Task.Run(() => Results.Find(entries, category, query, now, token, history.IsDemo), token);
            }
            catch (OperationCanceledException) { return; }
            finally
            {
                if (searchToken == cancellation) searchToken = null;
                cancellation.Dispose();
            }
            if (request != version || exiting) return;
        }
        else rows = Results.Find(entries, category, query, now, demo: history.IsDemo);
        loading = false;
        UpdateActivity();
        if (holdViewport) resumeOffset = OffsetAfterCopy(rows);
        List.IsHitTestVisible = Empty.IsHitTestVisible = true;
        ClearNumbers();
        sourceIcons.Attach(rows);
        // WPF can hold the default view of an immutable array until further
        // binding activity. Give this result set its own disposable lifetime.
        List.ItemsSource = new System.Windows.Data.ListCollectionView(
            rows.Length > 256 ? new IndexedRows<Row>(rows) : rows);
        if (resumingView is { } saved)
        {
            resumingView = null;
            RestoreSuspendedRows(rows, saved, version);
            resumeOffset = null;
        }
        else if (holdViewport && confirmed is { Length: 0 })
        {
            List.UnselectAll();
        }
        else if (resumeOffset != null && confirmed is { Length: > 0 } &&
            confirmed.Except(rows.Select(r => r.Clip.Id)).Any())
        {
            CancelSelection(keepDigit: true);
            List.UnselectAll();
            Notice(holdViewport ? Words.SelectedChanged : Words.LastClipChanged);
        }
        else RestoreRows(rows, select, group, reversed);
        if (resumeOffset != null) RestoreOffset(resumeOffset.Value, version);
        UpdateCount();
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Length == 0) UpdateEmpty(query);
        UpdatePreviewNavigation();
        ResumeSelection();
    }

    private void UpdateEmpty(string query)
    {
        bool help = query.Length == 0 && filter == Filter.All;
        string key = Shortcut.Length == 0 ? Words.ClickTray : Words.PressPrefix + Shortcut;
        EmptyTitle.Text = query.Length > 0 ? Words.NoMatches
            : !help ? filter == Filter.Pinned ? Words.NoPinsYet : Words.Quoted(ActiveGroup.Label) + Words.EmptyGroupSuffix
            : preferences.Paused ? Words.Paused : Words.NoHistory;
        EmptyText.Text = query.Length > 0 ? Words.SearchHint
            : !help ? filter == Filter.Pinned ? Words.PinEmptyHint : ActiveGroup.Regular ? Words.AddEmptyHint : Words.SmartEmptyHint
            : preferences.Paused ? Words.ResumeHint
            : Words.FirstCopyHelp + key + Words.RetrieveHelp;
        if (ClipLink.Exact(query, history.IsDemo) is long id)
        {
            EmptyTitle.Text = id == 0 ? Words.DifferentWorkspace : Words.MissingClip;
            EmptyText.Text = id == 0 ? Words.WorkspaceHelp : filter == Filter.All ?
                Words.MissingClipHelp : Words.MissingIdHelp;
        }
        EmptyTitle.ToolTip = EmptyTitle.Text;
        EmptyButton.Content = query.Length > 0 ? Words.ClearSearch : !help ? Words.ViewAll
            : preferences.Paused ? Words.Resume : Words.TrySamples;
        AdjustEmpty();
    }

    private void AdjustEmpty()
    {
        Illustration.Visibility = ActualHeight < 492 ? Visibility.Collapsed : Visibility.Visible;
        Illustration.Height = ActualHeight < 570 ? 72 : 124;
    }

    internal void ChangeFilter(string next, bool reset = false)
    {
        CancelSelection();
        pending?.Cancel();
        if (next == Filter.All && allHidden) { RevealAll(); reset = true; }
        if (!visibleGroups.Any(g => g.Key == next)) next = visibleGroups[0].Key;
        if (filter != next || reset)
        {
            bool leaveLink = filter != next && linkedSearch;
            filter = next;
            if (leaveLink) Search.Clear();
            else Refresh();
        }
        else RevealGroup();
        if (IsVisible && Page.Content == null) FocusBrowser();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        if (!restoring) linkedSearch = false;
        CancelSelection();
        pending?.Cancel();
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchHint.Visibility = !List.Narrow ? Placeholder.Visibility : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (IsVisible && !restoring) Refresh();
    }

    private void SearchFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        SearchFrame.SetResourceReference(BorderBrushProperty, Search.IsKeyboardFocused ? "Focus" : "Edge");

    private void ClearClicked(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    private void CloseClicked(object sender, RoutedEventArgs e) => Dismiss();
    private void StayClicked(object sender, RoutedEventArgs e) => TogglePin();

    private void TogglePin()
    {
        Topmost = !Topmost;
        UpdateStatus();
        if (Page.Content == null) Search.Focus();
    }
    private void BackClicked(object sender, RoutedEventArgs e) => Back();
    private void PauseClicked(object sender, RoutedEventArgs e)
    {
        // After a mouse click, Space should return to preview and Enter to
        // paste. Tab users can continue operating the focused toggle.
        if (InputManager.Current.MostRecentInputDevice is MouseDevice or StylusDevice && Page.Content == null)
            FocusBrowser();
        TogglePause();
    }
    private void NewClicked(object sender, RoutedEventArgs e) => NewMenu();
    private void SettingsClicked(object sender, RoutedEventArgs e) => Settings();
    private void UndoClicked(object sender, RoutedEventArgs e)
    {
        if (confirmingDelete != null) ConfirmDeletion();
        else UndoLast();
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || Ancestor<Button>(e.OriginalSource) != null) return;
        if (standalone && e.ClickCount == 2) ToggleMaximize();
        else DragMove();
    }

    private static T? Ancestor<T>(object source) where T : DependencyObject
    {
        var element = source as DependencyObject;
        while (element != null && element is not T)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as T;
    }

    private void Notice(string text, Action? revert = null)
    {
        ClearNotice();
        if (tray != null && !IsVisible) { tray.Notice(text); return; }
        ToastText.Text = text;
        undo = revert;
        UndoButton.Content = Words.Undo;
        UndoButton.Visibility = revert != null ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Interval = TimeSpan.FromSeconds(undo == null ? 2.6 : 12);
        toastTimer.Start();
    }

    private void ClearNotice()
    {
        toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
        RecoveryDetails.Visibility = Visibility.Collapsed;
        undo = null;
        confirmingDelete = null;
    }

    private void ForgetUndo()
    {
        undoTimer.Stop();
        removed = null;
        if (undo == Restore)
        {
            ClearNotice();
            if (CanUndoSamples && IsVisible && Page.Content == null)
                Notice(Words.UndoSamplesHelp, UndoSamples);
        }
    }

    internal void UndoLast()
    {
        if (removed != null) Restore();
        else if (CanUndoSamples) UndoSamples();
        else if (undo != UndoSamples) undo?.Invoke();
    }
}
