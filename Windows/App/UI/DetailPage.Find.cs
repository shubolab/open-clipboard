using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private int findVersion;
    private bool firstFind = true;

    private void FindClicked(object sender, RoutedEventArgs e)
    {
        if (FindBar.IsVisible) CloseFind();
        else OpenFind();
    }

    internal void OpenFind()
    {
        if (Editing || !Body.IsVisible) return;
        string seed = HasManualSelection && Body.SelectionLength <= FindBox.MaxLength ? Body.SelectedText
            : firstFind && terms.Length == 1 ? terms[0] : FindBox.Text;
        if (!seed.Contains("\n") && !seed.Contains("\r")) FindBox.Text = seed;
        firstFind = false;
        FindBar.Visibility = Visibility.Visible;
        Matches.Visibility = Visibility.Collapsed;
        FindBox.Focus();
        FindBox.SelectAll();
        if (FindBox.Text.Length != 0 && !(HasManualSelection && Body.SelectedText == FindBox.Text))
            FindLocal(false, true);
    }

    private void CloseFindClicked(object sender, RoutedEventArgs e) => CloseFind();

    private void CloseFind()
    {
        ++findVersion;
        FindBar.Visibility = Visibility.Collapsed;
        Matches.Visibility = terms.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FindStatus.Text = "";
        Body.Focus();
    }

    internal bool HandleFindKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (Editing || !Body.IsVisible) return false;
        if (key == Key.F && mods == ModifierKeys.Control) OpenFind();
        else if (!FindBar.IsVisible) return false;
        else if (key == Key.Escape) CloseFind();
        else if (key == Key.F3 && mods is ModifierKeys.None or ModifierKeys.Shift ||
            key == Key.G && (mods == ModifierKeys.Control || mods == (ModifierKeys.Control | ModifierKeys.Shift)) ||
            FindBox.IsKeyboardFocusWithin && key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
            Jump((mods & ModifierKeys.Shift) != 0);
        else return FindBox.IsKeyboardFocusWithin; // Let the text box handle selection, copy, spaces and arrows.
        e.Handled = true;
        return true;
    }

    private void FindChanged(object sender, TextChangedEventArgs e)
    {
        FindHint.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (FindBar.IsVisible) FindLocal(false, true);
    }

    private async void FindLocal(bool previous, bool restart)
    {
        int version = ++findVersion;
        string needle = FindBox.Text;
        if (restart)
        {
            Body.Select(Body.SelectionStart, 0);
            FindStatus.Text = "";
        }
        if (needle.Length == 0) return;
        int start = restart ? 0 : sections.Start(current) +
            (previous ? Body.SelectionStart - 1 : Body.SelectionStart + Body.SelectionLength);
        var text = fullText;
        (int Start, int Length) match;
        if (text.Length > TextSections.Size * 2)
        {
            if (restart) await Task.Delay(70);
            if (version != findVersion || !FindBar.IsVisible) return;
            match = await Task.Run(() => Results.Match(text, [needle], start, previous));
            if (version != findVersion || !FindBar.IsVisible) return;
        }
        else match = Results.Match(text, [needle], start, previous);
        FindStatus.Text = match.Start < 0 ? "无匹配" : "";
        ShowHit(match);
    }
}
