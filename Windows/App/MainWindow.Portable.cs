using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private static string PortableFilter => Words.PasteNowFilter;

    internal async Task<string?> ImportPortable(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = Words.ImportFromPasteNow, Filter = PortableFilter, CheckFileExists = true, Multiselect = false
        };
        bool showGroup = false;
        var result = await Transfer(owner, dialog, "Database", (path, token) =>
            PreparePortableImport(path, token, () => showGroup = true));
        if (result != null && !exiting)
        {
            if (owner is DatabaseWindow database && showGroup) database.SetScope(PasteNow.HoldingKey);
            if (owner == this)
            {
                if (Page.Content == null && showGroup)
                {
                    Search.Clear();
                    ChangeFilter(PasteNow.HoldingKey, reset: true);
                }
                Notice(result);
            }
        }
        return result;
    }

    private bool applyingPortableRules;

    private static void ExplainUnsupported(List<string> lines, PasteNow.Incoming batch)
    {
        if (batch.SkippedGroups > 0)
            lines.Add(string.Format(Words.SkipUnsupported, batch.Unsupported, batch.SkippedGroups));
        else if (batch.Unsupported > 0)
            lines.Add(string.Format(Words.UnsupportedClips, batch.Unsupported));
    }

    internal async Task<TransferPlan> PreparePortableImport(string path, CancellationToken token, Action? selectGroup = null)
    {
        var batch = await Task.Run(() =>
        {
            using var file = File.OpenRead(path);
            return PasteNow.Read(file, token);
        }, token);
        var (merged, hidden, _) = History.EstimateImport(items, batch.Entries, preferences.Cutoff(DateTime.UtcNow));
        int count = batch.Entries.Length;
        if (count != 0) selectGroup?.Invoke();
        var lines = new List<string>();
        if (batch.HasLibrary)
        {
            lines.Add(string.Format(Words.PlannedContent, count - merged, merged));
            lines.Add(string.Format(Words.FileDuplicates, batch.Repeated, batch.TextFallbacks));
            if (hidden > 0) lines.Add(string.Format(Words.HideWarning, hidden));
            int extra = batch.Entries.Count(e => e.Item.Portable?.Alternate is { Length: > 0 });
            if (extra > 0) lines.Add(string.Format(Words.ExtraMatchText, extra));
        }
        else lines.Add(Words.NoHistoryChanges);
        ExplainUnsupported(lines, batch);
        string target = groups.FirstOrDefault(g => g.Key == PasteNow.HoldingKey)?.Label ?? Words.ImportedGroup;
        int groupsIncluded = batch.Groups.Count(g => !g.SystemGroup && g.Key != PasteNow.HoldingKey);
        string heading = batch.HasLibrary ? string.Format(Words.ImportSummary, count, groupsIncluded) : Words.RulesOnlyImport;
        string hint = count > 0 ? string.Format(Words.ImportDetail, target) :
            batch.HasLibrary ? Words.ImportGroupsOnly : Words.ImportRulesOnly;

        TransferRules? option = null;
        if (batch.Exclusions > 0)
        {
            var review = PasteNow.ReviewImport(batch, preferences);
            async Task<string> WithRules(CancellationToken cancel)
            {
                review.CheckCurrent(preferences);
                applyingPortableRules = true;
                try
                {
                    string message = await ApplyImport(() => history.ImportPasteNow(batch, cancel, review), syncRules: true);
                    return (batch.HasLibrary ? message + " · " : "") + string.Format(Words.NewRules, review.Included.Length);
                }
                finally { applyingPortableRules = false; }
            }

            option = new TransferRules(review, !batch.HasLibrary, review.Included.Length > 0 ? WithRules : null);
        }
        return new TransferPlan(heading, string.Join("\n", lines), hint, Words.ConfirmImport,
            cancel => ApplyImport(() => history.ImportPasteNow(batch, cancel)), option, privateSkipped: batch.PrivateSkipped);
    }

    internal async Task<string?> ExportPortable(Window owner, ClipGroup? group = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = group == null ? Words.ExportToPasteNow : Words.ExportGroupToPasteNow,
            Filter = PortableFilter, DefaultExt = ".json", AddExtension = true, OverwritePrompt = true,
            FileName = "Open Clipboard " + (group == null ? "" : "Group ") + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".json"
        };
        var result = await Transfer(owner, dialog, "Save", (path, token) => PreparePortableExport(path, group, token));
        if (result != null && owner == this && !exiting) Notice(result);
        return result;
    }

    internal async Task<TransferPlan> PreparePortableExport(string path, ClipGroup? group, CancellationToken token)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Words.RequestJson);
        bool replace = File.Exists(path);
        var snapshot = items;
        var definitions = groups;
        var review = group == null ? PasteNow.ReviewExport(preferences) : null;
        var batch = await Task.Run(() => PasteNow.Export(definitions, snapshot, group?.Key, ExportAttachment, token, review), token);
        var lines = new List<string>();
        if (history.Unavailable > 0) lines.Add(string.Format(Words.ExcludedFromExport, history.Unavailable));
        if (batch.Count == 0) lines.Add(Words.EmptyHistoryExport);
        else
        {
            lines.Add(group != null ? string.Format(Words.GroupScope, group.Label) :
                history.Unavailable == 0 ? Words.AllHistoryScope : Words.ReadableHistory);
            lines.Add(string.Format(Words.ExportGroupCounts, batch.Groups, batch.Hidden));
        }
        if (batch.ImageGroups > 0) lines.Add(string.Format(Words.SplitImages, batch.ImageGroups, batch.GroupPictures));
        int copies = batch.Rows - batch.Count - batch.GroupPictures + batch.ImageGroups;
        if (copies > 0) lines.Add(string.Format(Words.ExtraCopies, copies));
        if (batch.SkippedGroups > 0) lines.Add(string.Format(Words.SmartGroupsSkipped, batch.SkippedGroups));
        if (batch.Paths + batch.PlainFallbacks > 0) lines.Add(string.Format(Words.TextFallbackCounts, batch.Paths, batch.PlainFallbacks));
        if (batch.AlternateBodies > 0) lines.Add(string.Format(Words.MatchTexts, batch.AlternateBodies));
        string Title(int bytes)
        {
            string count = batch.Count == 0 ? Words.RulesOnlyExport : string.Format(Words.ExportSummary, batch.Count);
            string size = bytes < 1048576 ? $"{Math.Ceiling(bytes / 1024d):N0} KiB" : $"{bytes / 1048576d:N1} MiB";
            return bytes == 0 ? count : count + "  ·  " + size;
        }
        async Task<string> Save(CancellationToken cancel, bool includeRules)
        {
            if (includeRules) review!.CheckCurrent(preferences);
            await Task.Run(() => Exports.WriteFile(path, replace, stream => batch.Write(stream, cancel, includeRules)), cancel);
            string result = batch.Count == 0 ? "" : string.Format(Words.SummaryClips, batch.Count);
            if (includeRules) result += (batch.Count == 0 ? "" : Words.ListSeparator) + string.Format(Words.SummaryRules, review!.Included.Length);
            return Words.ExportedPrefix + result;
        }

        TransferRules? option = null;
        if (review is { Total: > 0 })
            option = new TransferRules(review, batch.Count == 0, batch.BytesWithRules.HasValue ? cancel => Save(cancel, true) : null,
                batch.BytesWithRules is { } bytes ? Title(bytes) : null);
        return new TransferPlan(Title(batch.Bytes), string.Join("\n", lines),
            Words.PlainJsonWarning,
            Words.ExportPlainJson, cancel => Save(cancel, false), option, sensitive: true);
    }
}
