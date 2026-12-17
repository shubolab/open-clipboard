using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal sealed class TransferPlan(string summary, string detail, string hint, string command,
    Func<CancellationToken, Task<string>> commit, TransferRules? rules = null, bool sensitive = false, int privateSkipped = 0)
{
    public string Summary { get; } = summary;
    public string Detail { get; } = detail;
    public string Hint { get; } = hint;
    public string Command { get; } = command;
    public Func<CancellationToken, Task<string>> Commit { get; } = commit;
    internal TransferRules? Rules { get; } = rules;
    internal bool Sensitive { get; } = sensitive;
    internal int PrivateSkipped { get; } = privateSkipped;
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
                if (next.PrivateSkipped > 0)
                {
                    PrivateSummary.Text = string.Format(Words.MarkedClips, next.PrivateSkipped);
                    PrivacyRow.Visibility = Visibility.Visible;
                }
                Hint.Text = next.Hint;
                if (next.Sensitive) Hint.SetResourceReference(ForegroundProperty, "WarningText");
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

    internal void ShowImages(MainWindow host, Core.Clip[] images, int total)
    {
        var slots = images.SelectMany(c => Enumerable.Range(0, c.ImageCount).Select(page => (c, page))).Take(5).ToArray();
        var strip = new ImageStripView(Filmstrip);
        strip.Show(host, total, 0, i => slots[i], null, 58, 52);
        Unloaded += (_, _) => strip.Clear();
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
        PrivacyRow.Visibility = Visibility.Collapsed;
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
