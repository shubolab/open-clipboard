using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class GroupChoiceSheet : UserControl, ISheet
{
    private readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<string?> Completion => completion.Task;
    internal GroupPicker Picker { get; }

    internal GroupChoiceSheet(ClipGroup[] groups, string scope, Core.Clip[] selected)
    {
        InitializeComponent();
        Heading.Text = selected.Length == 0 ? Words.SwitchGroup : string.Format(Words.AddSelected, selected.Length);
        // Hidden records are a database filter only. They must never be
        // offered as a destination when assigning memberships.
        if (selected.Length == 0)
            groups = [new ClipGroup(Words.AllClips, key: Filter.All), new ClipGroup(Words.HiddenHome, key: DatabaseQuery.Hidden),
                .. groups.Where(g => g.Key != Filter.All)];
        Picker = new GroupPicker(groups, scope, selected);
        Picker.Create.Visibility = Visibility.Collapsed;
        Picker.Chosen += key => completion.TrySetResult(key);
        Unloaded += (_, _) => RequestCancel();
        Host.Content = Picker;
    }

    public void RequestCancel() => completion.TrySetResult(null);
    private void CancelClicked(object sender, RoutedEventArgs e) => RequestCancel();
}
