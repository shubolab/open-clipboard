using System;
using System.IO;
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
    private readonly Row[] rows;
    private readonly Func<Core.Clip, Task<BitmapSource>> load;
    private bool loading, closed, acceptAfterLoad;
    private int version;
    internal int Index { get; private set; }
    internal Row? Choice { get; private set; }
    internal bool Ready { get; private set; }

    private readonly TaskCompletionSource<Row?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<Row?> Completion => completion.Task;

    internal ImageChoicePage(Row[] rows, Func<Core.Clip, Task<BitmapSource>> load)
    {
        this.rows = rows;
        this.load = load;
        InitializeComponent();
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
        var current = rows[index];
        Number.Text = $"{Index + 1:N0} / {rows.Length:N0}";
        Description.ToolTip = Description.Text = current.Caption;
        Info.Text = Words.LoadingOriginal;
        Previous.IsEnabled = Index > 0;
        Next.IsEnabled = Index < rows.Length - 1;
        Choose.IsEnabled = true;
        Preview.Source = current.Thumbnail;
        Strip.Children.Clear();
        // Bound the number of visual elements even for a selection of thousands.
        int first = Math.Max(0, Math.Min(index - 2, rows.Length - 5));
        for (int i = first; i < Math.Min(first + 5, rows.Length); ++i)
        {
            int position = i;
            var item = new Button
            {
                Width = 70, Height = 50, Margin = new Thickness(3, 0, 3, 0), Padding = new Thickness(0),
                Background = new ImageBrush(rows[i].Thumbnail) { Stretch = Stretch.UniformToFill },
                BorderThickness = new Thickness(0), IsTabStop = false, Focusable = false,
                ToolTip = string.Format(Words.NthImage, i + 1, rows[i].Caption)
            };
            System.Windows.Automation.AutomationProperties.SetName(item, (string)item.ToolTip);
            item.Click += (_, _) => ShowAt(position);
            var frame = new Border { BorderThickness = new Thickness(2), Padding = new Thickness(0, 3, 0, 3),
                CornerRadius = new CornerRadius(12), Child = item };
            if (position == index) frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            Strip.Children.Add(frame);
        }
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
                var row = rows[Index];
                var image = row.Clip;
                try
                {
                    var full = await load(image);
                    if (closed) return;
                    if (version != request) continue;
                    Preview.Source = full;
                    Info.Text = string.Format(Words.SelectImageKeys, DatabaseRow.Size(image.Cost), row.Date);
                    try { MarkupPage.Validate(image.Width, image.Height); }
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
        Choice = rows[Index];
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
