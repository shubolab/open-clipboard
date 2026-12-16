using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenClipboard.UI;

internal enum SettingsSection { General, Privacy, Data, About }

// Session-only. Returning from a subpage should not reset the section or
// scroll offset. Do not retain the controls after leaving settings.
internal sealed class SettingsPosition
{
    internal SettingsSection Current;
    internal readonly double[] Offsets = new double[4];
}

public partial class SettingsPage
{
    private readonly SettingsPosition position;
    private bool? wide;
    private readonly (string Short, string Full, string Icon)[] labels =
    [
        (Words.General, Words.General, "Settings"), (Words.PrivacyShort, Words.Privacy, "Shield"),
        (Words.Data, Words.DataManagement, "Database"), (Words.About, Words.About, "Help")
    ];

    private void InitializeNavigation(bool demo)
    {
        Logo.Source = Examples.Art("Brand");
        if (demo) PrivacyNote.Text = Words.DemoOnly;
        for (int i = 0; i < labels.Length; ++i)
        {
            var section = (SettingsSection)i;
            var (shortName, full, icon) = labels[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Symbol { Kind = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = shortName, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Style = (Style)FindResource("Flat"), Content = row, ToolTip = full + "  Ctrl+" + (i + 1)
            };
            button.ToolTipOpening += (_, e) => e.Handled = !button.IsMouseOver;
            AutomationProperties.SetAcceleratorKey(button, "Ctrl+" + (i + 1));
            AutomationProperties.SetName(button, full);
            AutomationProperties.SetAutomationId(button, "Section" + section);
            button.Click += (_, _) => SelectSection(section);
            Sections.Children.Add(button);
        }
        SizeChanged += (_, _) => ArrangeSectionButtons(ActualWidth >= 650);
        ArrangeSectionButtons(false);
        SelectSection(position.Current);
        Loaded += (_, _) =>
        {
            Sections.Children[(int)position.Current].Focus();
            Scroll.ScrollToVerticalOffset(position.Offsets[(int)position.Current]);
        };
    }

    private void ArrangeSectionButtons(bool sidebar)
    {
        if (wide == sidebar) return;
        wide = sidebar;
        Grid.SetRow(Navigation, sidebar ? 1 : 0);
        Grid.SetColumnSpan(Navigation, sidebar ? 1 : 2);
        Navigation.Width = sidebar ? 162 : double.NaN;
        Navigation.Margin = sidebar ? new Thickness(15, 0, 0, 8) : new Thickness(16, 0, 16, 12);
        Navigation.Padding = new Thickness(sidebar ? 7 : 4);
        Signature.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        Quit.Visibility = sidebar ? Visibility.Collapsed : Visibility.Visible;
        Sections.Columns = sidebar ? 1 : labels.Length;
        for (int i = 0; i < labels.Length; ++i)
        {
            var button = (Button)Sections.Children[i];
            button.Padding = sidebar ? new Thickness(11, 0, 11, 0) : new Thickness(1, 0, 1, 0);
            button.Height = sidebar ? 38 : 32;
            button.Margin = sidebar ? new Thickness(0, 1, 0, 1) : new Thickness();
            button.HorizontalContentAlignment = sidebar ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            var row = (StackPanel)button.Content;
            ((TextBlock)row.Children[1]).Text = sidebar ? labels[i].Full : labels[i].Short;
        }
    }

    internal void Remember() => position.Offsets[(int)position.Current] = Scroll.VerticalOffset;

    internal void SelectSection(SettingsSection section)
    {
        if (IsLoaded) Remember();
        position.Current = section;
        StackPanel[] pages = [General, Privacy, Data, About];
        for (int i = 0; i < pages.Length; ++i)
        {
            bool active = i == (int)section;
            var button = (Button)Sections.Children[i];
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
            if (active) button.SetResourceReference(BackgroundProperty, "AccentSoft");
            else button.ClearValue(BackgroundProperty);
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? Words.Selected : "");
            pages[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        if (IsLoaded)
        {
            Sections.Children[(int)section].Focus();
            Scroll.ScrollToVerticalOffset(position.Offsets[(int)section]);
        }
    }

    internal bool HandleKey(Key key, ModifierKeys mods)
    {
        if (HandleCustomInput(key, mods)) return true;
        bool ctrl = mods == ModifierKeys.Control;
        if (!CustomValue.IsKeyboardFocused && !Days.IsKeyboardFocused)
        {
            if (ctrl && key == Key.Home) { Scroll.ScrollToTop(); return true; }
            if (ctrl && key == Key.End) { Scroll.ScrollToBottom(); return true; }
            if (mods == ModifierKeys.None && key == Key.PageUp) { Scroll.PageUp(); return true; }
            if (mods == ModifierKeys.None && key == Key.PageDown) { Scroll.PageDown(); return true; }
        }
        int index = (int)position.Current;
        if (key == Key.Tab && (ctrl || mods == (ModifierKeys.Control | ModifierKeys.Shift)))
            index += ctrl ? 1 : -1;
        else if (ctrl && key is >= Key.D1 and <= Key.D4) index = key - Key.D1;
        else if (Sections.IsKeyboardFocusWithin && mods == ModifierKeys.None && key is Key.Home or Key.End)
            index = key == Key.Home ? 0 : labels.Length - 1;
        else if (Sections.IsKeyboardFocusWithin && mods == ModifierKeys.None &&
            (wide == true ? key is Key.Up or Key.Down : key is Key.Left or Key.Right))
            index += key is Key.Up or Key.Left ? -1 : 1;
        else return false;
        SelectSection((SettingsSection)((index + labels.Length) % labels.Length));
        return true;
    }
}
