using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class MarkupWindow : Window
{
    private readonly Func<Task<BitmapSource>> load;
    private readonly Func<byte[], Task> commit;
    private ImageEdits? edits;
    private bool fitting = true, saving, closed, completed;
    private readonly bool vector;
    private double scale = 1;
    private double weight = 4;
    internal MarkupPage? Page => edits?.Page;
    internal bool Saved { get; private set; }

    internal MarkupWindow(Func<Task<BitmapSource>> load, Func<byte[], Task> commit, bool vector = false)
    {
        this.load = load;
        this.commit = commit;
        this.vector = vector;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 24);
        Height = Math.Min(Height, area.Height - 24);
        BuildToolbar();
        Canvas.Changed += Apply;
        Canvas.LabelRequested += () => { Hint.Text = Words.NeedAnnotation; LabelText.Focus(); };
        Closing += ClosingEditor;
        Closed += (_, _) => closed = true;
        Loaded += Start;
        Sync();
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        try
        {
            var image = await load();
            if (closed) return;
            edits = new ImageEdits(image);
            Busy.Visibility = Visibility.Collapsed;
            Choose(MarkTool.Arrow);
            RenderPage();
        }
        catch (Exception error)
        {
            Busy.Text = Words.ImageLoadError;
            Report(MainWindow.FailureMessage(error));
        }
    }

    private void Sync()
    {
        bool ready = !saving && edits != null;
        Tools.IsEnabled = ZoomBar.IsEnabled = Canvas.IsEnabled = ready;
        Save.IsEnabled = Undo.IsEnabled = ready && edits!.CanUndo;
        Reset.IsEnabled = ready && (edits!.CanUndo || edits.CanRedo);
        Redo.IsEnabled = ready && edits!.CanRedo;
        ExitEditor.IsEnabled = !saving;
        Save.Content = saving ? Words.SavingShort : vector ? Words.ReplacePng : Words.Save;
        if (vector) Save.ToolTip = Words.ReplaceVectorWarning;
    }

    private void Report(string message)
    {
        Hint.SetResourceReference(ForegroundProperty, "Danger");
        Hint.Text = message;
        Hint.ToolTip = message;
    }

    private void Describe()
    {
        Hint.ClearValue(ToolTipProperty);
        Hint.SetResourceReference(ForegroundProperty, "Secondary");
        Hint.Text = Canvas.Tool switch
        {
            MarkTool.Crop => Words.CropHint,
            MarkTool.Cover => Words.CoverHint,
            MarkTool.Arrow => Words.ArrowHint,
            MarkTool.Label => Words.LabelHint,
            MarkTool.Pen => Words.PenHint,
            _ => Words.ShapeHint
        };
    }

    internal void Apply(MarkupPage next)
    {
        if (saving || edits == null) return;
        if (edits.Full) { Report(Words.MarkupLimit); return; }
        edits.Apply(next);
        RenderPage();
    }

    private void RenderPage()
    {
        if (edits == null) return;
        var page = edits.Page;
        Dimensions.Text = $"{page.Width} × {page.Height}";
        Canvas.PenWidth = Math.Max(.8, Math.Max(page.Width, page.Height) / 900.0 * weight);
        Describe();
        Sync();
        Draw();
    }

    private void Draw()
    {
        if (edits == null) return;
        var page = edits.Page;
        if (fitting)
            scale = Math.Min(4, Math.Min(Math.Max(1, Scroller.ActualWidth - 2) / page.Width,
                Math.Max(1, Scroller.ActualHeight - 2) / page.Height));
        Canvas.Show(page, scale);
        Percentage.Content = $"{scale * 100:0}%";
    }

    private void Zoom(double zoom)
    {
        if (saving || edits == null) return;
        fitting = zoom <= 0;
        scale = Math.Max(.05, Math.Min(6, zoom));
        double cx = (Scroller.HorizontalOffset + Scroller.ViewportWidth / 2) / Math.Max(1, Scroller.ExtentWidth);
        double cy = (Scroller.VerticalOffset + Scroller.ViewportHeight / 2) / Math.Max(1, Scroller.ExtentHeight);
        Draw();
        Scroller.UpdateLayout();
        Scroller.ScrollToHorizontalOffset(cx * Scroller.ExtentWidth - Scroller.ViewportWidth / 2);
        Scroller.ScrollToVerticalOffset(cy * Scroller.ExtentHeight - Scroller.ViewportHeight / 2);
    }

    private void ViewportChanged(object sender, SizeChangedEventArgs e) { if (fitting) Draw(); }
    private void Smaller(object sender, RoutedEventArgs e) => Zoom(scale / 1.25);
    private void Larger(object sender, RoutedEventArgs e) => Zoom(scale * 1.25);
    private void Original(object sender, RoutedEventArgs e) => Zoom(1);
    private void FitClicked(object sender, RoutedEventArgs e) => Zoom(0);
    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        Zoom(e.Delta > 0 ? scale * 1.25 : scale / 1.25);
    }

    private void UndoClicked(object sender, RoutedEventArgs e) { edits?.Undo(); RenderPage(); }
    private void RedoClicked(object sender, RoutedEventArgs e) { edits?.Redo(); RenderPage(); }
    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Words.ResetAnnotations, Words.ResetImage, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        edits?.Reset();
        fitting = true;
        RenderPage();
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void ClosingEditor(object? sender, CancelEventArgs e)
    {
        if (saving) { e.Cancel = true; return; }
        if (completed || edits?.CanUndo != true) return;
        e.Cancel = MessageBox.Show(this, Words.DiscardImage, Words.Annotate,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
    }

    private async void SaveClicked(object sender, RoutedEventArgs e)
    {
        if (saving || edits == null || !edits.CanUndo) return;
        Canvas.Cancel();
        saving = true;
        Sync();
        try
        {
            // Rasterization needs STA, but it must not block clipboard reads.
            byte[]? png;
            using (var renderer = new SerialWorker()) png = await renderer.Run(edits.Encode);
            if (closed) return;
            if (png != null)
            {
                if (vector && MessageBox.Show(this, Words.KeepSvgWarning,
                    Words.ReplaceSvgQuestion, MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                    MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                await commit(png);
                Saved = true;
            }
            completed = true;
        }
        catch (Exception error) { Report(MainWindow.FailureMessage(error)); }
        finally { saving = false; Sync(); }
        if (completed && !closed) Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed || saving) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control;
        if (key == Key.Escape)
        {
            if (Canvas.Drawing) Canvas.Cancel();
            else if (LabelText.IsKeyboardFocused) Canvas.Focus();
            else if (!e.IsRepeat) Close();
        }
        else if (ctrl && key is Key.S or Key.Enter) { if (!e.IsRepeat) SaveClicked(sender, e); }
        else if (LabelText.IsKeyboardFocused || edits == null) return;
        else if (ctrl && key == Key.Z) UndoClicked(sender, e);
        else if (ctrl && key == Key.Y || mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)
            RedoClicked(sender, e);
        else if (ctrl && key == Key.R) Apply(edits.Page.Rotate());
        else if (ctrl && key is Key.OemPlus or Key.Add) Larger(sender, e);
        else if (ctrl && key is Key.OemMinus or Key.Subtract) Smaller(sender, e);
        else if (ctrl && key is Key.D0 or Key.NumPad0) Zoom(0);
        else if (ctrl && key is Key.D1 or Key.NumPad1) Zoom(1);
        else return;
        e.Handled = true;
    }
}
