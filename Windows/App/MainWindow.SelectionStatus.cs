using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal int OutsideCount { get; private set; }
    private bool selectionStatusQueued;

    // WPF raises selection and scroll notifications before realizing the
    // destination containers. Measure once, after this layout pass.
    private void QueueSelectionStatus()
    {
        if (exiting || selectionStatusQueued) return;
        selectionStatusQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            selectionStatusQueued = false;
            if (exiting) return;
            int visible = !HistorySuspended && Footer.IsVisible ? List.VisibleSelection() : -1;
            int outside = visible < 0 ? 0 : Math.Max(0, List.SelectedItems.Count - visible);
            bool changed = (OutsideCount > 0) != (outside > 0);
            OutsideCount = outside;
            if (changed)
            {
                Count.Visibility = outside > 0 ? Visibility.Collapsed : Visibility.Visible;
                LocateSelection.Visibility = outside > 0 ? Visibility.Visible : Visibility.Collapsed;
                FitFooter();
            }
            if (changed || outside > 0) RenderSelectionStatus();
        }));
    }

    private void StatusWidthChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && OutsideCount > 0) RenderSelectionStatus();
    }

    private void RenderSelectionStatus()
    {
        int total = List.SelectedItems.Count;
        if (OutsideCount <= 0 || OutsideCount > total)
        {
            OutsideLabel.Text = "";
            LocateSelection.ToolTip = null;
            AutomationProperties.SetName(LocateSelection, "");
            AutomationProperties.SetHelpText(LocateSelection, "");
            return;
        }
        string full = string.Format(Words.OutsideCount, total, OutsideCount);
        OutsideLabel.Text = total == 1 ? Words.LocateCurrent :
            SelectionStatus.ActualWidth < (Words.IsChinese ? 162 : 218) ?
                string.Format(Words.OutsideShort, total, OutsideCount) : full;
        LocateSelection.ToolTip = full + "\n" + Words.LocateOutside +
            (Count.ToolTip is string hint ? "\n" + hint : "");
        AutomationProperties.SetName(LocateSelection, Words.LocateCurrent + " · " + full);
        AutomationProperties.SetHelpText(LocateSelection, Words.LocateOutside);
    }

    private void LocateSelectionClicked(object sender, RoutedEventArgs e)
    {
        if (exiting || Busy || writing || HistorySuspended || !Footer.IsVisible || Page.Content != null) return;
        var visible = new HashSet<Row>();
        int count = List.VisibleSelection(visible);
        if (count < 0 || count >= List.SelectedItems.Count) return;
        bool Outside(int index) => index >= 0 && index < List.Items.Count && List.Items[index] is Row row &&
            !visible.Contains(row) && List.SelectedItems.Contains(row);

        // Prefer the end the keyboard is extending. From there return to
        // the other end, including when a range has been extended upwards.
        int destination = Outside(List.SelectionLead) ? List.SelectionLead : Outside(anchor) ? anchor : -1;
        if (destination < 0)
        {
            foreach (Row row in List.SelectedItems)
                if (!visible.Contains(row)) { destination = List.Items.IndexOf(row); break; }
        }
        if (destination < 0) return;
        CancelSelection();
        pending?.Cancel();
        List.Focus();
        List.Reveal(destination);
        QueueSelectionStatus();
    }
}
