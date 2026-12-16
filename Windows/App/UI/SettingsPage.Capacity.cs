using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class SettingsPage
{
    private bool customBytes;

    internal void ShowUsage(Capacity usage)
    {
        long budget = prefs.HistoryBytes;
        BudgetLabel.Text = prefs.HistoryMiB == 0 ? "按类型限制" : $"{prefs.HistoryMiB} MiB";
        AutomationProperties.SetItemStatus(Budget, BudgetLabel.Text);
        UsageTotal.Text = $"已用 {DatabaseRow.Size(usage.Total)} / {DatabaseRow.Size(budget)}";
        UsageRatio.Text = usage.Total == 0 ? "0%" : usage.Total < budget / 100 ? "<1%" :
            usage.Total < budget ? $"{Math.Floor(usage.Total * 100d / budget)}%" : "已满";
        UsageRatio.SetResourceReference(ForegroundProperty, usage.Total >= budget ? "Danger" : "Accent");
        UsageProtected.Text = $"置顶和分组 {DatabaseRow.Size(usage.Protected)}";
        UsageOrdinary.Text = $"普通 {DatabaseRow.Size(usage.Total - usage.Protected)}";
        ProtectedPortion.Width = new GridLength(usage.Protected, GridUnitType.Star);
        RegularPortion.Width = new GridLength(usage.Total - usage.Protected, GridUnitType.Star);
        FreePortion.Width = new GridLength(Math.Max(0, budget - usage.Total), GridUnitType.Star);
        UsageHint.Text = $"文字与路径 {DatabaseRow.Size(usage.Text)} / 24 MiB　图片与 PDF {DatabaseRow.Size(usage.Images)} / 128 MiB" +
            (usage.Snapshots > 0 || prefs.FileImages ? $"\n文件快照另计 {DatabaseRow.Size(usage.Snapshots)} / 64 MiB" : "");
        Meter.ToolTip = "置顶和普通分组中的记录不会自动删除，仍占用容量。每种类型还有单独的上限。";
    }

    private const string Custom = "自定义…", ByType = "按类型限制";
    private void ChooseLimit(object sender, RoutedEventArgs e) =>
        Choose(Limit, ["100", "300", "500", "1000", "2000", "5000", "10000", Custom], choice =>
        {
            if (choice == Custom) ShowCustom(false);
            else SetLimit(false, int.Parse(choice));
        });

    private void ChooseBudget(object sender, RoutedEventArgs e) =>
        Choose(Budget, ["8 MiB", "16 MiB", "32 MiB", "64 MiB", "128 MiB", ByType, Custom], choice =>
        {
            if (choice == Custom) ShowCustom(true);
            else SetLimit(true, choice == ByType ? 0 : int.Parse(choice.Split(' ')[0]));
        });

    internal void ShowCustom(bool bytes)
    {
        customBytes = bytes;
        CustomAge.Visibility = Visibility.Collapsed;
        CustomLabel.Text = bytes ? "自定义容量" : "自定义条数";
        CustomUnit.Text = bytes ? "MiB" : "条";
        AutomationProperties.SetName(CustomValue, CustomLabel.Text);
        CustomHint.SetResourceReference(ForegroundProperty, "Muted");
        CustomHint.Text = bytes ? $"0 到 {Capacity.MaxMiB}，填 0 时只按各类型的容量上限清理。" : "可设置 1 到 10,000 条普通记录。";
        CustomValue.Text = (bytes ? prefs.HistoryMiB : prefs.Limit).ToString();
        CustomLimit.Visibility = Visibility.Visible;
        CustomValue.Focus();
        CustomValue.SelectAll();
        CustomLimit.BringIntoView();
    }

    private void ApplyCustomLimit(object sender, RoutedEventArgs e) => ApplyCustomLimit();

    private void ApplyCustomLimit()
    {
        if (!int.TryParse(CustomValue.Text, out int amount) ||
            (customBytes ? amount is < 0 or > Capacity.MaxMiB : amount is < 1 or > 10000))
        {
            CustomHint.SetResourceReference(ForegroundProperty, "Danger");
            CustomHint.Text = customBytes ? $"请输入 0 到 {Capacity.MaxMiB} 之间的整数。" : "请输入 1 到 10,000 之间的整数。";
            CustomValue.Focus();
            CustomValue.SelectAll();
            return;
        }
        SetLimit(customBytes, amount);
    }

    private void SetLimit(bool bytes, int value)
    {
        CustomLimit.Visibility = Visibility.Collapsed;
        (bytes ? Budget : Limit).Focus();
        if (bytes) Change(p => p.HistoryMiB = value);
        else Change(p => p.Limit = value);
    }

    private bool HandleCustomInput(Key key, ModifierKeys mods)
    {
        if (mods != ModifierKeys.None || key is not (Key.Enter or Key.Escape)) return false;
        if (CustomValue.IsKeyboardFocused)
        {
            if (key == Key.Enter) ApplyCustomLimit();
            else
            {
                CustomLimit.Visibility = Visibility.Collapsed;
                (customBytes ? Budget : Limit).Focus();
            }
            return true;
        }
        if (!Days.IsKeyboardFocused) return false;
        if (key == Key.Enter) ApplyAge(Days, new RoutedEventArgs());
        else
        {
            CustomAge.Visibility = Visibility.Collapsed;
            Age.Focus();
        }
        return true;
    }
}
