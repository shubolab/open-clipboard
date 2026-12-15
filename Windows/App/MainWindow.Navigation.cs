using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private enum Pick { None, Take, Copy, Preview, Plain, CopyPlain }
    private int deferredSteps;
    private Pick deferredAction;
    private int deferredIndex = -1;
    private uint deferredSequence;
    private readonly List<Row> numbered = [];

    private void CancelSelection()
    {
        List.Tag = null;
        foreach (var row in numbered) row.Position = "";
        numbered.Clear();
        deferredSteps = 0;
        deferredAction = Pick.None;
        deferredIndex = -1;
    }

    private void MoveOrDefer(int amount)
    {
        if (Busy)
        {
            deferredSteps += amount;
            deferredAction = Pick.None;
            return;
        }
        if (List.Items.Count == 0) return;
        int next = Math.Max(0, Math.Min(List.Items.Count - 1, List.SelectedIndex + amount));
        List.Focus();
        List.SelectedIndex = next;
        List.ScrollIntoView(List.SelectedItem);
    }

    private void SelectOrDefer(Pick action, int index = -1)
    {
        if (Busy)
        {
            deferredAction = action;
            deferredIndex = index;
            deferredSequence = SystemClipboard.Sequence;
            return;
        }
        Row? row = Selected;
        if (index >= 0)
        {
            if (List.Tag == null) NumberVisibleRows();
            row = numbered.ElementAtOrDefault(index);
        }
        if (row == null) return;
        if (action == Pick.Preview) Detail(row, false);
        else Confirm(row, action is Pick.Copy or Pick.CopyPlain,
            action is Pick.Plain or Pick.CopyPlain ? true : null);
    }

    private void ResumeSelection()
    {
        if (Busy || exiting || !IsVisible || Page.Content != null) return;
        var steps = deferredSteps;
        var action = deferredAction;
        int index = deferredIndex;
        if (steps == 0 && action == Pick.None) return;
        CancelSelection();
        if (steps != 0) MoveOrDefer(steps);
        if (action == Pick.None || deferredSequence != SystemClipboard.Sequence) return;
        // Deferred numeric picks start at the first row of the new results.
        if (index >= 0)
        {
            if (index >= List.Items.Count) return;
            List.SelectedIndex = index;
        }
        SelectOrDefer(action);
    }

    internal void NumberVisibleRows()
    {
        List.Tag = "Numbers";
        foreach (var item in numbered) item.Position = "";
        numbered.Clear();
        var presenter = List.Template.FindName("VisibleRows", List) as ItemsPresenter;
        if (presenter == null || VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
            VisualTreeHelper.GetChild(presenter, 0) is not Panel panel) return;

        var visible = panel.Children.OfType<ListBoxItem>()
            .Where(item => item.IsVisible && item.DataContext is Row)
            .Select(item => (Item: item, Top: item.TranslatePoint(new Point(), List).Y))
            .Where(pair => pair.Top + pair.Item.ActualHeight >= 32 && pair.Top + 32 <= List.ActualHeight)
            .OrderBy(pair => pair.Top).Take(9);
        foreach (var pair in visible)
        {
            var row = (Row)pair.Item.DataContext;
            numbered.Add(row);
            row.Position = numbered.Count.ToString();
        }
    }
}
