using System;
using System.Collections.Generic;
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
        var batch = await Task.Run(() => MacArchive.Read(path, token), token);
        var known = new HashSet<string>(items.Select(c => c.Digest));
        int merged = batch.Entries.Count(e => known.Contains(e.Item.Digest));
        int count = batch.Entries.Length;
        if (count != 0) selectGroup?.Invoke();
        var lines = new List<string>
        {
            string.Format(Words.PlannedContent, count - merged, merged),
            string.Format(Words.MacStatus, batch.Entries.Count(e => e.Item.Pinned), batch.Entries.Count(e => e.Item.Hidden)),
            string.Format(Words.FileDuplicates, batch.Repeated, batch.TextFallbacks)
        };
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
