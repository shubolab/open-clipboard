using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard;

public partial class MainWindow
{
    private string? dragProcess;
    private bool offered;
    private int pendingDrops;
    private long queuedBytes;
    private const long QueueLimit = 96L * 1024 * 1024;

    private void EndExternal()
    {
        offered = false;
        dragProcess = null;
        DropVisual.Visibility = Visibility.Collapsed;
        DropPlace.Visibility = Visibility.Collapsed;
        DropLabel.Text = "";
    }

    private void RowsDragLeave(object sender, DragEventArgs e) => EndExternal();

    private bool ExternalHover(DragEventArgs e, ClipGroup group, bool list)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (exiting || choosingFile || writing || Page.Content != null || draggedRows != null || draggedTab != null ||
            (e.AllowedEffects & DragDropEffects.Copy) == 0 || e.Data is not ComData source)
        { EndExternal(); return false; }
        if (dragProcess == null)
        {
            dragProcess = Desktop.DraggingProcess();
            offered = SystemClipboard.CanImportDrop(source);
        }
        string? skip = !list && group.Smart ? Words.DropSmart
            : pendingDrops + reading >= 8 || queuedBytes >= QueueLimit ? Words.QueueFull
            : preferences.IsExcluded(dragProcess) ? dragProcess == "" ? Words.UnknownDragSource : Words.ExcludedSource
            : !offered ? Words.CannotDrop : null;
        DropVisual.Visibility = Visibility.Visible;
        DropFrame.Visibility = Visibility.Visible;
        DropBanner.Visibility = Visibility.Visible;
        DropPlace.Visibility = Visibility.Collapsed;
        if (skip != null) { DropLabel.Text = skip; return false; }
        e.Effects = DragDropEffects.Copy;
        DropLabel.Text = (group.CanAdd ? string.Format(Words.AddToGroup, group.Label) : Words.AddToHistory) +
            (preferences.Paused ? Words.RemainsPaused : "");
        if (list)
        {
            if (CanReorder) DrawPosition(e);
            double y = e.GetPosition(List).Y;
            Nudge(y < 35 ? -24 : y > List.ActualHeight - 35 ? 24 : 0, Scroller);
        }
        return true;
    }

    private (ListBoxItem? Hit, bool After) DropSide(DragEventArgs e)
    {
        var hit = Ancestor<ListBoxItem>(e.OriginalSource);
        if (hit == null) return (null, false);
        var point = e.GetPosition(hit);
        return (hit, CurrentView == ViewMode.Grid ? point.X > hit.ActualWidth / 2 : point.Y > hit.ActualHeight / 2);
    }

    private void DrawPosition(DragEventArgs e)
    {
        var (hit, after) = DropSide(e);
        if (draggedRows != null)
        {
            DropVisual.Visibility = Visibility.Visible;
            DropFrame.Visibility = Visibility.Collapsed;
            DropBanner.Visibility = Visibility.Collapsed;
        }
        if (hit == null || hit.DataContext is not Row row || draggedRows?.Contains(row.Clip.Id) == true)
        { DropPlace.Visibility = Visibility.Collapsed; return; }
        var pt = hit.TranslatePoint(new Point(0, 0), DropVisual);
        bool vertical = CurrentView == ViewMode.Grid;
        double x = pt.X + (vertical ? (after ? hit.ActualWidth : 0) - 2 : 2);
        double y = pt.Y + (vertical ? 2 : (after ? hit.ActualHeight : 0) - 2);
        DropPlace.Width = vertical ? 3 : Math.Max(0, hit.ActualWidth - 4);
        DropPlace.Height = vertical ? Math.Max(0, hit.ActualHeight - 4) : 3;
        DropPlace.Margin = new Thickness(Math.Max(0, x), Math.Max(0, y), 0, 0);
        DropPlace.Visibility = Visibility.Visible;
    }

    private DropPoint WhereToDrop(DragEventArgs e, ClipGroup group, bool list)
    {
        if (!group.CanAdd) return new DropPoint(null);
        if (!list || !CanReorder || loading) return new DropPoint(group.Key);
        var (hit, after) = DropSide(e);
        var rows = List.Items.Cast<Row>().Select(r => r.Clip.Id).ToArray();
        int index = hit?.DataContext is Row row ? Array.IndexOf(rows, row.Clip.Id) : -1;
        return new DropPoint(group.Key, rows, index < 0 ? rows.Length : index + (after ? 1 : 0));
    }

    private void ExternalDrop(DragEventArgs e, ClipGroup group, bool list)
    {
        try
        {
            if (!ExternalHover(e, group, list) || e.Data is not ComData source) return;
            e.Effects = DragDropEffects.None;
            var point = WhereToDrop(e, group, list);
            var input = SystemClipboard.ImportDrop(source, dragProcess ?? "", preferences);
            if (input.Size > QueueLimit - queuedBytes) { Notice(Words.DropTooLarge); return; }
            e.Effects = DragDropEffects.Copy;
            QueueDrop(input, point);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { ResetDrop(); EndExternal(); }
    }

    private async void QueueDrop(CaptureInput input, DropPoint point)
    {
        long cost = input.Size;
        ++pendingDrops;
        queuedBytes += cost;
        try
        {
            var (added, report) = await ModifyLibrary(store => store.AcceptDrop(input, point));
            if (exiting || !IsVisible) return;
            if (Page.Content is PrivacyPage privacy) InspectHits(privacy);
            if (added.Length == 0) { Notice(report.Reason.Length == 0 ? Words.NothingAdded : report.Reason); return; }
            var targetGroup = groups.FirstOrDefault(g => g.Key == point.Group);
            if (Page.Content == null && ActiveGroup.Key == (point.Group ?? Filter.All) && Search.Text == "")
                Refresh(added[0].Id, added.Select(c => c.Id).ToArray());
            Notice(string.Format(Words.AddedTo, added.Length) + (targetGroup == null ? Words.HistoryShort : Words.Quoted(targetGroup.Label)) +
                (report.Skipped == 0 ? "" : string.Format(Words.SkippedCount, report.Skipped)));
        }
        catch (Exception error) { ShowFailure(error); }
        finally { --pendingDrops; queuedBytes -= cost; }
    }
}
