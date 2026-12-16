using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.UI;

public partial class InspectorWindow : Window
{
    private enum OriginKind { System, History, Drop }
    private readonly MainWindow panel;
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly SemaphoreSlim requests = new(1, 1);
    private ClipboardIndex? board;
    private StoredFormats? saved;
    private DroppedFormats? dropped;
    private Core.Clip? record;
    private OriginKind origin;
    private FormatPreview? preview;
    private CancellationTokenSource? pending, copying;
    private bool closed, showBytes, stale;
    private ClipFormat? Selected => Formats.SelectedItem as ClipFormat;
    private bool Busy => closed || TransferHost.Content != null;
    private const string DefaultHint = "↑ ↓ 选择格式    ·    Enter 读取    ·    Ctrl + H 切换字节    ·    F5 刷新剪贴板";

    internal InspectorWindow(MainWindow panel, bool demo)
    {
        this.panel = panel;
        InitializeComponent();
        Pdf.Changed += UpdatePage;
        if (demo) Heading.Text = Title = "剪贴板查看器 · 示例空间";
        SizeChanged += (_, _) =>
        {
            Info.Visibility = ActualWidth >= 884 ? Visibility.Visible : Visibility.Collapsed;
            LeftRail.Width = new GridLength(ActualWidth < 720 ? 198 : 230);
        };
        StateChanged += (_, _) => SizeIcon.Kind = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
        Closing += (_, e) =>
        {
            if (TransferHost.Content is TransferSheet sheet && !Dispatcher.HasShutdownStarted)
            {
                e.Cancel = true;
                sheet.RequestCancel();
            }
        };
        Closed += (_, _) => Stop();
        Deactivated += (_, _) => copying?.Cancel();
        watch.Tick += (_, _) => CheckSequence();
    }

    internal void Stop()
    {
        if (closed) return;
        closed = true;
        watch.Stop();
        CancelRead();
        board = null;
        saved = null;
        dropped = null;
        record = null;
        ClearView();
    }

    private void CheckSequence()
    {
        if (closed || stale || origin != OriginKind.System || board == null || board.Sequence == SystemClipboard.Sequence) return;
        stale = true;
        watch.Stop();
        pending?.Cancel();
        Read.IsEnabled = false;
        Progress.Visibility = Visibility.Collapsed;
        Status.Text = "系统剪贴板已更新。按 F5 刷新后查看新内容。";
        if (preview == null) Message("剪贴板已更新", "请刷新格式列表再读取。", "Refresh");
    }

    private void CancelRead()
    {
        pending?.Cancel();
        copying?.Cancel();
        pending = null;
    }

    private void ClearView()
    {
        preview = null;
        ResetActions();
        Pdf.Reset();
        Copy.ToolTip = "复制当前预览  Ctrl+C";
        Picture.Source = null;
        Body.Clear();
        Body.Visibility = Picture.Visibility = Progress.Visibility = Visibility.Collapsed;
        Blank.Visibility = Visibility.Visible;
        View.IsEnabled = Raw.IsEnabled = Copy.IsEnabled = false;
        Read.Visibility = Visibility.Collapsed;
        FormatName.Text = TypeName.Text = Selected?.Name ?? "未选择格式";
        FormatName.ToolTip = Selected?.Name;
        Code.Text = Selected == null ? "—" : Selected.Id + "  ·  " + Selected.Code;
        Position.Text = Selected == null ? "—" : $"{Formats.SelectedIndex + 1} / {Formats.Items.Count}";
        DataSize.Text = Selected == null ? "—" : "尚未读取";
        Caption.Text = Selected?.Label ?? "等待选择";
        Caption.ToolTip = Caption.Text;
        SetTab(View, false);
        SetTab(Raw, false);
    }

    private void Message(string title, string text, string icon = "Preview", bool retry = false)
    {
        Prompt.Text = title;
        Explanation.Text = text;
        EmptySymbol.Kind = icon;
        Read.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        Read.IsEnabled = !stale;
    }

    private void SetOrigin(OriginKind next, string title)
    {
        watch.Stop();
        CancelRead();
        stale = false;
        board = null;
        origin = next;
        OriginName.Text = title;
        OriginIcon.Kind = next switch { OriginKind.System => "Inspect", OriginKind.History => "Clock", _ => "Files" };
        Export.Visibility = Visibility.Collapsed;
        Formats.ItemsSource = null;
        ClearView();
        SourceLabel.Text = "—";
        Count.Text = "0";
        Subtitle.Text = title;
        Status.Text = DefaultHint;
    }

