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
        ShowPage(new ExcludedAppsPage(this, preferences.Exclusions), Words.ExcludeApps);
    }

    internal async Task<bool> SaveExcludedApps(ExcludedAppsPage page, string expected, string text)
    {
        if (exiting || choosingFile || Page.Content != page) return false;
        if (expected != preferences.Exclusions) { Notice(Words.ListChanged); return false; }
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
                Title = Words.SelectApplication, Filter = Words.ExecutableFilter,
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
            var directory = FolderPicker.Choose(this, Words.ChooseExcludedFolder);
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
        ShowPage(page, Words.ContentRules);
        page.Highlight(highlight);
    }

    internal void EditExclusion(Exclusion? rule = null, bool fromHistory = false)
    {
        bool editing = rule != null && preferences.Rules.Any(r => r.Id == rule.Id);
        if (!editing && preferences.Rules.Length >= Exclusion.Limit)
        {
            Notice(Words.RuleLimit);
            return;
        }
        ShowPage(new ExclusionEditor(this, preferences.Rules, rule, fromHistory), editing ? Words.EditExclusion : Words.AddExclusion);
    }

    internal void SuggestRules(Row row)
    {
        if (choosingFile || exiting || Page.Content != null) return;
        if (preferences.Rules.Length >= Exclusion.Limit)
        {
            Notice(Words.RuleLimit);
            return;
        }
        var options = RuleSuggestion.For(row.Clip, row.Targets?.Best ?? 0);
        if (options.Length == 0) { EditExclusion(fromHistory: true); return; }
        ShowPage(new QuickRulePage(this, preferences.Rules, options, row), Words.AddExclusion);
    }

    internal void AddExclusions(ContextMenu menu, Row row, Action<Action> run, bool extended = false)
    {
        var quick = new MenuItem { Header = Words.AddExclusionMenu, ToolTip = Words.QuickRuleTip };
        quick.Click += (_, _) => run(() => SuggestRules(row));
        menu.Items.Add(quick);
        if (!extended) return;
        var options = new MenuItem { Header = Words.Exclusions };
        foreach (var candidate in RuleSuggestion.For(row.Clip, row.Targets?.Best ?? 0))
        {
            string title = candidate.Id.StartsWith("Format", StringComparison.Ordinal) ?
                Words.FormatPrefix + candidate.Rule.Pattern : candidate.Label;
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
        if (sequence != SystemClipboard.Sequence || preferences != settings) return (Words.ClipboardRuleChanged, [], null);
        return probe;
    }

    internal async Task<bool> SaveRules(Exclusion[] expected, Exclusion[] updated)
    {
        if (!preferences.Rules.SequenceEqual(expected))
        {
            Notice(Words.RuleChanged);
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
            Notice(Words.ExclusionSaved);
        }
        else
        {
            ShowRules(key);
            ((PrivacyPage)Page.Content).Outcome.Text = Words.ExclusionSaved;
        }
    }

    internal async void TransferRules(bool import)
    {
        string filter = Words.RuleFileFilter;
        var original = preferences.Rules;
        FileDialog dialog = import ? new OpenFileDialog
        {
            Title = Words.ImportContentRules, Filter = filter, CheckFileExists = true, Multiselect = false
        } : new SaveFileDialog
        {
            Title = Words.ExportContentRules, Filter = filter, DefaultExt = ".json", AddExtension = true,
            OverwritePrompt = true, FileName = "Open Clipboard Rules.json"
        };
        var result = await Transfer(this, dialog, "Shield", async (path, token) =>
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Words.ChooseJson);
            if (import)
            {
                var imported = await Task.Run(() =>
                {
                    using var file = File.OpenRead(path);
                    return RuleArchive.Read(file);
                }, token);
                var merged = RuleArchive.Merge(original, imported);
                int added = merged.Length - original.Length;
                return new TransferPlan(string.Format(Words.AddedRules, added, imported.Length - added),
                    Words.KeepExistingRules,
                    Words.CheckImportedRules,
                    Words.ConfirmImport, async cancellation =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!await SaveRules(original, merged)) throw new InvalidOperationException(Words.ImportFailed);
                        return string.Format(Words.RulesImported, added);
                    });
            }
            bool replace = File.Exists(path);
            return new TransferPlan(string.Format(Words.ExportRuleCount, original.Length),
                Words.RuleExportContents,
                Words.RuleFileWarning, Words.ConfirmExport, async cancellation =>
                {
                    await Task.Run(() => Exports.WriteFile(path, replace, stream => RuleArchive.Write(stream, original)), cancellation);
                    return string.Format(Words.RuleExported, original.Length);
                });
        });
        if (!exiting && result != null) Notice(result);
    }
}
