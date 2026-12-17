using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal async Task<string?> ExportMac(Window owner, ClipGroup? group = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = group == null ? Words.ExportMac : Words.ExportMacGroup,
            Filter = Words.MacArchiveFilter, DefaultExt = ".ocarchive", AddExtension = true, OverwritePrompt = true,
            FileName = "Open Clipboard " + (group == null ? "" : "Group ") + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".ocarchive"
        };
        var result = await Transfer(owner, dialog, "Save", (path, token) => PrepareMacExport(path, group, token));
        if (result != null && owner == this && !exiting) Notice(result);
        return result;
    }

    internal async Task<TransferPlan> PrepareMacExport(string path, ClipGroup? group, CancellationToken token)
    {
        if (!path.EndsWith(".ocarchive", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Words.MacExtension);
        bool replace = File.Exists(path);
        var snapshot = items;
        var definitions = groups;
        int unavailable = history.Unavailable;
        var plan = await Task.Run(() => new MacArchive.ExportPlan(definitions, snapshot, group, token), token);
        var lines = new List<string>();
        if (unavailable != 0) lines.Add(string.Format(Words.ExcludedFromExport, unavailable));
        lines.Add(plan.GroupName is string name ? string.Format(Words.GroupScope, name) :
            unavailable == 0 ? Words.AllHistoryScope : Words.ReadableHistory);
        lines.Add(string.Format(Words.ExportGroupCounts, plan.Groups, plan.Hidden));
        if (plan.LocalViews > 0) lines.Add(string.Format(Words.MacLocalViews, plan.LocalViews));
        if (plan.Files != 0) lines.Add(string.Format(Words.MacFileCount, plan.Files));
        if (plan.ImageSets != 0) lines.Add(string.Format(Words.MacImageSets, plan.ImageSets));
        if (plan.Skipped != 0) lines.Add(string.Format(Words.SmartGroupsSkipped, plan.Skipped));
        if (plan.MatchTexts != 0) lines.Add(string.Format(Words.MatchTexts, plan.MatchTexts));
        return new TransferPlan(string.Format(Words.ExportSummary, plan.Count), string.Join("\n", lines),
            Words.MacPlainWarning, Words.ExportMacPlain, async cancel =>
            {
                await Task.Run(() => plan.Save(path, replace, ExportAttachment, cancel), cancel);
                return string.Format(Words.ExportedCount, plan.Count);
            }, sensitive: true);
    }

    internal async Task<string?> ImportMac(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = Words.ImportMac, Filter = Words.MacArchiveFilter, CheckFileExists = true, Multiselect = false
        };
        bool hasClips = false;
        var result = await Transfer(owner, dialog, "Database", (path, token) =>
            PrepareMacImport(path, token, () => hasClips = true));
        if (result == null || exiting) return result;
        if (hasClips && owner is DatabaseWindow database) database.SetScope(MacArchive.HoldingKey);
        if (owner == this)
        {
            if (Page.Content == null && hasClips)
            {
                Search.Clear();
                ChangeFilter(MacArchive.HoldingKey, reset: true);
            }
            Notice(result);
        }
        return result;
    }

    internal async Task<TransferPlan> PrepareMacImport(string path, CancellationToken token, Action? selectGroup = null)
    {
        var snapshot = items;
        var batch = await Task.Run(() => MacArchive.Read(path, token, snapshot), token);
        var (merged, hidden, _) = History.EstimateImport(items, batch.Entries, preferences.Cutoff(DateTime.UtcNow));
        int count = batch.Entries.Length;
        if (count != 0) selectGroup?.Invoke();
        var lines = new List<string>
        {
            string.Format(Words.PlannedContent, count - merged, merged),
            string.Format(Words.MacStatus, batch.Entries.Count(e => e.Item.Pinned), batch.Entries.Count(e => e.Item.Hidden)),
            string.Format(Words.FileDuplicates, batch.Repeated, batch.TextFallbacks)
        };
        if (hidden > 0) lines.Add(string.Format(Words.HideWarning, hidden));
        if (batch.LocalViews > 0) lines.Add(string.Format(Words.MacLocalViews, batch.LocalViews));
        if (batch.Skipped + batch.SkippedGroups != 0)
            lines.Add(string.Format(Words.SkipUnsupported, batch.Skipped, batch.SkippedGroups));
        int extra = batch.Entries.Count(e => e.Item.Portable?.Alternate is { Length: > 0 });
        if (extra > 0) lines.Add(string.Format(Words.ExtraMatchText, extra));
        string target = groups.FirstOrDefault(g => g.Key == MacArchive.HoldingKey)?.Label ?? Words.MacGroup;
        int included = batch.Groups.Count(g => !g.SystemGroup && g.Key != MacArchive.HoldingKey);
        return new TransferPlan(string.Format(Words.ImportSummary, count, included), string.Join("\n", lines),
            count > 0 ? string.Format(Words.MacImportHint, target) : Words.ImportGroupsOnly, Words.ConfirmImport,
            cancel => ApplyImport(() => history.ImportPasteNow(batch, cancel)));
    }
}
