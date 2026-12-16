using System.Threading.Tasks;
using System.Windows.Controls;

namespace OpenClipboard.UI;

internal enum RestartChoice { Cancel, Later, Never, Enable }

public partial class RestartSheet : UserControl, ISheet
{
    private readonly TaskCompletionSource<RestartChoice> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<RestartChoice> Completion => answer.Task;

    internal RestartSheet()
    {
        InitializeComponent();
        Loaded += (_, _) => Later.Focus();
        Unloaded += (_, _) => RequestCancel();
        Never.Checked += (_, _) => Enable.IsEnabled = false;
        Never.Unchecked += (_, _) => Enable.IsEnabled = true;
        Later.Click += (_, _) => answer.TrySetResult(Never.IsChecked == true ? RestartChoice.Never : RestartChoice.Later);
        Enable.Click += (_, _) => answer.TrySetResult(RestartChoice.Enable);
    }

    public void RequestCancel() => answer.TrySetResult(RestartChoice.Cancel);
}
