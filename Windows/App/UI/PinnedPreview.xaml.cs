using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class PinnedPreview : Window
{
    private readonly MainWindow panel;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private CancellationTokenSource? copying;
    private bool closed, resizing;
    private Row row;
    internal DetailPage Detail { get; private set; }
    internal event Action<double, double>? SizeSaved;

    internal PinnedPreview(MainWindow panel, Row row, DetailPage? from)
    {
        this.panel = panel;
        this.row = row;
        InitializeComponent();
        Number.Text = "#" + row.Clip.Id;
        Title = Words.PreviewPrefix + Number.Text + " · Open Clipboard";
        Host.Content = Detail = PreviewPage(from);
        SetPin();
        timer.Tick += (_, _) => { timer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Message);
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
            copying?.Cancel();
            Detail.CancelPicture();
            Detail.Picture.Source = null;
        };
        if (row.Clip.Kind == Kind.Image) Loaded += LoadPicture;
    }

    private DetailPage PreviewPage(DetailPage? from = null, int? textOffset = null)
    {
        var page = new DetailPage(row, false, from == null ? null : new DetailPage.ReadingPosition(from), textOffset: textOffset);
        page.BindContent(panel, row);
        if (row.Clip.Kind == Kind.Image) page.EditRequested += () => panel.EditImage(row, this, page.ImageIndex);
        else if (row.Clip.Editable) page.EditRequested += () => panel.EditText(row, this);
        else page.Edit.Visibility = Visibility.Collapsed;
        page.TakeRequested += (plain, _) => { if (page == Detail) Copy(plain); };
        page.ConvertRequested += format => { if (page == Detail) Copy(true, format); };
        page.ExportRequested += () => panel.ExportItem(row, this);
        page.ShareRequested += () => panel.ShareItems(this, [row.Clip], () => !closed && page == Detail);
        page.OpenRequested += (value, action) => _ = panel.OpenTarget(row, value, action, this, page);
        return page;
    }

    private void LoadPicture(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadPicture;
        LoadCurrent();
    }

    private async void LoadCurrent()
    {
        var requested = row.Clip;
        try { await Detail.ReadPicture(panel, requested); }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (requested.Digest == row.Clip.Digest) Notice(MainWindow.FailureMessage(error)); }
    }

    private IntPtr Message(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (PanelPlacement.ResizeComplete(message, ref resizing) && WindowState == WindowState.Normal && !closed)
            SizeSaved?.Invoke(ActualWidth, ActualHeight);
        return IntPtr.Zero;
    }

    internal void Refresh(Core.Clip? item)
    {
        if (closed) return;
        if (item == null) { Close(); return; }
        bool changed = item.Digest != row.Clip.Digest;
        if (changed && row.Clip.LongText && item.Kind == Kind.Text && !item.HasFormatting)
        {
            int caret = Detail.TextPosition.Start;
            copying?.Cancel();
            Detail.ReleasePreview();
            row = new Row(item, row.Terms, DateTime.Now);
            Host.Content = Detail = PreviewPage(textOffset: caret);
            return;
        }
        if (changed && (item.Kind != Kind.Image || row.Clip.Kind != Kind.Image)) { Close(); return; }
        if (item == row.Clip) return;
        bool reclassified = item.Kind != row.Clip.Kind || item.IsImageGroup != row.Clip.IsImageGroup;
        row = new Row(item, row.Terms, DateTime.Now);
        if (reclassified)
        {
            Detail.ReleasePreview();
            Host.Content = Detail = PreviewPage();
            if (item.Kind == Kind.Image) LoadCurrent();
            return;
        }
        Detail.UpdateInfo(row);
        if (changed) { Detail.UpdateImage(row); LoadCurrent(); }
    }

    internal void Notice(string message)
    {
        if (closed) return;
        timer.Stop();
        Feedback.Text = message;
        Toast.Visibility = Visibility.Visible;
        timer.Start();
    }

    private async void Copy(bool plain, OutputFormat? style = null)
    {
        if (closed || copying != null) return;
        using var source = copying = new CancellationTokenSource();
        try
        {
            await panel.CopyLibrary([row.Clip], plain, style, source.Token);
            Notice(style is OutputFormat output ? Words.CopiedPrefix + TextOutput.Label(output)
                : plain && row.Clip.HasFormatting ? Words.CopiedPlain : Words.CopiedOk);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Notice(MainWindow.FailureMessage(error)); }
        finally { copying = null; }
    }

    private void SetPin()
    {
        if (Topmost) Stay.SetResourceReference(BackgroundProperty, "AccentSoft"); else Stay.ClearValue(BackgroundProperty);
        Stay.SetResourceReference(ForegroundProperty, Topmost ? "Accent" : "Secondary");
        Stay.ToolTip = Topmost ? Words.UnpinWindow : Words.PinnedWindow;
    }

    private void ToggleTop(object sender, RoutedEventArgs e) { Topmost = !Topmost; SetPin(); }
    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (TransferHost.Content is TransferSheet sheet)
        {
            if (e.Key == Key.Escape) { e.Handled = true; sheet.RequestCancel(); }
            return;
        }
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (Detail.HandleFindKey(e)) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control;
        bool shifted = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        bool shift = mods == ModifierKeys.Shift;
        bool bare = mods == ModifierKeys.None;
        if (key == Key.Escape || ctrl && key == Key.W) { if (!e.IsRepeat) Close(); }
        else if (key == Key.C && (!ctrl || !Detail.HasManualSelection) && panel.PasteKeys.Copy(mods, out var copyPlain))
        { if (!e.IsRepeat) Copy(copyPlain); }
        else if (key == Key.Enter && Keyboard.FocusedElement is not Button && panel.PasteKeys.Enter(mods, out var enterPlain))
        { if (!e.IsRepeat) Copy(enterPlain); }
        else if (ctrl && key == Key.S) { if (!e.IsRepeat) Detail.ExportItem(); }
        else if (ctrl && key == Key.E) { if (!e.IsRepeat) Detail.EditItem(); }
        else if ((ctrl || shifted) && key == Key.O)
        { if (!e.IsRepeat) Detail.ChooseTarget(open: true, locate: shifted); }
        else if (key == Key.F3 && (bare || shift) || key == Key.G && (ctrl || shifted)) Detail.Jump(shift || shifted);
        else if (bare && key is Key.Left or Key.Right && Detail.Paged) Detail.Flip(key == Key.Left ? -1 : 1);
        else return;
        e.Handled = true;
    }
}
