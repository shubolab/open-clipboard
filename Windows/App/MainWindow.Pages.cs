using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly SettingsPosition lastSettings = new();
    internal string ActiveKey => Shortcut;
    internal string ActiveBinding(GlobalAction action) => desktop?.Bindings[action] ?? HotKeys.Get(preferences, action);
    internal bool Ask(string text) => MessageBox.Show(this, text, "Open Clipboard",
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool MayDiscard() => Page.Content switch
    {
        DetailPage { Dirty: true } => Ask(Words.DiscardText),
        TitlePage { Dirty: true } => Ask(Words.DiscardTitle),
        QuickRulePage { Saving: true } => false,
        QuickRulePage { Dirty: true } => Ask(Words.DiscardConditions),
        ExclusionEditor { Dirty: true } => Ask(Words.DiscardExclusions),
        GroupEditor { Dirty: true } => Ask(Words.DiscardGroup),
        ExcludedAppsPage { Dirty: true } => Ask(Words.DiscardNames),
        _ => true
    };

    private void Back()
    {
        if (Page.Content is DetailPage link && link.CancelWebName()) return;
        if (Page.Content is DetailPage { Picker: { } picker }) { picker.Dismiss(); return; }
        if (Page.Content is DetailPage { Editing: false })
        {
            ShowHistory();
            // With a nonempty search, Space in the text field would append
            // a space and reset the result selection instead of reopening it.
            if (List.SelectedItem != null) List.Focus();
            return;
        }
        if (Page.Content is DiagnosticsPage or GuidePage { FromSettings: true }) { Settings(); return; }
        if (Page.Content is ExcludedAppsPage apps)
        {
            if (!apps.IsEnabled || !MayDiscard()) return;
            if (!apps.CloseOverlay()) Settings();
            return;
        }
        if (Page.Content is ExclusionEditor rule)
        {
            if (!MayDiscard()) return;
            if (rule.FromHistory) ShowHistory();
            else ShowRules();
            return;
        }
        if (Page.Content is PrivacyPage) { Settings(); return; }
        if (Page.Content is ShortcutPage shortcuts)
        {
            if (!shortcuts.StopRecording()) Settings();
            return;
        }
        if (Page.Content is GroupEditor editor && editor.CloseSources()) return;
        if (Page.Content is TitlePage || MayDiscard()) ShowHistory();
    }

    private void ShowPage(UserControl? content, string heading)
    {
        CancelPreviewDrag();
        Targets.Cancel(this);
        CancelShare(this);
        pending?.Cancel();
        CancelSelection();
        ClearNotice();
        if (Page.Content is SettingsPage settings) settings.Remember();
        (Page.Content as DetailPage)?.CancelPicture();
        bool reader = content is DetailPage { Editing: false };
        bool opening = reader && Page.Content is not DetailPage { Editing: false };
        if (!reader) RestoreReaderFrame();
        bool browsing = content == null;
        Browser.Visibility = Brand.Visibility = SettingsButton.Visibility = NewButton.Visibility =
            browsing ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = Page.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
        PreviewNavigation.Visibility = reader ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = heading;
        Page.Content = content;
        Page.MaxWidth = content is DetailPage or SettingsPage ? double.PositiveInfinity : 620;
        UpdateFrame();
        UpdatePreviewNavigation(opening);
    }

    private int PreviewIndex() => Page.Content is DetailPage { Editing: false, ItemId: long id }
        ? List.Items.IndexOf(List.Items.Cast<Row>().FirstOrDefault(r => r.Clip.Id == id)) : -1;

    private void UpdatePreviewNavigation(bool opening = false)
    {
        int index = quickIndex = PreviewIndex();
        if (index < 0) RestoreReaderFrame();
        else if (opening && !layout.HideQuickList) WidenReader();
        FitQuickList();
        if (QuickPane.Visibility == Visibility.Visible) SyncQuickList();
        PreviousRecord.IsEnabled = index > 0 && !Busy;
        NextRecord.IsEnabled = index >= 0 && index + 1 < List.Items.Count && !Busy;
    }

    private void PreviousRecordClicked(object sender, RoutedEventArgs e) => MovePreview(-1);
    private void NextRecordClicked(object sender, RoutedEventArgs e) => MovePreview(1);
    private void MovePreview(int step)
    {
        int index = PreviewIndex();
        if (index >= 0) PreviewAt(index + step);
    }

    private bool PreviewAt(int next)
    {
        if (Busy || writing || choosingFile || exiting || next < 0 || next >= List.Items.Count ||
            Page.Content is not DetailPage { Editing: false, Picker: null }) return false;
        List.UnselectAll();
        List.SelectedIndex = next;
        List.Reveal(next);
        Detail((Row)List.Items[next], false);
        return true;
    }

    internal void ShowHistory()
    {
        ShowPage(null, history.IsDemo ? Words.Demo : "Open Clipboard");
        Search.Focus();
    }

    // Only an explicit launcher action presents the tour. Background startup
    // and a global hotkey must never steal the user's first paste.
    private bool presentedFreshHistory;

    internal void Launch()
    {
        Open();
        if (!IsVisible || Page.Content != null || choosingFile || history.IsDemo) return;
        if (history.CreatedReplacement && !presentedFreshHistory)
        {
            presentedFreshHistory = true;
            OpenDataSettings();
        }
        else if (preferences.WelcomePending) Guide(GuideSection.Welcome, true);
        else if (CanSuggestRestart) SuggestRestart();
    }

    internal void Guide(GuideSection section, bool first = false)
    {
        if (exiting || choosingFile || !IsVisible || !MayDiscard()) return;
        if (Page.Content is GuidePage active) { active.Select(section); return; }
        var guide = new GuidePage(this, preferences, section, first, Page.Content is SettingsPage, history.IsDemo);
        ShowPage(guide, Words.Help);
        if (!preferences.WelcomePending) return;
        var next = preferences.Clone();
        next.WelcomePending = false;
        _ = SavePreferences(next);
    }

    internal void Shortcuts()
    {
        if (choosingFile || !MayDiscard()) return;
        ShowPage(new ShortcutPage(this, preferences), Words.Shortcuts);
    }

    internal void Settings()
    {
        if (choosingFile) return;
        if (Page.Content != null && !MayDiscard()) return;
        ShowPage(new SettingsPage(this, preferences, SavePreferences, lastSettings, history.IsDemo), Words.Settings);
        RefreshLogin();
    }

    internal async void Detail(Row? row, bool edit, DetailPage.ReadingPosition? readingPosition = null,
        int imageIndex = 0, int? textOffset = null)
    {
        if (edit && row?.Clip.Kind == Kind.Image) { EditImage(row); return; }
        if (edit && row != null) { EditText(row); return; }
        var destination = ActiveGroup;
        var detail = new DetailPage(row, edit, readingPosition, imageIndex, textOffset);
        if (row != null && !edit)
        {
            BindDetach(detail);
            detail.BindContent(this, row);
            SetPreviewDestination(detail);
            detail.PasteRequested += () =>
            {
                if (Page.Content != detail) return;
                if (!CanPaste)
                {
                    UpdateStatus();
                    Notice(Words.TargetUnavailable);
                    return;
                }
                Confirm(row, asText: PasteKeys.ForPointer(Keyboard.Modifiers));
            };
            detail.OpenRequested += (address, action) => _ = OpenTarget(row, address, action, detail: detail);
            detail.ConvertRequested += style => { if (Page.Content == detail) TakeFormat(row, true, style); };
            detail.ExportRequested += () => ExportItem(detail.DisplayedRow ?? row);
            detail.ShareRequested += () => ShareItems(this, [(detail.DisplayedRow ?? row).Clip], () => Page.Content == detail);
        }
        detail.EditRequested += () =>
        {
            if (detail.DisplayedRow is Row { Clip.Kind: Kind.Image } image) EditImage(image, this, detail.ImageIndex);
            else Detail(detail.DisplayedRow ?? row, true);
        };
        detail.TakeRequested += (plain, copy) =>
        {
            if (row != null && Page.Content == detail) Confirm(row, copy, plain);
        };
        detail.Save += async text =>
        {
            if (!detail.IsEnabled) return;
            if (row != null && !detail.Dirty) { ShowHistory(); return; }
            detail.IsEnabled = false;
            bool ok = await Update(() =>
            {
                history.Add(new Entry(Core.Clip.FromText(text, "Open Clipboard")), destination.Key);
            }, first: true);
            detail.IsEnabled = true;
            if (!ok || Page.Content != detail) return;
            ShowHistory();
            Search.Clear();
            ChangeFilter(destination.Key, reset: true);
            Notice(Words.SavedText);
        };
        ShowPage(detail, edit ? row == null ? Words.NewText : Words.EditText : Words.ClipDetails);
        if (row?.Clip.Kind == Kind.Image)
        {
            try { await detail.ReadPicture(this, row.Clip); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (Page.Content == detail) ShowFailure(error); }
        }
    }

    internal void Rename(Row row)
    {
        CancelTitle(row.Clip.Id);
        var page = new TitlePage(row);
        double? offset = Scroller?.VerticalOffset;
        page.Save += async title =>
        {
            if (!page.IsEnabled) return;
            if (!page.Dirty) { ShowHistory(); return; }
            page.IsEnabled = false;
            var id = row.Clip.Id;
            var ok = await Update(() => history.Rename(row.Clip, title), id, offset: offset);
            page.IsEnabled = true;
            if (!ok || Page.Content != page) return;
            ShowHistory();
            Notice(string.IsNullOrWhiteSpace(title) ? Words.TitleRemoved : Words.SavedTitle);
        };
        ShowPage(page, Words.Rename);
    }

    internal bool ConfirmRetention(Preferences proposed)
    {
        DateTime cutoff = proposed.Cutoff(DateTime.UtcNow);
        var affected = items.Where(c => !c.Pinned && !c.Hidden && c.CopiedUtc < cutoff).ToArray();
        if (affected.Length == 0) return true;
        int hide = affected.Count(c => c.Groups.Length > 0);
        return Ask(string.Format(Words.RetentionConfirm, affected.Length - hide, hide));
    }
}
