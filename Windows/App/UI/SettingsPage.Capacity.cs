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
        BudgetLabel.Text = prefs.HistoryMiB == 0 ? Words.PerType : $"{prefs.HistoryMiB} MiB";
        AutomationProperties.SetItemStatus(Budget, BudgetLabel.Text);
        UsageTotal.Text = string.Format(Words.UsedCapacity, DatabaseRow.Size(usage.Total), DatabaseRow.Size(budget));
        UsageRatio.Text = usage.Total == 0 ? "0%" : usage.Total < budget / 100 ? "<1%" :
            usage.Total < budget ? $"{Math.Floor(usage.Total * 100d / budget)}%" : Words.Full;
        UsageRatio.SetResourceReference(ForegroundProperty, usage.Total >= budget ? "Danger" : "Accent");
        UsageProtected.Text = string.Format(Words.ProtectedSpace, DatabaseRow.Size(usage.Protected));
        UsageOrdinary.Text = string.Format(Words.RecentSpace, DatabaseRow.Size(usage.Total - usage.Protected));
        ProtectedPortion.Width = new GridLength(usage.Protected, GridUnitType.Star);
        RegularPortion.Width = new GridLength(usage.Total - usage.Protected, GridUnitType.Star);
        FreePortion.Width = new GridLength(Math.Max(0, budget - usage.Total), GridUnitType.Star);
        TextUsage.Text = string.Format(Words.TextUsage, DatabaseRow.Size(usage.Text));
        MediaUsage.Text = string.Format(Words.MediaUsage, DatabaseRow.Size(usage.Images));
        SnapshotUsage.Text = string.Format(Words.SnapshotUsage, DatabaseRow.Size(usage.Snapshots));
        SnapshotUsage.Visibility = usage.Snapshots > 0 || prefs.FileImages ? Visibility.Visible : Visibility.Collapsed;
        Meter.ToolTip = Words.CapacityHelp;
    }

    private void ChooseLimit(object sender, RoutedEventArgs e) =>
        Choices<int?>(Limit, [100, 300, 500, 1000, 2000, 5000, 10000, null], n => n?.ToString() ?? Words.Custom, choice =>
        {
            if (choice == null) ShowCustom(false);
            else SetLimit(false, choice.Value);
        }).IsOpen = true;

    private void ChooseBudget(object sender, RoutedEventArgs e) =>
        Choices<int?>(Budget, [8, 16, 32, 64, 128, 0, null],
            n => n == null ? Words.Custom : n == 0 ? Words.PerType : n + " MiB", choice =>
        {
            if (choice == null) ShowCustom(true);
            else SetLimit(true, choice.Value);
        }).IsOpen = true;

    internal void ShowCustom(bool bytes)
    {
        customBytes = bytes;
        CustomAge.Visibility = Visibility.Collapsed;
        CustomLabel.Text = bytes ? Words.CustomStorage : Words.CustomCount;
        CustomUnit.Text = bytes ? "MiB" : Words.ClipsUnit;
        AutomationProperties.SetName(CustomValue, CustomLabel.Text);
        CustomHint.SetResourceReference(ForegroundProperty, "Muted");
        CustomHint.Text = bytes ? string.Format(Words.CapacityRange, Capacity.MaxMiB) : Words.HistoryRange;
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
            CustomHint.Text = customBytes ? string.Format(Words.CapacityRangeError, Capacity.MaxMiB) : Words.HistoryRangeError;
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
