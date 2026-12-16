using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace OpenClipboard.UI;

internal sealed class TransferPlan(string summary, string detail, string hint, string command,
    Func<CancellationToken, Task<string>> commit)
{
    public string Summary { get; } = summary;
    public string Detail { get; } = detail;
    public string Hint { get; } = hint;
    public string Command { get; } = command;
    public Func<CancellationToken, Task<string>> Commit { get; } = commit;
}

public partial class TransferWindow : Window
{
    private readonly CancellationTokenSource cancellation = new();
    private TransferPlan? plan;
    private bool running, finishing;
    internal string? Result { get; private set; }

    internal TransferWindow(Window owner, string title, string path, string icon,
        Func<CancellationToken, Task<TransferPlan>> prepare)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        FileLabel.Text = Path.GetFileName(path);
        FileLabel.ToolTip = path;
        Glyph.Kind = icon;
        Detail.Text = "完成检查后可核对数量并确认操作。";
        Hint.Text = "检查期间不会更改历史。";
        Loaded += async (_, _) =>
        {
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
            }
            catch (Exception error) { Failed(error); }
            finally { FinishStep(); }
        };
        Closing += (_, e) =>
        {
            if (!running || finishing || Dispatcher.HasShutdownStarted) return;
            e.Cancel = true;
            cancellation.Cancel();
            Cancel.IsEnabled = false;
            Summary.Text = "正在取消…";
        };
        Closed += (_, _) => { finishing = true; cancellation.Cancel(); cancellation.Dispose(); };
    }

    private void FinishStep()
    {
        running = false;
        Progress.Visibility = Visibility.Collapsed;
        if (!finishing && (Result != null || cancellation.IsCancellationRequested)) Close();
    }

    private void Failed(Exception error)
    {
        if (finishing || error is OperationCanceledException) return;
        Summary.Text = "操作未完成";
        Summary.SetResourceReference(ForegroundProperty, "Danger");
        Detail.Text = error switch
        {
            InvalidDataException or InvalidOperationException => error.Message,
            UnauthorizedAccessException => "无法访问文件，请检查权限或选择其他位置。",
            _ => "请检查文件、磁盘空间及访问权限后重试。"
        };
        Hint.Text = "没有提交本次更改。";
        Apply.Visibility = Visibility.Collapsed;
        Cancel.Content = "关闭";
        Cancel.Focus();
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (running || plan == null) return;
        running = true;
        Apply.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Summary.Text = "正在处理…";
        Cancel.Focus();
        try { Result = await plan.Commit(cancellation.Token); }
        catch (Exception error) { Failed(error); }
        finally { FinishStep(); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => Close();
    private void MoveTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
