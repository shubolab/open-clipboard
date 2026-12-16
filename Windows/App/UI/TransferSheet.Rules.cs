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
        public string State => (rule.Enabled ? "启用" : "停用") + (rule.Name == "" ? "" : "   " + rule.Name);
        public string Condition => rule.Summary;
        public string Value => rule.Pattern;
        public string Accessible => State + "，" + Condition + "，" + Value;
    }

    private void ShowRuleOption(TransferRules option)
    {
        var review = option.Review;
        bool importing = review.Batch != null;
        bool possible = option.Commit != null;
        int count = review.Included.Length;
        int enabled = review.Included.Count(r => r.Enabled);
        RulesCard.Visibility = Visibility.Visible;
        IncludeRules.Content = (importing ? "导入" : "导出") + "排除规则";
        IncludeRules.IsEnabled = possible;
        InspectRules.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        InspectRules.Content = $"查看这 {count:N0} 条规则";
        string verb = importing ? "可新增" : "可导出";
        RuleCounts.Text = $"{verb} {count:N0} 条，启用 {enabled:N0} 条，停用 {count - enabled:N0} 条。";
        if (review.Duplicates + review.Skipped + review.Overflow > 0)
            RuleCounts.Text += $"\n重复 {review.Duplicates:N0} 条，不支持 {review.Skipped:N0} 条，超限 {review.Overflow:N0} 条。";
        RuleHelp.Text = !possible ? count != 0 ? "加上规则将超过 32 MiB。可以单独导出历史。" :
            importing ? "没有可新增的规则。保留本机条件和开关。" : "只有可对应的来源应用和兼容模式下的内容规则能一起导出。" :
            importing ? "保留本机同条件的开关。新规则从下次复制生效，请核对应用、路径和正则。" :
            "规则条件和应用标识会以明文写入 JSON。请先核对再勾选。";
        if (!possible && option.Required)
        {
            Apply.Visibility = Visibility.Collapsed;
            Cancel.Content = "关闭";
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
        Included.Text = selected ? $"含 {option.Review.Included.Length:N0} 条规则" :
            option.Required ? "请先勾选" : "不含规则";
    }

    private void ToggleRules(object sender, RoutedEventArgs e)
    {
        if (plan?.Rules is not { } option || running) return;
        bool expand = RuleList.Visibility != Visibility.Visible;
        var rules = option.Review.Included;
        RuleList.ItemsSource = expand ? rules.Select(r => new ReviewRow(r)).ToArray() : null;
        RuleList.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        InspectRules.Content = expand ? "收起规则" : $"查看这 {rules.Length:N0} 条规则";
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
