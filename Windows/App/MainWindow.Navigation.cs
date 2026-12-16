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
    internal enum Pick { None, Take, Copy, Preview, Alternate, Single, SinglePlain, CopyPlain, Save, Edit, Title, Detach }
    private readonly List<(int Delta, bool Extend)> deferredMoves = [];
    private bool deferredAll;
    private bool Navigating => deferredMoves.Count > 0 || deferredAll;
    private Pick deferredAction;
    private int deferredIndex = -1;
    private uint deferredSequence;
    private readonly List<Row> numbered = [];

    private void ClearNumbers()
    {
        List.Tag = null;
        foreach (var row in numbered) row.Position = "";
        numbered.Clear();
    }

    private void CancelSelection(bool keepDigit = false)
    {
        ClearNumbers();
        deferredMoves.Clear();
        deferredAll = false;
        if (keepDigit && deferredIndex >= 0) return;
        deferredAction = Pick.None;
        deferredIndex = -1;
    }

    internal void SelectAllOrDefer()
    {
        if (exiting || choosingFile || Page.Content != null || writing) return;
        CancelSelection();
        if (Busy) deferredAll = true;
        else SelectAllRows();
    }

    internal void MoveOrDefer(int amount, bool extend = false)
    {
        if (Busy)
        {
            if (deferredMoves.Count < 1000) deferredMoves.Add((amount, extend));
            deferredAction = Pick.None;
            return;
        }
        MoveSelection(amount, extend);
    }

    internal void SelectOrDefer(Pick action, int index = -1)
    {
        if (exiting || choosingFile || Page.Content != null || writing) return;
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
        if (row == null || Multiple && action is Pick.Single or Pick.SinglePlain or Pick.Detach) return;
        if (action == Pick.Preview) Detail(row, false);
        else if (action == Pick.Save) ExportSelection(row);
        else if (action is Pick.Edit or Pick.Title or Pick.Detach) HandleAction(action.ToString(), row);
        else Confirm(row, action is Pick.Copy or Pick.CopyPlain,
            action is Pick.SinglePlain or Pick.CopyPlain ? true : action == Pick.Alternate ? !preferences.PlainText : null,
            ids: index >= 0 ? [row.Clip.Id] : null);
    }

    private void ResumeSelection()
    {
        if (Busy || exiting || !IsVisible || Page.Content != null) return;
        var steps = deferredMoves.ToArray();
        var action = deferredAction;
        bool all = deferredAll;
        int index = deferredIndex;
        if (!all && steps.Length == 0 && action == Pick.None) return;
        CancelSelection();
        if (all && !SelectAllRows()) return;
        foreach (var (delta, extend) in steps) MoveSelection(delta, extend);
        if (action == Pick.None || deferredSequence != SystemClipboard.Sequence) return;
        // A shortcut refers to the visible slot *after* restoring scroll and
        // replaying navigation, even when the selection is on a different page.
        if (index >= 0)
        {
            List.UpdateLayout();
            NumberVisibleRows();
            if (index >= numbered.Count)
            {
                ClearNumbers();
                Notice("当前可见范围没有这个编号，请重新选择。");
                return;
            }
        }
        SelectOrDefer(action, index);
        if (index >= 0) ClearNumbers();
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
            .OrderBy(pair => pair.Top).ThenBy(pair => pair.Item.TranslatePoint(new Point(), List).X).Take(10);
        foreach (var pair in visible)
        {
            var row = (Row)pair.Item.DataContext;
            numbered.Add(row);
            row.NumberOffset = Math.Max(0, -pair.Top);
            row.Position = (numbered.Count % 10).ToString();
        }
    }
}
