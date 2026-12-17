using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal Capacity CurrentUsage => new(items);
    private bool recoveryShown;

    internal bool ShowRecoveryNotice()
    {
        if (history.Unavailable == 0 || recoveryShown || !IsVisible || Page.Content != null) return false;
        recoveryShown = true;
        Notice(string.Format(Words.UnavailableClips, history.Unavailable));
        RecoveryDetails.Visibility = Visibility.Visible;
        toastTimer.Interval = TimeSpan.FromSeconds(12);
        return true;
    }

    private void RecoveryClicked(object sender, RoutedEventArgs e)
    {
        ClearNotice();
        if (history.Unavailable > 0) OpenDataSettings();
    }

    private void OpenDataSettings()
    {
        lastSettings.Current = SettingsSection.Data;
        lastSettings.Offsets[(int)SettingsSection.Data] = 0;
        Settings();
    }

    private async Task<bool> ReviewCapacity(Clip[] snapshot, Preferences next)
    {
        var usage = new Capacity(snapshot);
        var affected = usage.Evictions(snapshot, next);
        if (affected.Length == 0) return true;
        if (choosingFile || writing || exiting) return false;
        choosingFile = true;
        try
        {
            long freed = affected.Sum(c => (long)c.HistoryBytes);
            var proposal = new TransferPlan(string.Format(Words.RemoveOlder, affected.Length),
                string.Format(Words.CapacityAfter, DatabaseRow.Size(freed), DatabaseRow.Size(usage.Total - freed)) +
                string.Format(Words.KeptGroups, snapshot.Length - usage.Ordinary),
                Words.CleanupWarning,
                Words.ApplyCleanup, _ => Task.FromResult("confirmed"));
            var sheet = new TransferSheet(Words.AdjustLimit, string.Format(Words.ClipBudget, next.Limit, DatabaseRow.Size(next.HistoryBytes)),
                "Database", _ => Task.FromResult(proposal));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            return await Present(Workspace, TransferHost, sheet) != null;
        }
        finally { choosingFile = false; }
    }

    private async void RecordUse(bool pasted)
    {
        if (exiting) return;
        try
        {
            await worker.Run(() => { history.RecordUse(pasted); return true; });
            if (Page.Content is SettingsPage settings) InspectStorage(settings);
        }
        catch (Exception) { /* A completed clipboard operation must not be retried for statistics. */ }
    }

    internal async void InspectStorage(SettingsPage page)
    {
        if (exiting) return;
        page.RecoveryCard.Visibility = history.Unavailable > 0 ? Visibility.Visible : Visibility.Collapsed;
        page.RecoveryCount.Text = string.Format(Words.UnavailableClips, history.Unavailable);
        page.FreshCard.Visibility = history.RecoveredDatabase ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var (counts, bytes, path) = await worker.Run(history.Inspect);
            if (Page.Content != page || exiting) return;
            page.Store.Text = path == null ? Words.MemoryDemo : Words.DatabasePrefix + DatabaseRow.Size(bytes);
            page.Store.ToolTip = path ?? Words.ClearOnQuit;
            page.Locate.IsEnabled = path != null;
            page.Added.Text = counts.Added.ToString("N0");
            page.Copies.Text = counts.Copies.ToString("N0");
            page.Pastes.Text = counts.Pastes.ToString("N0");
        }
        catch (Exception error) { ShowFailure(error); }
    }

    internal async void LocateStore()
    {
        try
        {
            string? path = (await worker.Run(history.Inspect)).Path;
            if (path != null && !exiting) await Task.Run(() => Exports.Reveal(path, true));
        }
        catch (Exception error) { ShowFailure(error); }
    }

    internal void SaveCurrent()
    {
        if (!writing && !exiting && !choosingFile) Capture(SystemClipboard.Sequence, true);
    }

    internal async void ConfirmClear(bool clipboard)
    {
        if (choosingFile || inEditor || writing || exiting) return;
        uint sequence = SystemClipboard.Sequence;
        var snapshot = items;
        int count = snapshot.Count(c => !c.Protected);
        int hide = snapshot.Count(c => !c.Pinned && !c.Hidden && c.Groups.Length > 0);
        if (!clipboard && count + hide == 0) { Notice(Words.NoRecent); return; }
        bool reopen = !IsVisible;
        if (reopen || !IsActive) Open();
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var clear = clipboard ? new TransferPlan(Words.ClearClipboardQuestion,
                Words.ClearClipboardHelp,
                Words.ClearClipboardWarning, Words.ClearClipboard, async token =>
                {
                    await worker.Run(() => { SystemClipboard.Clear(handle, sequence, token); return true; });
                    return Words.ClipboardCleared;
                }) : new TransferPlan(string.Format(Words.ClearRecentQuestion, count), string.Format(Words.HideGrouped, hide),
                    Words.ClearRecentWarning, Words.ClearRecent, async token =>
                    {
                        await ModifyLibrary(h =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!snapshot.SequenceEqual(h.Items)) throw new InvalidOperationException(Words.CheckHistory);
                            h.Clear();
                            return true;
                        });
                        ForgetSampleUndo();
                        ForgetUndo();
                        return Words.ClearedRecent;
                    });
            var sheet = new TransferSheet(clipboard ? Words.ClearCurrent : Words.ClearRecent, "Open Clipboard", "Trash",
                _ => Task.FromResult(clear));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            var message = await Present(Workspace, TransferHost, sheet);
            if (exiting) return;
            if (reopen) Dismiss();
            if (message != null) Notice(message);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }

    internal async void RemovePinTab(ClipGroup group)
    {
        if (choosingFile || writing || exiting || group.Key != Filter.Pinned || !visibleGroups.Contains(group)) return;
        var snapshot = items;
        int pinned = snapshot.Count(c => c.Pinned);
        int grouped = snapshot.Count(c => c.Pinned && c.Groups.Length > 0);
        string retention = grouped == 0 ? Words.UnpinnedPolicy :
            grouped == pinned ? Words.AllProtected :
            string.Format(Words.SomeProtected, grouped, pinned - grouped);
        pending?.Cancel();
        CancelSelection();
        ClearNotice();
        choosingFile = true;
        try
        {
            var plan = new TransferPlan(string.Format(Words.RemoveGroupConfirm, group.Label),
                pinned > 0 ? string.Format(Words.UnpinCount, pinned, retention) :
                Words.NoPins,
                Words.PinRemovalHelp,
                pinned == 0 ? Words.RemoveGroup : Words.UnpinAndRemove, async token =>
                {
                    await ModifyLibrary(h =>
                    {
                        token.ThrowIfCancellationRequested();
                        h.RemovePins(group, snapshot);
                        return true;
                    });
                    return pinned == 0 ? Words.PinnedRemoved : string.Format(Words.UnpinnedCount, pinned);
                });
            var sheet = new TransferSheet(Words.RemovePinnedGroup, "Open Clipboard", "Pin", _ => Task.FromResult(plan));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            if (await Present(Workspace, TransferHost, sheet) is string message && !exiting)
            {
                FocusBrowser();
                Notice(message);
            }
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }

    internal async void ResetStore(SettingsPage settings)
    {
        if (exiting || ActivateFileTransfer() || choosingFile || Page.Content != settings || writing) return;
        choosingFile = true;
        try
        {
            var sheet = new TransferSheet(Words.ResetDb, "Open Clipboard", "Trash", _ =>
            {
                var snapshot = items;
                var plan = groups;
                int unavailable = history.Unavailable;
                return Task.FromResult(new TransferPlan(string.Format(Words.DeleteEverything, snapshot.Length + unavailable),
                    unavailable == 0 ? Words.ResetDetails :
                        string.Format(Words.ResetUnavailable, unavailable) + "\n" + Words.ResetDetails,
                    Words.ResetHelp,
                    Words.DeleteForever, async token =>
                    {
                        await ModifyLibrary(h =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!snapshot.SequenceEqual(h.Items) || plan != h.Groups || unavailable != h.Unavailable)
                                throw new InvalidOperationException(Words.CheckBeforeReset);
                            h.Reset();
                            return true;
                        });
                        return Words.ResetDone;
                    }));
            });
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            if (await Present(Workspace, TransferHost, sheet) is not string message || exiting) return;
            prior = null;
            sourceIcons.Clear();
            ForgetSampleUndo();
            ForgetUndo();
            database?.Close();
            Search.Clear();
            ChangeFilter("All", reset: true);
            InspectStorage(settings);
            Notice(message);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }
}