    private void Fill(ClipFormat[] formats, string source)
    {
        Count.Text = formats.Length.ToString();
        SourceLabel.Text = source;
        Subtitle.Text = $"{source}  ·  {formats.Length} 种格式";
        Formats.ItemsSource = formats;
        if (formats.Length == 0)
        {
            Message("没有可用格式", "复制新内容后按 F5 刷新，或将文件拖到左侧。", "Inspect");
            return;
        }
        // Explorer publishes shell bookkeeping before CF_HDROP. Keep the
        // native order and numbers but start on a previewable representation.
        int first = Array.FindIndex(formats, f => f.Files || f.Pdf || f.Text || f.Image || f.Plist);
        Formats.SelectedIndex = first >= 0 ? first : Math.Max(0, Array.FindIndex(formats, f => f.Memory));
        Formats.ScrollIntoView(Formats.SelectedItem);
        if (IsActive) Formats.Focus();
    }

    private async Task<T> ReadAsync<T>(CancellationToken token, Func<T> read)
    {
        // One native read at a time. A delayed owner cannot stall the UI or
        // cause repeated requests to create additional blocking threads.
        await requests.WaitAsync(token);
        try { return await Task.Run(() => { token.ThrowIfCancellationRequested(); return read(); }, token); }
        finally { requests.Release(); }
    }

