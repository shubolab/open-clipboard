using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private async Task<string> ApplyImport(Func<ImportCounts> action, bool syncRules = false)
    {
        var result = await worker.Run(() =>
        {
            var counts = action();
            return (counts, history.Items, history.Groups, Rules: syncRules ? history.Settings.Rules : null);
        });
        if (!exiting)
        {
            if (result.Rules != null)
            {
                preferences = preferences.Clone();
                preferences.Rules = result.Rules.ToArray();
                UpdateStatus();
            }
            ApplySnapshot(result.Items, result.Groups);
            Refresh(SelectedId);
        }
        return result.counts.ToString();
    }

    internal static Task<string?> Present(FrameworkElement workspace, ContentControl host, TransferSheet sheet) =>
        Present(workspace, host, sheet, sheet.Completion);

    internal static async Task<T> Present<T>(FrameworkElement workspace, ContentControl host, UserControl sheet, Task<T> completion)
    {
        if (host.Content != null) throw new InvalidOperationException(Words.FinishCurrent);
        var focus = Keyboard.FocusedElement;
        workspace.IsEnabled = false;
        host.Content = sheet;
        host.Visibility = Visibility.Visible;
        try { return await completion; }
        finally
        {
            host.Visibility = Visibility.Collapsed;
            host.Content = null;
            workspace.IsEnabled = true;
            if (focus is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
        }
    }

    private sealed class FileTransfer(Window owner, string title)
    {
        internal Window Owner { get; } = owner;
        internal string Title { get; } = title;
        internal string Stage { get; set; } = Words.SelectFile;
        internal TransferSheet? Sheet { get; set; }
        internal TaskCompletionSource<bool> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private FileTransfer? transfer;

    // Keep this separate from search counts, ordinary notices, and deletion
    // undo. Other windows receive no paths, source text or private metadata.
    private void UpdateTransferStatus()
    {
        string? text = transfer == null ? null : transfer.Title + " · " + transfer.Stage;
        TransferProgress.Visibility = text != null && transfer?.Owner != this ? Visibility.Visible : Visibility.Collapsed;
        TransferStage.Text = TransferProgress.Visibility == Visibility.Visible ? text : "";
        System.Windows.Automation.AutomationProperties.SetName(TransferProgress, TransferStage.Text + Words.BackToProgress);
        database?.DisplayTransfer(transfer?.Owner == database ? null : text);
    }

    private void ReturnToTransfer(object sender, RoutedEventArgs e) => ActivateFileTransfer();

    internal bool ActivateFileTransfer()
    {
        if (transfer?.Owner is not { } owner) return false;
        if (owner.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
        if (owner.IsVisible) owner.Activate();
        return true;
    }

    internal async Task<bool> StopFileTransfer()
    {
        var current = transfer;
        if (current == null) return true;
        // A system file dialog owns a nested message loop. Its parent must
        // outlive that loop, including when exit is requested from the tray.
        if (current.Sheet == null) { ActivateFileTransfer(); return false; }
        current.Sheet.RequestCancel();
        await current.Finished.Task;
        return true;
    }

    private Task<string?> Transfer(Window owner, FileDialog dialog, string icon,
        Func<string, CancellationToken, Task<TransferPlan>> prepare) => RunTransfer(owner, dialog.Title, () =>
    {
        dialog.RestoreDirectory = true;
        dialog.ValidateNames = true;
        if (dialog.ShowDialog(owner) != true) return null;
        return new TransferSheet(dialog.Title, dialog.FileName, icon, token => prepare(dialog.FileName, token));
    });

    internal async Task<string?> RunTransfer(Window owner, string title, Func<TransferSheet?> choose)
    {
        if (exiting || requestingExit || ActivateFileTransfer()) return null;
        if (choosingFile || writing) { ReportExport(owner, Words.FinishCurrent); return null; }
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        var current = transfer = new FileTransfer(owner, title);
        void Stage(string value)
        {
            if (current != transfer) return;
            current.Stage = value;
            UpdateTransferStatus();
        }
        try
        {
            UpdateTransferStatus();
            var sheet = current.Sheet = choose();
            if (sheet == null || exiting || !owner.IsVisible) return null;
            sheet.StageChanged += Stage;
            Stage(Words.Checking);
            if (owner is InspectorWindow viewer) return await Present(viewer.Workspace, viewer.TransferHost, sheet);
            return owner is DatabaseWindow data
                ? await Present(data.Workspace, data.TransferHost, sheet)
                : await Present(Workspace, TransferHost, sheet);
        }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); return null; }
        finally
        {
            if (current.Sheet != null) current.Sheet.StageChanged -= Stage;
            transfer = null;
            choosingFile = false;
            UpdateTransferStatus();
            current.Finished.TrySetResult(true);
        }
    }

    internal async Task<string?> ImportText(Window owner, ClipGroup group)
    {
        var dialog = new OpenFileDialog
        {
            Title = Words.ImportTextLines, Filter = Words.LineFilter,
            CheckFileExists = true, Multiselect = false
        };
        var result = await Transfer(owner, dialog, "Text", (path, token) => PrepareTextImport(path, group, token));
        if (result != null && owner == this && !exiting && Page.Content == null)
        {
            Search.Clear();
            ChangeFilter(group.Key, reset: true);
            Notice(result);
        }
        return result;
    }

    internal async Task<TransferPlan> PrepareTextImport(string path, ClipGroup group, CancellationToken token)
    {
        int limit = preferences.ItemMiB;
        var batch = await Task.Run(() => TextLines.Read(path, token, limit), token);
        var known = new HashSet<string>(items.Select(c => c.Digest));
        int existing = batch.Items.Count(c => known.Contains(c.Digest));
        string destination = group.CanAdd ? Words.Quoted(group.Label) : Words.AllHistory;
        return new TransferPlan(string.Format(Words.ImportInto, batch.Items.Length, destination),
            string.Format(Words.LineSummary, batch.Items.Length - existing, existing, batch.DuplicateCount),
            Words.LineHelp +
            (group.Smart ? Words.SmartOnly : ""),
            Words.ConfirmImport, cancel => ApplyImport(() => history.ImportLines(batch, group.Key, cancel)));
    }

    private static string ArchiveFilter => Words.BackupFilter;

    // Called by background export jobs. Keep disk I/O off the clipboard
    // queue and fetch at most one original attachment at a time.
    private Entry ExportAttachment(Core.Clip clip)
    {
        var entry = worker.Run(() => history.GetFull(clip)).GetAwaiter().GetResult();
        if (entry.Item.Digest != clip.Digest)
            throw new InvalidOperationException(Words.ChangedExport);
        return entry;
    }

    internal async Task<string?> ExportArchive(Window owner)
    {
        var dialog = new SaveFileDialog
        {
            Title = Words.ExportLocal, Filter = ArchiveFilter, DefaultExt = ".ocwin", AddExtension = true,
            OverwritePrompt = true, FileName = "Open Clipboard " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".ocwin"
        };
        var result = await Transfer(owner, dialog, "Shield", (path, _) => Task.FromResult(PrepareArchiveExport(path)));
        if (result != null && owner == this && !exiting) Notice(result);
        return result;
    }

    internal TransferPlan PrepareArchiveExport(string path)
    {
        if (!path.EndsWith(".ocwin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Words.BackupExtension);
        bool replace = File.Exists(path);
        var clips = items;
        var plan = groups;
        var count = clips.Length;
        var excluded = history.Unavailable == 0 ? "" : string.Format(Words.ExcludedFromExport, history.Unavailable) + "\n";
        return new TransferPlan(string.Format(Words.BackupSummary, count, plan.Length),
            excluded + string.Format(Words.BackupDetails, clips.Count(c => c.Pinned), clips.Count(c => c.Hidden), clips.Sum(c => c.FileImages.Length)),
            Words.BackupSecurity,
            Words.ConfirmExport, async token =>
            {
                await Task.Run(() => Exports.WriteFile(path, replace, stream =>
                    ArchiveFile.Write(stream, plan, clips, ExportAttachment, token)), token);
                return string.Format(Words.ExportedCount, count);
            });
    }

    internal async Task<string?> ImportArchive(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = Words.ImportLocal, Filter = ArchiveFilter, CheckFileExists = true, Multiselect = false
        };
        var result = await Transfer(owner, dialog, "Shield", async (path, token) =>
        {
            var archive = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                return ArchiveFile.Read(file, token);
            }, token);
            var known = new HashSet<string>(items.Select(c => c.Digest));
            int merged = archive.Entries.Count(e => known.Contains(e.Item.Digest));
            int total = archive.Entries.Length;
            var cutoff = preferences.Cutoff(DateTime.UtcNow);
            int expired = archive.Entries.Count(e => !e.Item.Protected && !known.Contains(e.Item.Digest) && e.Item.CopiedUtc < cutoff);
            int snapshots = archive.Entries.Sum(e => e.Item.FileImages.Length);
            return new TransferPlan(string.Format(Words.MergeSummary, total, archive.Groups.Length),
                string.Format(Words.MergeDetails, archive.CreatedUtc.ToLocalTime(), total - merged, merged, snapshots),
                Words.MergeHelp +
                (expired == 0 ? "" : string.Format(Words.PurgeWarning, expired)),
                Words.ConfirmMerge, cancel => ApplyImport(() => history.ImportArchive(archive, cancel)));
        });
        if (result != null && owner == this && !exiting) Notice(result);
        return result;
    }
}
