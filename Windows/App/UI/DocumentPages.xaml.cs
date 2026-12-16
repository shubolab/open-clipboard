using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenClipboard.Core;
using System.Windows.Input;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DocumentPages : UserControl
{
    private byte[]? document;
    private int pages;
    private bool tiff;
    private CancellationTokenSource? request;
    internal PageFrame? Current { get; private set; }
    internal int Position { get; private set; }
    internal int? TiffPosition => tiff && document != null ? Position : null;
    internal event Action? Changed;
    internal event Action<PageFrame>? CopyRequested;

    public DocumentPages()
    {
        InitializeComponent();
        Unloaded += (_, _) => Reset();
        SizeChanged += (_, _) => Badge.Visibility = ActualWidth >= 285 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Reset()
    {
        request?.Cancel();
        request = null;
        document = null;
        Position = pages = 0;
        Current = null;
        PageImage.Source = null;
        Visibility = Visibility.Collapsed;
    }

    internal void Open(byte[] bytes, int page = 0) => Open(bytes, page, 0);
    internal void Open(TiffPages images, int page = 0) => Open(images.Bytes, page, images.Length);

    private void Open(byte[] bytes, int page, int count)
    {
        Visibility = Visibility.Visible;
        if (document == bytes && tiff == (count != 0)) return;
        document = bytes;
        pages = count;
        tiff = count != 0;
        string type = FormatName.Text = tiff ? "TIFF" : "PDF";
        AutomationProperties.SetName(PageImage, type + Words.CurrentPageSuffix);
        AutomationProperties.SetName(Previous, Words.PreviousPagePrefix + type);
        AutomationProperties.SetName(Next, Words.NextPagePrefix + type);
        ShowPage(Math.Max(0, pages > 0 ? Math.Min(page, pages - 1) : page));
    }

    internal bool Handle(Key key, bool repeat, bool arrows)
    {
        if (!IsVisible || document == null) return false;
        if (key == Key.PageUp || arrows && key == Key.Left) { if (!repeat) Move(-1); }
        else if (key == Key.PageDown || arrows && key == Key.Right) { if (!repeat) Move(1); }
        else return false;
        return true;
    }

    private void Move(int delta)
    {
        int index = Position + delta;
        if (index >= 0 && index < pages) ShowPage(index);
    }

    private async void ShowPage(int index)
    {
        if (document == null) return;
        request?.Cancel();
        using var source = request = new CancellationTokenSource();
        Position = index;
        Current = null;
        PageImage.Source = null;
        Message.Visibility = Progress.Visibility = Visibility.Visible;
        Retry.Visibility = Visibility.Collapsed;
        Explanation.Text = string.Format(Words.RenderingPage, index + 1);
        UpdateButtons();
        try
        {
            PageFrame result;
            if (tiff)
            {
                var frame = await ArtworkProcess.ReadPage(document, index, source.Token, tiff: true);
                if (request != source) return;
                if (frame.Pages != pages) throw new InvalidDataException(Words.TiffMismatch);
                result = new PageFrame(index, frame.Pages, frame.Picture);
            }
            else result = await PdfRenderer.Render(document, index, source.Token);
            if (request != source) return;
            pages = result.Pages;
            Current = result;
            PageImage.Source = result.Picture;
            Message.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request != source) return;
            Progress.Visibility = Visibility.Collapsed;
            Retry.Visibility = Visibility.Visible;
            Explanation.Text = error is InvalidDataException ? error.Message : FormatName.Text + Words.PreviewUnavailable;
        }
        finally
        {
            if (request == source)
            {
                request = null;
                UpdateButtons();
            }
        }
    }

    private void UpdateButtons()
    {
        Previous.IsEnabled = Position > 0 && pages > 0;
        Next.IsEnabled = Position + 1 < pages;
        Counter.Text = pages == 0 ? "—" : $"{Position + 1}  /  {pages}";
        CopyPage.Visibility = CopyRequested == null ? Visibility.Collapsed : Visibility.Visible;
        CopyPage.IsEnabled = Current != null;
        Changed?.Invoke();
    }

    private void CopyClicked(object sender, RoutedEventArgs e)
    {
        if (Current != null) CopyRequested?.Invoke(Current);
    }

    private void RetryClicked(object sender, RoutedEventArgs e) => ShowPage(pages == 0 ? 0 : Position);
    private void PreviousClicked(object sender, RoutedEventArgs e) => Move(-1);
    private void NextClicked(object sender, RoutedEventArgs e) => Move(1);
}
