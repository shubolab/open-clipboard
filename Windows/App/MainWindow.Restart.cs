using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly IRestartRegistration? restart;
    private bool restartActive, restartSuggestion;

    internal bool CanSuggestRestart => restartSuggestion && restart != null && !preferences.OfferRestart &&
        !restartActive && !preferences.SkipRestartSuggestions;

    internal RestartStatus RestartState => history.IsDemo ? RestartStatus.Demo :
        restartActive ? preferences.OfferRestart ? RestartStatus.Ready : RestartStatus.Temporary :
        preferences.OfferRestart ? RestartStatus.Failed :
        CanSuggestRestart ? RestartStatus.Suggest : RestartStatus.Off;

    private bool ApplyRestart(bool enabled)
    {
        if (restartActive == enabled) return true;
        if (restart?.Set(enabled) != true) return false;
        restartActive = enabled;
        return true;
    }

    internal void RetryRestart()
    {
        if (exiting || choosingFile || restart == null || history.IsDemo) return;
        bool ok = ApplyRestart(preferences.OfferRestart);
        UpdateStatus();
        Notice(ok ? restartActive ? Words.RestartEnabled : Words.RestartDisabled : Words.RestartUpdateError);
    }

    private void ReviewRestart()
    {
        if (!CanSuggestRestart || choosingFile || exiting) return;
        Open();
        if (!inEditor && Page.Content is null or GuidePage or SettingsPage) SuggestRestart();
        else Notice(Words.FinishBeforeRestart);
    }

    internal async void SuggestRestart()
    {
        if (!CanSuggestRestart || exiting || choosingFile || !IsVisible || Page.Content is not (null or GuidePage or SettingsPage) ||
            TransferHost.Content != null || writing) return;
        pending?.Cancel();
        CancelSelection();
        ClearNotice();
        choosingFile = true;
        RestartChoice answer;
        try
        {
            var sheet = new RestartSheet();
            answer = await Present(Workspace, TransferHost, sheet, sheet.Completion);
        }
        finally { choosingFile = false; }
        if (exiting || !CanSuggestRestart) return;
        if (answer is RestartChoice.Later or RestartChoice.Cancel)
        {
            restartSuggestion = false;
            UpdateStatus();
            return;
        }

        var next = preferences.Clone();
        if (answer == RestartChoice.Never) next.SkipRestartSuggestions = true;
        else next.OfferRestart = true;
        if (await SavePreferences(next))
        {
            restartSuggestion = false;
            Notice(answer == RestartChoice.Never ? Words.SuggestionOff : Words.RestartEnabled);
        }
    }
}
