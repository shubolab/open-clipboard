using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ImageChoicePage : UserControl, ISheet
{
    private readonly (Row Row, int Page)[] rows;
    private readonly ImageStripView strip;
    private readonly MainWindow? host;
    private readonly Func<Core.Clip, Task<BitmapSource>> load;
    private bool loading, closed, acceptAfterLoad;
    private int version;
    internal int Index { get; private set; }
    internal int PageIndex => rows[Index].Page;
    internal Row? Choice { get; private set; }
    internal bool Ready { get; private set; }

    private readonly TaskCompletionSource<Row?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<Row?> Completion => completion.Task;

    internal ImageChoicePage(Row[] rows, Func<Core.Clip, Task<BitmapSource>> load, MainWindow? host = null)
    {
        this.rows = rows.SelectMany(row => Enumerable.Range(0, row.Clip.ImageCount).Select(page => (row, page))).ToArray();
        this.host = host;
        this.load = load;
        InitializeComponent();
        strip = new ImageStripView(Strip);
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this)?.IsActive == true) Surface.Focus();
            ShowAt(0);
        };
        Unloaded += (_, _) => RequestCancel();
    }

    void ISheet.RequestCancel() => RequestCancel();
    private void RequestCancel()
    {
        closed = true;
        strip.Clear();
        Preview.Source = null;
        completion.TrySetResult(Choice);
    }

    private void ShowAt(int index)
    {
        if (closed || index < 0 || index >= rows.Length || version > 0 && index == Index) return;
        ++version;
        Index = index;
        Ready = acceptAfterLoad = false;
        Warning.Text = "";
        var current = rows[index].Row;
        Number.Text = $"{Index + 1:N0} / {rows.Length:N0}";
        Description.ToolTip = Description.Text = current.Caption;
        Info.Text = Words.LoadingOriginal;
        Previous.IsEnabled = Index > 0;
        Next.IsEnabled = Index < rows.Length - 1;
        Choose.IsEnabled = true;
        Preview.Source = PageIndex == 0 ? current.Thumbnail : null;
        strip.Show(host, rows.Length, index, i => (rows[i].Row.Clip, rows[i].Page), ShowAt);
        if (!loading) LoadPreview();
    }

    // Skip intervening pages during key repeat. At most one full image read
    // is queued at a time. A later arrow or Escape revokes an early Enter.
    private async void LoadPreview()
    {
        loading = true;
        try
        {
            while (!closed)
            {
                int request = version;
                var (row, page) = rows[Index];
                var image = row.Clip;
                try
                {
                    var (full, width, height) = image.IsImageGroup && host != null ?
                        await host.LoadFrame(image, page, default) : (await load(image), image.Width, image.Height);
                    if (closed) return;
                    if (version != request) continue;
                    Preview.Source = full;
                    if (image.IsImageGroup)
                        Description.ToolTip = Description.Text = string.Format(Words.ImageGroupPosition, page + 1, image.ImageCount) +
                            "  ·  " + string.Format(Words.Pixels, width, height);
                    Info.Text = string.Format(Words.SelectImageKeys, DatabaseRow.Size(image.FrameSize(page)), row.Date);
                    try { MarkupPage.Validate(width, height); }
                    catch (InvalidDataException error)
                    {
                        Info.ToolTip = Info.Text = error.Message;
                        Choose.IsEnabled = false;
                        return;
                    }
                    Info.ToolTip = null;
                    Ready = true;
                }
                catch (Exception)
                {
                    if (closed) return;
                    if (version != request) continue;
                    Preview.Source = null;
                    Warning.Text = Words.ReadImageFailed;
                    Info.Text = Words.BrowseImages;
                    Choose.IsEnabled = false;
                    return;
                }
                if (acceptAfterLoad) Confirm();
                return;
            }
        }
        finally { loading = false; }
    }

    private void Confirm()
    {
        if (closed || !Choose.IsEnabled) return;
        if (!Ready) { acceptAfterLoad = true; return; }
        Choice = rows[Index].Row;
        RequestCancel();
    }

    private void PreviousClicked(object sender, RoutedEventArgs e) => ShowAt(Index - 1);
    private void NextClicked(object sender, RoutedEventArgs e) => ShowAt(Index + 1);
    private void CancelClicked(object sender, RoutedEventArgs e) => RequestCancel();
    private void ConfirmClicked(object sender, RoutedEventArgs e) => Confirm();

    internal void HandleKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Left) ShowAt(Index - 1);
        else if (e.Key == Key.Right) ShowAt(Index + 1);
        else if (e.Key == Key.Home) ShowAt(0);
        else if (e.Key == Key.End) ShowAt(rows.Length - 1);
        else if (e.Key == Key.Enter) { if (!e.IsRepeat) Confirm(); }
        else if (e.Key == Key.Escape) RequestCancel();
        else return;
        e.Handled = true;
    }
}
