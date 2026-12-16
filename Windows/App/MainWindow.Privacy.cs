using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal Clip[] SourcesForPrivacy => items;
    internal SourceIcons ApplicationIcons => sourceIcons;
    internal void AppNotice(string message) => Notice(message);

    internal void ManageExcludedApps()
    {
        if (choosingFile || exiting || !MayDiscard()) return;
        ShowPage(new ExcludedAppsPage(this, preferences.Exclusions), "排除应用");
    }

    internal async Task<bool> SaveExcludedApps(ExcludedAppsPage page, string expected, string text)
    {
        if (exiting || choosingFile || Page.Content != page) return false;
        if (expected != preferences.Exclusions) { Notice("列表已变化，请重新打开后再修改。"); return false; }
        var next = preferences.Clone();
        next.Exclusions = text;
        return await SavePreferences(next) && !exiting && Page.Content == page;
    }

    internal string[]? PickApplications()
    {
        if (choosingFile || exiting || writing) return null;
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var picker = new OpenFileDialog
            {
                Title = "选择应用程序", Filter = "Windows 应用程序 (*.exe)|*.exe",
                Multiselect = true, RestoreDirectory = true, ValidateNames = true,
                CheckFileExists = true, CheckPathExists = true
            };
            if (picker.ShowDialog(this) != true || exiting) return null;
            return ProcessNames.FromFiles(picker.SafeFileNames);
        }
        catch (Exception error) { ShowFailure(error); return null; }
        finally { choosingFile = false; }
    }

    internal string? PickExcludedFolder(ExclusionEditor editor)
    {
        if (choosingFile || exiting || writing || Page.Content != editor) return null;
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var directory = FolderPicker.Choose(this, "选择要排除的文件夹");
            return !exiting && Page.Content == editor ? directory : null;
        }
        catch (Exception error) { ShowFailure(error); return null; }
        finally { choosingFile = false; }
    }

    internal void Privacy()
    {
        if (!choosingFile && MayDiscard()) ShowRules();
    }

    private void ShowRules(string? highlight = null)
    {
        var page = new PrivacyPage(this, preferences);
        ShowPage(page, "内容排除规则");
        page.Highlight(highlight);
    }

    internal void EditExclusion(Exclusion? rule = null, bool fromHistory = false)
    {
        bool editing = rule != null && preferences.Rules.Any(r => r.Id == rule.Id);
        if (!editing && preferences.Rules.Length >= Exclusion.Limit)
        {
            Notice("已有 128 条规则，请先移除不再使用的规则。");
            return;
        }
        ShowPage(new ExclusionEditor(this, preferences.Rules, rule, fromHistory), editing ? "编辑排除规则" : "添加排除规则");
    }

    internal void SuggestRules(Row row)
    {
        if (choosingFile || exiting || Page.Content != null) return;
        if (preferences.Rules.Length >= Exclusion.Limit)
        {
            Notice("已有 128 条规则，请先移除不再使用的规则。");
            return;
        }
        var options = RuleSuggestion.For(row.Clip, row.Targets?.Best ?? 0);
        if (options.Length == 0) { EditExclusion(fromHistory: true); return; }
        ShowPage(new QuickRulePage(this, preferences.Rules, options, row), "添加排除规则");
    }

    internal void AddExclusions(ContextMenu menu, Row row, Action<Action> run, bool extended = false)
    {
        var quick = new MenuItem { Header = "添加排除规则…", ToolTip = "从这条记录勾选多项条件。Alt + 右键或 Ctrl+Shift+F10 可编辑单项。" };
        quick.Click += (_, _) => run(() => SuggestRules(row));
        menu.Items.Add(quick);
        if (!extended) return;
        var options = new MenuItem { Header = "排除规则" };
        foreach (var candidate in RuleSuggestion.For(row.Clip, row.Targets?.Best ?? 0))
        {
            string title = candidate.Id.StartsWith("Format", StringComparison.Ordinal) ?
                "格式 · " + candidate.Rule.Pattern : candidate.Label;
            var item = new MenuItem { Header = new TextBlock { Text = title, MaxWidth = 300,
                TextTrimming = System.Windows.TextTrimming.CharacterEllipsis } };
            item.Click += (_, _) => run(() => EditExclusion(candidate.Rule, fromHistory: true));
            options.Items.Add(item);
        }
        if (options.Items.Count > 0) menu.Items.Add(options);
    }

    internal async void InspectHits(PrivacyPage page)
    {
        try
        {
            var hits = await worker.Run(() => history.Usage.Hits);
            if (!exiting && Page.Content == page) page.Sync(preferences, hits);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    internal async Task<(string Outcome, string[] Formats, string? Match)> ProbeClipboard()
    {
        uint sequence = SystemClipboard.Sequence;
        var settings = preferences;
        var probe = await worker.Run(() =>
        {
            var data = SystemClipboard.Read(sequence, history.Settings, IntPtr.Zero);
            // The UI receives no text, image data or file paths.
            return (data.Outcome, data.Formats, data.Match);
        });
        if (sequence != SystemClipboard.Sequence || preferences != settings) return ("剪贴板或规则已更新，请重试", [], null);
        return probe;
    }

    internal async Task<bool> SaveRules(Exclusion[] expected, Exclusion[] updated)
    {
        if (!preferences.Rules.SequenceEqual(expected))
        {
            Notice("规则已更改，请重新打开。");
            return false;
        }
        var next = preferences.Clone();
        next.Rules = updated;
        return await SavePreferences(next);
    }

    internal void FinishRule(ExclusionEditor editor, string key)
    {
        if (Page.Content != editor) return;
        if (editor.FromHistory)
        {
            ShowHistory();
            Notice("排除规则已保存");
        }
        else
        {
            ShowRules(key);
            ((PrivacyPage)Page.Content).Outcome.Text = "排除规则已保存";
        }
    }

    internal async void TransferRules(bool import)
    {
        const string filter = "Open Clipboard 内容排除规则 (*.json)|*.json";
        var original = preferences.Rules;
        FileDialog dialog = import ? new OpenFileDialog
        {
            Title = "导入内容排除规则", Filter = filter, CheckFileExists = true, Multiselect = false
        } : new SaveFileDialog
        {
            Title = "导出内容排除规则", Filter = filter, DefaultExt = ".json", AddExtension = true,
            OverwritePrompt = true, FileName = "Open Clipboard Rules.json"
        };
        var result = await Transfer(this, dialog, "Shield", async (path, token) =>
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择 .json 文件。");
            if (import)
            {
                var imported = await Task.Run(() =>
                {
                    using var file = File.OpenRead(path);
                    return RuleArchive.Read(file);
                }, token);
                var merged = RuleArchive.Merge(original, imported);
                int added = merged.Length - original.Length;
                return new TransferPlan($"新增 {added} 条规则，跳过 {imported.Length - added} 条重复条件",
                    "现有规则和启用状态会保留。新规则从下次复制开始生效。",
                    "跨平台导入后请核对进程名、目录、格式名和正则语法。仅导入你信任的文件。",
                    "确认导入", async cancellation =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!await SaveRules(original, merged)) throw new InvalidOperationException("导入失败，请重试。");
                        return $"已添加 {added} 条内容排除规则";
                    });
            }
            bool replace = File.Exists(path);
            return new TransferPlan($"导出 {original.Length} 条内容排除规则",
                "包含规则名称、匹配条件与启用状态。不会导出历史记录、命中统计或单独的应用排除列表。",
                "JSON 文件未加密，匹配条件可能含有私密文字。请妥善保存。", "确认导出", async cancellation =>
                {
                    await Task.Run(() => Exports.WriteFile(path, replace, stream => RuleArchive.Write(stream, original)), cancellation);
                    return $"已导出 {original.Length} 条内容排除规则";
                });
        });
        if (!exiting && result != null) Notice(result);
    }
}
