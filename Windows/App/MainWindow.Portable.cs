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
    private const string PortableFilter = "PasteNow 历史 (*.json)|*.json";

    internal async Task<string?> ImportPortable(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "从 PasteNow 导入", Filter = PortableFilter, CheckFileExists = true, Multiselect = false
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

    internal async Task<TransferPlan> PreparePortableImport(string path, CancellationToken token, Action? selectGroup = null)
    {
        var batch = await Task.Run(() =>
        {
            using var file = File.OpenRead(path);
            return PasteNow.Read(file, token);
        }, token);
        var known = new HashSet<string>(items.Select(c => c.Digest));
        int merged = batch.Entries.Count(e => known.Contains(e.Item.Digest));
        int count = batch.Entries.Length;
        if (count != 0) selectGroup?.Invoke();
        var lines = new List<string>();
        if (batch.HasLibrary)
        {
            lines.Add($"预计新增 {count - merged:N0} 条，合并本地 {merged:N0} 条。");
            lines.Add($"文件内重复 {batch.Repeated:N0} 条，转为文本 {batch.TextFallbacks:N0} 条。");
            int extra = batch.Entries.Count(e => e.Item.Portable?.Alternate is { Length: > 0 });
            if (extra > 0) lines.Add($"其中 {extra:N0} 条另存 PasteNow 匹配文本，供智能分组使用。");
        }
        else lines.Add("此次不会更改历史记录或分组。");
        if (batch.Skipped + batch.SkippedGroups > 0)
            lines.Add($"将跳过 {batch.Skipped:N0} 条不支持的记录和 {batch.SkippedGroups:N0} 个分组。");
        string target = groups.FirstOrDefault(g => g.Key == PasteNow.HoldingKey)?.Label ?? "从 PasteNow 导入的条目";
        int groupsIncluded = batch.Groups.Count(g => !g.SystemGroup && g.Key != PasteNow.HoldingKey);
        string heading = batch.HasLibrary ? $"导入 {count:N0} 条记录和 {groupsIncluded:N0} 个分组" : "仅导入排除规则";
        string hint = count > 0 ? $"条目集中放在「{target}」并保留原日期。重复内容保留本地标题并合并分组和置顶。请仅导入可信文件。" :
            batch.HasLibrary ? "导入分组，不修改已有条目。请仅导入可信文件。" : "可在设置的「内容排除规则」中查看。请仅导入可信文件。";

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
                    return (batch.HasLibrary ? message + " · " : "") + $"新增 {review.Included.Length:N0} 条排除规则";
                }
                finally { applyingPortableRules = false; }
            }

            option = new TransferRules(review, !batch.HasLibrary, review.Included.Length > 0 ? WithRules : null);
        }
        return new TransferPlan(heading, string.Join("\n", lines), hint, "确认导入",
            cancel => ApplyImport(() => history.ImportPasteNow(batch, cancel)), option);
    }

    internal async Task<string?> ExportPortable(Window owner, ClipGroup? group = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = group == null ? "导出为 PasteNow 格式" : "导出分组为 PasteNow 格式",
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
            throw new InvalidDataException("请将文件保存为 .json 格式。");
        bool replace = File.Exists(path);
        var snapshot = items;
        var definitions = groups;
        var review = group == null ? PasteNow.ReviewExport(preferences) : null;
        var batch = await Task.Run(() => PasteNow.Export(definitions, snapshot, group?.Key, ExportAttachment, token, review), token);
        var lines = new List<string>();
        if (batch.Count == 0) lines.Add("当前没有历史记录。本次只导出兼容的排除规则。");
        else
        {
            lines.Add(group == null ? "包含全部历史，忽略搜索词和选区。" : $"仅包含「{group.Label}」整个分组，忽略搜索词和选区。");
            lines.Add($"共 {batch.Groups:N0} 个分组，含 {batch.Hidden:N0} 条首页隐藏记录。");
        }
        if (batch.Rows > batch.Count) lines.Add($"多重分组会生成 {batch.Rows - batch.Count:N0} 个副本。");
        if (batch.SkippedGroups > 0) lines.Add($"不兼容的 {batch.SkippedGroups:N0} 个智能分组将跳过。");
        if (batch.Paths + batch.PlainFallbacks > 0) lines.Add($"转为文本的文件路径 {batch.Paths:N0} 条，富文本 {batch.PlainFallbacks:N0} 条。");
        if (batch.AlternateBodies > 0) lines.Add($"另含 {batch.AlternateBodies:N0} 条 PasteNow 匹配文本，可能与可见正文不同。");
        string Title(int bytes)
        {
            string count = batch.Count == 0 ? "仅导出排除规则" : $"导出 {batch.Count:N0} 条记录";
            string size = bytes < 1048576 ? $"{Math.Ceiling(bytes / 1024d):N0} KiB" : $"{bytes / 1048576d:N1} MiB";
            return bytes == 0 ? count : count + "  ·  " + size;
        }
        async Task<string> Save(CancellationToken cancel, bool includeRules)
        {
            if (includeRules) review!.CheckCurrent(preferences);
            await Task.Run(() => Exports.WriteFile(path, replace, stream => batch.Write(stream, cancel, includeRules)), cancel);
            string result = batch.Count == 0 ? "" : $"{batch.Count:N0} 条记录";
            if (includeRules) result += (batch.Count == 0 ? "" : "、") + $"{review!.Included.Length:N0} 条排除规则";
            return "已导出 " + result;
        }

        TransferRules? option = null;
        if (review is { Total: > 0 })
            option = new TransferRules(review, batch.Count == 0, batch.BytesWithRules.HasValue ? cancel => Save(cancel, true) : null,
                batch.BytesWithRules is { } bytes ? Title(bytes) : null);
        return new TransferPlan(Title(batch.Bytes), string.Join("\n", lines),
            "JSON 未加密，任何拿到文件的人都能读取内容。请存放在安全位置。不会导出累计统计。",
            "导出明文 JSON", cancel => Save(cancel, false), option);
    }
}
