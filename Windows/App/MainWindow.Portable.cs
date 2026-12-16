using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        var result = await Transfer(owner, dialog, "Database", async (path, token) =>
        {
            var batch = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                return PasteNow.Read(file, token);
            }, token);
            var known = new HashSet<string>(items.Select(c => c.Digest));
            int merged = batch.Entries.Count(e => known.Contains(e.Item.Digest));
            int count = batch.Entries.Length;
            showGroup = count > 0;
            var lines = new List<string>
            {
                $"预计新增 {count - merged:N0} 条，合并本地 {merged:N0} 条。",
                $"文件内重复 {batch.Repeated:N0} 条，转为文本 {batch.TextFallbacks:N0} 条。"
            };
            if (batch.Skipped + batch.SkippedGroups > 0)
                lines.Add($"将跳过 {batch.Skipped:N0} 条不支持的记录和 {batch.SkippedGroups:N0} 个分组。");
            if (batch.Exclusions > 0) lines.Add($"另有 {batch.Exclusions:N0} 条排除规则，不会自动启用或导入。");
            string target = groups.FirstOrDefault(g => g.Key == PasteNow.HoldingKey)?.Name ?? "从 PasteNow 导入的条目";
            int groupsIncluded = batch.Groups.Count(g => !g.SystemGroup && g.Key != PasteNow.HoldingKey);
            string hint = count > 0 ? $"条目集中放在「{target}」并保留原日期。重复内容保留本地标题并合并分组和置顶。请仅导入可信文件。" :
                "只迁移分组，不修改已有条目。";
            return new TransferPlan($"导入 {count:N0} 条记录和 {groupsIncluded:N0} 个分组",
                string.Join("\n", lines), hint, "确认导入", cancel => ApplyImport(() => history.ImportPasteNow(batch, cancel)));
        });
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

    internal async Task<string?> ExportPortable(Window owner, ClipGroup? group = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = group == null ? "导出为 PasteNow 格式" : "导出分组为 PasteNow 格式",
            Filter = PortableFilter, DefaultExt = ".json", AddExtension = true, OverwritePrompt = true,
            FileName = "Open Clipboard " + (group == null ? "" : "Group ") + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".json"
        };
        var result = await Transfer(owner, dialog, "Save", async (path, token) =>
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请将文件保存为 .json 格式。");
            bool replace = File.Exists(path);
            var snapshot = items;
            var definitions = groups;
            var batch = await Task.Run(() => PasteNow.Export(definitions, snapshot, group?.Key, ExportAttachment, token), token);
            var lines = new List<string>
            {
                group == null ? "包含全部历史，忽略搜索词和选区。" : $"仅包含「{group.Name}」整个分组，忽略搜索词和选区。",
                $"共 {batch.Groups:N0} 个分组，含 {batch.Hidden:N0} 条首页隐藏记录。"
            };
            if (batch.Rows > batch.Count) lines.Add($"多重分组会生成 {batch.Rows - batch.Count:N0} 个副本。");
            if (batch.SkippedGroups > 0) lines.Add($"不兼容的 {batch.SkippedGroups:N0} 个智能分组将跳过。");
            if (batch.Paths + batch.PlainFallbacks > 0) lines.Add($"转为文本的文件路径 {batch.Paths:N0} 条，富文本 {batch.PlainFallbacks:N0} 条。");
            string size = batch.Bytes < 1048576 ? $"{Math.Ceiling(batch.Bytes / 1024d):N0} KiB" : $"{batch.Bytes / 1048576d:N1} MiB";
            return new TransferPlan($"导出 {batch.Count:N0} 条记录  ·  {size}", string.Join("\n", lines),
                "JSON 未加密，任何拿到文件的人都能读取内容和来源。请存放在安全位置。排除规则和统计不会导出。",
                "导出明文 JSON", async cancel =>
                {
                    await Task.Run(() => Exports.WriteFile(path, replace, stream => batch.Write(stream, cancel)), cancel);
                    return $"已导出 {batch.Count:N0} 条记录";
                });
        });
        if (result != null && owner == this && !exiting) Notice(result);
        return result;
    }
}
