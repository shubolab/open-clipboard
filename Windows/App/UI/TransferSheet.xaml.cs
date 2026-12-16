using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal sealed class TransferPlan(string summary, string detail, string hint, string command,
    Func<CancellationToken, Task<string>> commit, TransferRules? rules = null)
{
    public string Summary { get; } = summary;
    public string Detail { get; } = detail;
    public string Hint { get; } = hint;
    public string Command { get; } = command;
    public Func<CancellationToken, Task<string>> Commit { get; } = commit;
    internal TransferRules? Rules { get; } = rules;
}

internal interface ISheet
{
    void RequestCancel();
}

public partial class TransferSheet : UserControl, ISheet
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TransferPlan? plan;
    private bool running, started;
    private string? result;
    internal Task<string?> Completion => completion.Task;
    internal event Action<string>? StageChanged;

    internal TransferSheet(string title, string path, string icon,
        Func<CancellationToken, Task<TransferPlan>> prepare)
    {
        InitializeComponent();
        Heading.Text = title;
        FileLabel.Text = Path.GetFileName(path);
        FileLabel.ToolTip = path;
        Glyph.Kind = icon;
        Detail.Text = Words.ReviewWhenReady;
        Hint.Text = Words.CheckingNoEdits;
        Loaded += async (_, _) =>
        {
            if (started || completion.Task.IsCompleted) return;
            started = true;
            Cancel.Focus();
            running = true;
            try
            {
                var next = await prepare(cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                plan = next;
                Summary.Text = next.Summary;
                Detail.Text = next.Detail;
                Hint.Text = next.Hint;
                Apply.Content = next.Command;
                Apply.Visibility = Visibility.Visible;
                if (next.Rules != null) ShowRuleOption(next.Rules);
                StageChanged?.Invoke(Words.PendingConfirmation);
            }
            catch (Exception error) { Failed(error); }
            finally { FinishStep(); }
        };
        Unloaded += (_, _) => RequestCancel();
    }

    internal void ShowImages(Core.Clip[] images)
    {
        const int limit = 5;
        for (int i = 0; i < Math.Min(images.Length, limit); ++i)
        {
            var cell = new Border { Height = 52, Width = 58, Margin = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(6) };
            if (images.Length > limit && i == limit - 1)
            {
                cell.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                var more = new TextBlock
                {
                    Text = $"+{images.Length - i}", VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold
                };
                more.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                cell.Child = more;
            }
            else if (images[i].Thumbnail is { } thumbnail)
                cell.Background = new ImageBrush(Pictures.Decode(thumbnail)) { Stretch = Stretch.UniformToFill };
            Filmstrip.Children.Add(cell);
        }
        ImageStrip.Visibility = Visibility.Visible;
    }

    void ISheet.RequestCancel() => RequestCancel();

    internal void RequestCancel()
    {
        if (completion.Task.IsCompleted || cancellation.IsCancellationRequested) return;
        cancellation.Cancel();
        Cancel.IsEnabled = false;
        Summary.Text = Words.CancellingNow;
        StageChanged?.Invoke(Words.Cancelling);
        if (!running) Complete();
    }

    private void Complete()
    {
        if (completion.TrySetResult(result)) cancellation.Dispose();
    }

    private void FinishStep()
    {
        running = false;
        Progress.Visibility = Visibility.Collapsed;
        if (result != null || cancellation.IsCancellationRequested) Complete();
    }

    private void Failed(Exception error)
    {
        if (cancellation.IsCancellationRequested) return;
        StageChanged?.Invoke(Words.Incomplete);
        Summary.Text = Words.Incomplete;
        Summary.SetResourceReference(ForegroundProperty, "Danger");
        Detail.Text = error switch
        {
            InvalidDataException or InvalidOperationException => error.Message,
            UnauthorizedAccessException => Words.CannotAccess,
            _ => Words.CheckFile
        };
        Hint.Text = Words.Uncommitted;
        HideRules();
        Apply.Visibility = Visibility.Collapsed;
        plan = null;
        Cancel.Content = Words.Close;
        Cancel.Focus();
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (running || plan == null || completion.Task.IsCompleted || !Apply.IsEnabled) return;
        var commit = IncludeRules.IsChecked == true ? plan.Rules?.Commit :
            plan.Rules?.Required == true ? null : plan.Commit;
        if (commit == null) return;
        running = true;
        Apply.IsEnabled = false;
        HideRules();
        Progress.Visibility = Visibility.Visible;
        Summary.Text = Words.ProcessingNow;
        StageChanged?.Invoke(Words.Processing);
        Cancel.Focus();
        try { result = await commit(cancellation.Token); }
        catch (Exception error) { Failed(error); }
        finally { FinishStep(); }
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => RequestCancel();
}