    internal async void SystemSource(bool refresh = false)
    {
        if (Busy) return;
        if (!refresh && origin == OriginKind.System && board?.Sequence == SystemClipboard.Sequence) return;
        SetOrigin(OriginKind.System, "系统剪贴板");
        Message("正在读取格式", "只查看格式名称，尚未读取内容。");
        Progress.Visibility = Visibility.Visible;
        using var next = pending = new CancellationTokenSource();
        var token = next.Token;
        try
        {
            var preferences = panel.InspectorPreferences;
            var snapshot = await ReadAsync(token, () => SystemClipboard.Inspect(preferences, token));
            if (token.IsCancellationRequested) return;
            pending = null;
            board = snapshot;
            Fill(snapshot.Formats, snapshot.Source == "" ? "系统剪贴板" : SmartRule.SourceName(snapshot.Source));
            watch.Start();
            CheckSequence();
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) Message("暂时无法查看", MainWindow.FailureMessage(error), "Shield");
        }
        finally
        {
            if (pending == next) pending = null;
            if (!token.IsCancellationRequested) Progress.Visibility = Visibility.Collapsed;
        }
    }

    internal async void HistorySource(Core.Clip item)
    {
        if (Busy) return;
        SetOrigin(OriginKind.History, "历史记录 #" + item.Id);
        Message("正在读取记录", "不会更改当前系统剪贴板。");
        record = item;
        saved = null;
        using var next = pending = new CancellationTokenSource();
        try
        {
            var formats = await panel.LoadFormats(item, next.Token);
            if (next.IsCancellationRequested) return;
            pending = null;
            saved = formats;
            Fill(formats.Formats, SmartRule.SourceName(item.Source) + "  ·  #" + item.Id);
            Export.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            if (!next.IsCancellationRequested) Message("无法查看记录", MainWindow.FailureMessage(error), "Shield");
        }
        finally { if (pending == next) pending = null; }
    }

    internal void CheckHistory(Core.Clip[] items)
    {
        if (closed || record == null || items.Any(c => c.Id == record.Id && c.Digest == record.Digest)) return;
        saved = null;
        record = null;
        if (origin != OriginKind.History) return;
        if (TransferHost.Content is TransferSheet sheet) sheet.RequestCancel();
        SetOrigin(OriginKind.History, "历史记录");
        Message("这条记录已更改", "请从历史面板重新选择记录。", "Clock");
    }

    internal void DroppedSource(DroppedFormats input)
    {
        SetOrigin(OriginKind.Drop, "拖入内容");
        dropped = input;
        Fill(input.Formats, "拖入内容");
    }

    private void ChooseOrigin(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Origin, Placement = PlacementMode.Bottom };
        void Add(string label, OriginKind kind, Action select)
        {
            var option = new MenuItem { Header = label, InputGestureText = origin == kind ? "✓" : "" };
            option.Click += (_, _) => select();
            menu.Items.Add(option);
        }
        Add("系统剪贴板", OriginKind.System, () => SystemSource(true));
        if (record is Core.Clip item) Add("历史记录 #" + item.Id, OriginKind.History, () => HistorySource(item));
        if (dropped is DroppedFormats input) Add("拖入内容", OriginKind.Drop, () => DroppedSource(input));
        menu.IsOpen = true;
    }

    private void DragOverFormats(object sender, DragEventArgs e)
    {
        bool canDrop = !Busy && e.Data is ComData && (e.AllowedEffects & DragDropEffects.Copy) != 0;
        e.Handled = true;
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = canDrop ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LeaveFormats(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void DropFormats(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (Busy || e.Data is not ComData source || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        try
        {
            DroppedSource(SystemClipboard.InspectDrop(source));
            e.Effects = DragDropEffects.Copy;
        }
        catch (Exception error) { Status.Text = MainWindow.FailureMessage(error); }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (closed || !IsInitialized) return;
        CancelRead();
        ClearView();
        if (stale) { Message("剪贴板已更新", "按 F5 刷新后再查看。", "Refresh"); return; }
        Status.Text = DefaultHint;
        if (Selected is { Memory: false })
            Message("这是系统对象", "无法直接读取字节。位图请改选 CF_DIB 或 PNG。", "Shield");
        else Message("查看所选格式", "双击格式或按 Enter 读取内容。", "Preview", Selected != null);
    }

    private void InspectDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Formats, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: ClipFormat format }) return;
        e.Handled = true;
        Formats.SelectedItem = format;
        InspectSelected();
    }

    internal async void InspectSelected()
    {
        if (Busy || Selected is not ClipFormat format || pending != null) return;
        CheckSequence();
        if (stale) return;
        if (preview?.Format == format) { Display(false); return; }
        var preferences = panel.InspectorPreferences;
        var index = board;
        var history = saved;
        var drag = dropped;
        var choice = origin;
        using var next = pending = new CancellationTokenSource();
        var token = next.Token;
        Message("正在读取", "可随时切换格式。");
        Progress.Visibility = Visibility.Visible;
        try
        {
            var result = await ReadAsync(token, () => choice switch
            {
                OriginKind.System when index != null => SystemClipboard.InspectFormat(preferences, index, format, token),
                OriginKind.History when history != null => history.Read(format, token),
                OriginKind.Drop when drag != null => drag.Read(format, token),
                _ => throw new InvalidOperationException("来源已变化，请重新选择。")
            });
            CheckSequence();
            if (token.IsCancellationRequested || Selected != format || stale) return;
            preview = result;
            Display(false);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) Message("无法读取这个格式", MainWindow.FailureMessage(error), "Shield", format.Memory);
        }
        finally
        {
            if (pending == next) pending = null;
            if (!token.IsCancellationRequested) Progress.Visibility = Visibility.Collapsed;
        }
    }

    private static void SetTab(Button button, bool selected)
    {
        button.SetResourceReference(BackgroundProperty, selected ? "Card" : "Overlay");
        button.SetResourceReference(ForegroundProperty, selected ? "Accent" : "Secondary");
    }

    private void Display(bool hex)
    {
        if (preview == null) return;
        ResetActions();
        showBytes = hex || preview.HexOnly;
        SetTab(View, !showBytes);
        SetTab(Raw, showBytes);
        Blank.Visibility = Visibility.Collapsed;
        View.IsEnabled = !preview.HexOnly;
        Copy.IsEnabled = Raw.IsEnabled = true;
        Picture.Source = showBytes ? null : preview.Picture;
        Picture.Visibility = Picture.Source == null ? Visibility.Collapsed : Visibility.Visible;
        Body.TextWrapping = showBytes ? TextWrapping.NoWrap : TextWrapping.Wrap;
        Body.HorizontalScrollBarVisibility = showBytes ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Body.FontSize = showBytes ? 12 : 14;
        Body.Text = showBytes ? preview.Hex : preview.Text ?? "";
        bool paged = !showBytes && preview.Paged;
        Body.Visibility = Picture.Source != null || paged ? Visibility.Collapsed : Visibility.Visible;
        Body.ScrollToHome();
        DataSize.Text = $"{preview.Size:N0} 字节";
        string message = showBytes ? preview.Note != null && preview.HexOnly ? preview.Note :
            preview.Size > FormatPreview.HexLimit ? "仅显示前 4,096 字节" : "十六进制" :
            preview.Note ?? preview.Format.Category;
        Caption.Text = DataSize.Text + "  ·  " + message;
        Caption.ToolTip = Caption.Text;
        Copy.ToolTip = paged ? "复制当前页图片  Ctrl+C" : "复制当前预览  Ctrl+C";
        if (paged)
        {
            if (preview.Tiff != null) Pdf.Open(preview.Tiff);
            else Pdf.Open(preview.PdfBytes!);
            UpdatePage();
        }
        else Pdf.Visibility = Visibility.Collapsed;
        ShowActions();
        if (!stale) Status.Text = showBytes ? preview.HexOnly ? "Ctrl + C 复制字节摘录    ·    F5 刷新剪贴板" :
            "Ctrl + C 复制字节摘录    ·    Ctrl + H 恢复预览" :
            paths.Length > 0 ? "F4 快速查看    ·    Ctrl + C 复制路径    ·    Ctrl + H 切换字节" :
            paged ? "← → 翻页    ·    Ctrl + C 复制当前页图片    ·    Ctrl + H 切换字节" :
            "Ctrl + C 复制预览    ·    Ctrl + H 切换字节    ·    F5 刷新剪贴板";
    }

    private void UpdatePage()
    {
        if (showBytes || preview?.Paged != true) return;
        var frame = Pdf.Current;
        if (frame == null) copying?.Cancel();
        Copy.IsEnabled = frame != null;
        Caption.Text = DataSize.Text + "  ·  " + Pdf.FormatName.Text + (frame == null ? "" :
            $"  ·  {frame.Picture.PixelWidth:N0} × {frame.Picture.PixelHeight:N0} 像素");
        Caption.ToolTip = Caption.Text;
    }

    private async void CopyShown(bool selection)
    {
        if (Busy || preview == null || !Copy.IsEnabled || copying != null) return;
        var file = QuickFile;
        var frame = showBytes ? null : file?.Pdf.Current ?? Pdf.Current;
        var image = frame?.Picture ?? file?.Picture.Source as System.Windows.Media.Imaging.BitmapSource ??
            (Picture.Source == null ? null : preview.Picture);
        var content = file?.Document ?? Body;
        string text = selection && content.SelectionLength > 0 ? content.SelectedText : content.Text;
        using var next = copying = new CancellationTokenSource();
        try
        {
            await panel.CopyInspection(image, text, next.Token);
            if (!closed && !next.IsCancellationRequested)
            {
                CheckSequence();
                Status.Text = (frame != null ? $"已复制第 {frame.Page + 1} 页图片" : image == null ? "已复制预览文字" : "已复制预览图片") + (stale ? "  ·  按 F5 查看新剪贴板" : "");
            }
        }
        catch (Exception error) { if (!next.IsCancellationRequested) Status.Text = MainWindow.FailureMessage(error); }
        finally { if (copying == next) copying = null; }
    }

    private async void ExportClicked(object sender, RoutedEventArgs e)
    {
        if (!Busy && record != null && saved != null && origin == OriginKind.History &&
            await panel.ExportNative(this, record, saved) is string result && !closed) Status.Text = result;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (TransferHost.Content is TransferSheet sheet)
        {
            if (e.Key == Key.Escape) { e.Handled = true; sheet.RequestCancel(); }
            return;
        }
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control, none = mods == ModifierKeys.None;
        if (none && e.Key == Key.Escape || ctrl && e.Key == Key.W) Close();
        else if (none && e.Key == Key.F5 || ctrl && e.Key == Key.R) { if (!e.IsRepeat) SystemSource(true); }
        else if (none && (HandleFileKey(e.Key, e.IsRepeat) || Pdf.Handle(e.Key, e.IsRepeat, true))) { }
        else if (none && e.Key == Key.Return && Keyboard.FocusedElement is not Button)
        {
            if (!e.IsRepeat) InspectSelected();
        }
        else if (ctrl && e.Key == Key.H) { if (!e.IsRepeat) Display(!showBytes); }
        else if (ctrl && e.Key is Key.C or Key.Insert)
        {
            if (!e.IsRepeat) CopyShown(Body.IsKeyboardFocusWithin || QuickFile?.Document.IsKeyboardFocusWithin == true);
        }
        else if (ctrl && e.Key == Key.S && Export.IsVisible) { if (!e.IsRepeat) ExportClicked(Export, e); }
        else if (none && e.Key is Key.Up or Key.Down && !Body.IsKeyboardFocusWithin &&
                 QuickFile?.Document.IsKeyboardFocusWithin != true && Formats.Items.Count > 0)
        {
            Formats.SelectedIndex = Math.Max(0, Math.Min(Formats.Items.Count - 1, Formats.SelectedIndex + (e.Key == Key.Up ? -1 : 1)));
            Formats.ScrollIntoView(Formats.SelectedItem);
            Formats.Focus();
        }
        else return;
        e.Handled = true;
    }

    private void ReloadClicked(object sender, RoutedEventArgs e) => SystemSource(true);
    private void ViewClicked(object sender, RoutedEventArgs e) => Display(false);
    private void HexClicked(object sender, RoutedEventArgs e) => Display(true);
    private void ReadClicked(object sender, RoutedEventArgs e) => InspectSelected();
    private void CopyClicked(object sender, RoutedEventArgs e) => CopyShown(false);
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();
    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClicked(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
