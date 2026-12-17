using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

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

    internal void OpenFind(bool replace = false)
    {
        if (!ActiveText.IsVisible) return;
        string selection = HasManualSelection && PreviewSelection.Length <= FindBox.MaxLength
            ? FormattedView ? RichBody.Selection.Text : Body.SelectedText : "";
        string seed = selection.Length > 0 ? selection
            : firstFind && terms.Length == 1 ? terms[0] : FindBox.Text;
        if (!seed.Contains("\n") && !seed.Contains("\r")) FindBox.Text = seed;
        firstFind = false;
        FindBar.Visibility = Visibility.Visible;
        ReplaceBar.Visibility = Editing ? Visibility.Visible : Visibility.Collapsed;
        UpdateReplace();
        Matches.Visibility = Visibility.Collapsed;
        var field = replace && Editing && FindBox.Text.Length != 0 ? ReplaceBox : FindBox;
        field.Focus();
        field.SelectAll();
        if (FindBox.Text.Length != 0 && selection != FindBox.Text)
            FindLocal(false, true);
        else MarkMatches();
    }

    private void CloseFindClicked(object sender, RoutedEventArgs e) => CloseFind();

    private void CloseFind()
    {
        ++findVersion;
        FindBar.Visibility = ReplaceBar.Visibility = Visibility.Collapsed;
        Matches.Visibility = terms.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FindStatus.Text = "";
        ActiveText.Focus();
        MarkMatches();
    }

    internal bool HandleFindKey(KeyEventArgs e)
    {
        if (Picker != null)
        {
            Picker.HandleKey(e);
            return true;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (HandleWebKey(e, key, mods)) return true;
        if (!Editing && key == Key.K && mods == ModifierKeys.Alt && !FindBar.IsVisible)
        {
            if (!e.IsRepeat) ShareRequested?.Invoke();
            e.Handled = true;
            return true;
        }
        if (mods == ModifierKeys.None && Keyboard.FocusedElement is not System.Windows.Controls.TextBox &&
            Pdf?.Handle(key, e.IsRepeat, true) == true)
        { e.Handled = true; return true; }
        if (!Body.IsVisible && !FormattedView) return false;
        if (!FindBar.IsVisible && mods == ModifierKeys.None && key is Key.Up or Key.Down && Overview?.Links.IsKeyboardFocusWithin == true)
        {
            Flip(key == Key.Up ? -1 : 1);
            e.Handled = true;
            return true;
        }
        if (mods == ModifierKeys.None && Local != null &&
            (Local.Handle(key, e.IsRepeat) || !FindBar.IsVisible && Local.Pdf.Handle(key, e.IsRepeat, !Paged)))
        { e.Handled = true; return true; }
        if (key == Key.F && mods == ModifierKeys.Control) OpenFind();
        else if (Editing && key == Key.H && mods == ModifierKeys.Control) OpenFind(true);
        else if (!FindBar.IsVisible) return false;
        else if (key == Key.Escape) CloseFind();
        // Command shortcuts belong to the containing window. Keep ordinary
        // editing keys (including Ctrl+C and arrow keys) in the search field.
        else if (mods == ModifierKeys.Control && (key is Key.S or Key.W ||
            (Editing ? key == Key.Enter : key is Key.O or Key.E))) return false;
        else if (!Editing && mods == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.P or Key.C or Key.O)
            return false;
        else if (ReplaceBox.IsKeyboardFocusWithin && key == Key.Enter && mods == ModifierKeys.None)
        {
            if (!e.IsRepeat && Replace.IsEnabled) ReplaceOne();
        }
        else if (key == Key.F3 && mods is ModifierKeys.None or ModifierKeys.Shift ||
            key == Key.G && (mods == ModifierKeys.Control || mods == (ModifierKeys.Control | ModifierKeys.Shift)) ||
            FindBox.IsKeyboardFocusWithin && key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
            Jump((mods & ModifierKeys.Shift) != 0);
        else return FindBox.IsKeyboardFocusWithin || ReplaceBox.IsKeyboardFocusWithin;
        e.Handled = true;
        return true;
    }

    private void FindChanged(object sender, TextChangedEventArgs e)
    {
        FindHint.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Editing) UpdateReplace();
        if (FindBar.IsVisible) FindLocal(false, true);
    }

    private async void FindLocal(bool previous, bool restart)
    {
        int version = ++findVersion;
        string needle = FindBox.Text;
        if (restart)
        {
            SelectPreview(PreviewSelection.Start, 0);
            FindStatus.Text = "";
            MarkMatches();
        }
        if (needle.Length == 0) return;
        int start = restart ? 0 : SearchOrigin(previous);
        var text = Editing ? Body.Text : fullText;
        bool edit = Editing;
        (int, int) Find() => edit ? TextEdits.Find(text, needle, start, previous)
            : Results.Match(text, [needle], start, previous);
        (int Start, int Length) match;
        if (text.Length > TextSections.Size * 2)
        {
            var before = PreviewSelection;
            if (restart) await Task.Delay(70);
            if (version != findVersion || !FindBar.IsVisible) return;
            match = await Task.Run(Find);
            if (version != findVersion || !FindBar.IsVisible || PreviewSelection != before) return;
        }
        else match = Find();
        FindStatus.Text = match.Start < 0 ? Words.NoMatch : "";
        ShowHit(match);
    }

    private void ReplacementChanged(object sender, TextChangedEventArgs e)
    {
        ReplaceHint.Visibility = ReplaceBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateReplace();
    }

    private void UpdateReplace()
    {
        ReplaceAll.IsEnabled = Replace.IsEnabled = Editing && FindBox.Text.Length > 0 && FindBox.Text != ReplaceBox.Text;
    }

    private void ReplaceClicked(object sender, RoutedEventArgs e) => ReplaceOne();

    private void ReplaceOne()
    {
        if (!Editing || FindBox.Text.Length == 0) return;
        if (Body.SelectedText != FindBox.Text) { FindLocal(false, false); return; }
        if (Body.Text.Length - Body.SelectionLength + ReplaceBox.Text.Length > Core.Clip.MaxText)
        { FindStatus.Text = Words.OverLimit; return; }
        int end = Body.SelectionStart + ReplaceBox.Text.Length;
        Body.SelectedText = ReplaceBox.Text;
        Body.Select(end, 0);
        Body.Focus();
        FindLocal(false, false);
    }

    private void ReplaceAllClicked(object sender, RoutedEventArgs e)
    {
        if (!Editing) return;
        ++findVersion;
        var (result, count) = TextEdits.ReplaceAll(Body.Text, FindBox.Text, ReplaceBox.Text);
        if (count <= 0) { FindStatus.Text = count == 0 ? Words.NoMatch : Words.OverLimit; return; }
        int caret = Body.SelectionStart;
        Body.BeginChange();
        try
        {
            Body.SelectAll();
            Body.SelectedText = result;
            Body.Select(Math.Min(caret, result.Length), 0);
        }
        finally { Body.EndChange(); }
        Body.Focus();
        FindStatus.Text = string.Format(Words.Replaced, count);
    }
}
