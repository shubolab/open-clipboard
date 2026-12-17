using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private CancellationTokenSource? pictureRequest, copyRequest;
    private ImageStripView? strip;
    private MainWindow? pictureHost;
    private bool GroupedImage => DisplayedRow?.Clip.IsImageGroup == true;
    internal int ImageIndex { get; private set; }

    // A reader can be replaced twice before WPF finishes loading it. Cancel
    // at host replacement time, without waiting for an Unloaded notification.
    internal void CancelPicture()
    {
        pictureRequest?.Cancel();
        inlineRequest?.Cancel();
        fragmentCopy?.Cancel();
        copyRequest?.Cancel();
        strip?.Clear();
        pictureHost = null;
    }

    internal void UpdateImage(Row row)
    {
        Digest = row.Clip.Digest;
        ImageIndex = Math.Max(0, Math.Min(ImageIndex, row.Clip.ImageCount - 1));
        Length.Text = row.Original;
        Picture.Source = ImageIndex == 0 ? row.Thumbnail : null;
        if (!row.Clip.IsImageGroup) return;
        Paging.Visibility = ImageActions.Visibility = Visibility.Visible;
        FirstPage.ToolTip = Words.FirstImage;
        PrevPage.ToolTip = Words.PreviousImageTip;
        NextPage.ToolTip = Words.NextImageTip;
        LastPage.ToolTip = Words.LastImage;
        Edit.ToolTip = Words.MarkFrame;
        Commit.Content = Words.AllPictures;
        Commit.ToolTip = CopyRecord.ToolTip = Words.AllPicturesTip;
        AutomationProperties.SetName(CopyRecord, Words.AllPictures);
        Export.ToolTip = Words.SaveGroupTip;
        AutomationProperties.SetName(Export, Words.SaveGroupTip);
        FitImages();
    }

    private void FitImages()
    {
        if (!GroupedImage) return;
        bool tight = ActualWidth < 468;
        PageChoice.MinWidth = tight ? 65 : 94;
        CopyFrameLabel.Visibility = SaveFrameLabel.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
        GroupStrip.Visibility = ActualHeight < 326 ? Visibility.Collapsed : Visibility.Visible;
        Paging.Margin = new Thickness(0, 0, 0, ActualHeight < 326 ? 5 : 10);
    }

    private async void ShowImage(int index)
    {
        if (pictureHost is not MainWindow panel || DisplayedRow is not Row row ||
            index < 0 || index >= row.Clip.ImageCount || index == ImageIndex) return;
        ImageIndex = index;
        ++targetVersion;
        try { await ReadPicture(panel, row.Clip); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsVisible && ImageIndex == index && row.Clip.Digest == Digest)
            {
                PictureStatus.Text = MainWindow.FailureMessage(error);
                PictureStatus.Visibility = Visibility.Visible;
            }
        }
    }

    internal async Task ReadPicture(MainWindow panel, Clip item)
    {
        CancelPicture();
        pictureHost = panel;
        using var request = pictureRequest = new CancellationTokenSource();
        int index = ImageIndex;
        if (item.IsImageGroup)
        {
            Picture.Source = index == 0 ? DisplayedRow?.Thumbnail : null;
            CopyCurrentPicture.IsEnabled = SaveCurrentPicture.IsEnabled = false;
            PictureStatus.Text = Words.LoadingOriginal;
            PictureStatus.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
            FirstPage.IsEnabled = PrevPage.IsEnabled = index > 0;
            LastPage.IsEnabled = NextPage.IsEnabled = index + 1 < item.ImageCount;
            Position.Text = $"{index + 1}  /  {item.ImageCount}";
            string title = string.Format(Words.ImageGroupPosition, index + 1, item.ImageCount);
            AutomationProperties.SetName(Picture, title);
            AutomationProperties.SetName(PageChoice, title);
            Length.Text = title;
            (strip ??= new ImageStripView(PictureStrip)).Show(panel, item.ImageCount, index, page => (item, page), ShowImage, 56, 38);
        }
        try
        {
            var preview = await panel.LoadFrame(item, index, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (ItemId != item.Id || Digest != item.Digest || ImageIndex != index) return;
            Picture.Source = preview.Image;
            PictureStatus.Visibility = Visibility.Collapsed;
            if (item.IsImageGroup)
            {
                CopyCurrentPicture.IsEnabled = SaveCurrentPicture.IsEnabled = true;
                Length.Text = string.Format(Words.Pixels, preview.Width, preview.Height);
                Picture.ToolTip = Length.Text;
            }
        }
        finally { if (pictureRequest == request) pictureRequest = null; }
    }

    private async void CopyFrameClicked(object sender, RoutedEventArgs e)
    {
        if (copyRequest != null || pictureHost == null || !GroupedImage || !CopyCurrentPicture.IsEnabled) return;
        using var request = copyRequest = new CancellationTokenSource();
        try { await pictureHost.CopyFrame(Window.GetWindow(this), DisplayedRow!.Clip, ImageIndex, request.Token); }
        finally { copyRequest = null; }
    }

    private void SaveFrameClicked(object sender, RoutedEventArgs e)
    {
        if (GroupedImage && SaveCurrentPicture.IsEnabled)
            pictureHost?.ExportItem(DisplayedRow!, Window.GetWindow(this), ImageIndex);
    }
}
