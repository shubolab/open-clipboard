using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class PdfView : UserControl
{
    private byte[]? document;
    private int pages;
    private CancellationTokenSource? request;
    internal PdfFrame? Current { get; private set; }
    internal int Position { get; private set; }
    internal event Action? Changed;
    internal event Action<PdfFrame>? CopyRequested;

    public PdfView()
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

    internal void Open(byte[] bytes, int page = 0)
    {
        Visibility = Visibility.Visible;
        if (document == bytes) return;
        document = bytes;
        pages = 0;
        ShowPage(Math.Max(0, page));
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
        Explanation.Text = $"正在渲染第 {index + 1} 页…";
        UpdateButtons();
        try
        {
            var result = await PdfRenderer.Render(document, index, source.Token);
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
            Explanation.Text = error is InvalidDataException ? error.Message : "PDF 预览暂不可用。";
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
