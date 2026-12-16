using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal sealed class TransferRules(PasteNow.RuleReview review, bool required,
    Func<CancellationToken, Task<string>>? commit, string? summary = null)
{
    internal PasteNow.RuleReview Review { get; } = review;
    internal bool Required { get; } = required;
    internal Func<CancellationToken, Task<string>>? Commit { get; } = commit;
    internal string? Summary { get; } = summary;
}

public partial class TransferSheet
{
    private sealed class ReviewRow(Exclusion rule)
    {
        public string State => (rule.Enabled ? Words.RuleOn : Words.RuleOff) + (rule.Name == "" ? "" : "   " + rule.Name);
        public string Condition => rule.Summary;
        public string Value => rule.Pattern;
        public string Accessible => string.Join(Words.Comma, State, Condition, Value);
    }

    private void ShowRuleOption(TransferRules option)
    {
        var review = option.Review;
        bool importing = review.Batch != null;
        bool possible = option.Commit != null;
        int count = review.Included.Length;
        int enabled = review.Included.Count(r => r.Enabled);
        RulesCard.Visibility = Visibility.Visible;
        IncludeRules.Content = importing ? Words.ImportExclusions : Words.ExportExclusions;
        IncludeRules.IsEnabled = possible;
        InspectRules.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        InspectRules.Content = string.Format(Words.ReviewCount, count);
        string verb = importing ? Words.CanAdd : Words.CanExport;
        RuleCounts.Text = string.Format(Words.RuleCounts, verb, count, enabled, count - enabled);
        if (review.Duplicates + review.Skipped + review.Overflow > 0)
            RuleCounts.Text += string.Format(Words.RuleSkipTotals, review.Duplicates, review.Skipped, review.Overflow);
        RuleHelp.Text = !possible ? count != 0 ? Words.RulesOverLimit :
            importing ? Words.NoNewRules : Words.CompatibleOnly :
            importing ? Words.KeepRules :
            Words.RulesPlaintext;
        if (!possible && option.Required)
        {
            Apply.Visibility = Visibility.Collapsed;
            Cancel.Content = Words.Close;
        }
        UpdateChoice();
    }

    private void ChoiceChanged(object sender, RoutedEventArgs e) => UpdateChoice();

    private void UpdateChoice()
    {
        if (plan?.Rules is not { } option || cancellation.IsCancellationRequested) return;
        bool selected = IncludeRules.IsChecked == true && option.Commit != null;
        Apply.IsEnabled = selected || !option.Required;
        Summary.Text = selected && option.Summary != null ? option.Summary : plan.Summary;
        Included.Visibility = option.Commit != null ? Visibility.Visible : Visibility.Collapsed;
        Included.Text = selected ? string.Format(Words.WithRules, option.Review.Included.Length) :
            option.Required ? Words.CheckFirst : Words.NoRulesIncluded;
    }

    private void ToggleRules(object sender, RoutedEventArgs e)
    {
        if (plan?.Rules is not { } option || running) return;
        bool expand = RuleList.Visibility != Visibility.Visible;
        var rules = option.Review.Included;
        RuleList.ItemsSource = expand ? rules.Select(r => new ReviewRow(r)).ToArray() : null;
        RuleList.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        InspectRules.Content = expand ? Words.CollapseRules : string.Format(Words.ReviewCount, rules.Length);
        if (expand) RuleList.BringIntoView();
    }

    private void HideRules()
    {
        RulesCard.Visibility = Visibility.Collapsed;
        Included.Visibility = Visibility.Collapsed;
        Review.ScrollToTop();
        RuleList.ItemsSource = null;
    }
}
