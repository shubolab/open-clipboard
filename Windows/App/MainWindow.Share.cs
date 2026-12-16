using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private CancellationTokenSource? preparingShare;
    private Window? shareOwner;
    private bool openingPicker;
    private string ShareHint => PanelKeys.Owner(preferences, "Alt + K") == null ? "Alt+K" : "";

    private void ShareSelection(Row row, bool link = false)
    {
        var selected = Multiple && List.SelectedItems.Contains(row) ? OrderedSelection() : [row];
        ShareItems(this, selected.Select(r => r.Clip).ToArray(), MenuValid(row), link);
    }

    internal void CancelShare(Window owner)
    {
        if (!openingPicker && shareOwner == owner) preparingShare?.Cancel();
    }

    internal async void ShareItems(Window owner, Core.Clip[] selected, Func<bool> current, bool link = false)
    {
        if (exiting || choosingFile || openingPicker || writing || !owner.IsVisible || !current()) return;
        preparingShare?.Cancel();
        pending?.Cancel();
        CancelSelection();
        using var source = preparingShare = new CancellationTokenSource();
        shareOwner = owner;
        var token = source.Token;
        void Lost(object? sender, EventArgs e) => CancelShare(owner);
        owner.Deactivated += Lost;
        owner.Closed += Lost;
        bool Current() => !token.IsCancellationRequested && !exiting && !choosingFile && !writing &&
            owner.IsVisible && current();
        try
        {
            var demo = history.IsDemo;
            if (!link && selected.Any(c => c.NeedsBookmarkIndex))
            {
                selected = await worker.Run(() => selected.Select(c =>
                {
                    token.ThrowIfCancellationRequested();
                    return history.PlainSource(c);
                }).ToArray());
                if (!Current()) return;
            }
            var prepare = Task.Run(() => SharePackage.Build(selected, link, demo, clip => worker.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return history.Get(clip.Id);
            }), (clip, i) => worker.Run(() => history.GetSnapshot(clip, i, token)), token), token);
            if (!prepare.IsCompleted && await Task.WhenAny(prepare, Task.Delay(380)) != prepare && Current())
                ReportExport(owner, Words.PreparingShare);
            var data = await prepare;
            if (!Current()) return;
            var live = items.ToDictionary(item => item.Id);
            if (selected.Any(c => !live.TryGetValue(c.Id, out var now) || now.Digest != c.Digest ||
                now.Title != c.Title || now.FileImages != c.FileImages))
            {
                ReportExport(owner, Words.ChangedReselect);
                return;
            }
            openingPicker = true;
            try { await SharePicker.Open(owner, data); }
            finally { openingPicker = false; }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current()) ReportExport(owner, error is InvalidOperationException or InvalidDataException
                ? error.Message : Words.NoShare);
        }
        finally
        {
            owner.Deactivated -= Lost;
            owner.Closed -= Lost;
            if (preparingShare == source) { preparingShare = null; shareOwner = null; }
        }
    }
}
