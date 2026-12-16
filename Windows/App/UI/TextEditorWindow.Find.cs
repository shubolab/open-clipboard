using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class TextEditorWindow
{
    internal void OpenFind(bool replace)
    {
        string selection = Editor.Selection.Text;
        FindBar.Visibility = Visibility.Visible;
        ReplaceBar.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        if (selection.Length > 0 && selection.Length <= Query.MaxLength && selection.IndexOfAny(['\r', '\n']) < 0)
            Query.Text = selection;
        var target = replace && Query.Text.Length > 0 ? Replacement : Query;
        target.Focus();
        target.SelectAll();
        UpdateStatus();
    }

    private void ToggleReplace(object sender, RoutedEventArgs e) => OpenFind(!ReplaceBar.IsVisible);
    private void FindClicked(object sender, RoutedEventArgs e)
    {
        if (FindBar.IsVisible) EndFind(sender, e);
        else OpenFind(false);
    }
    private void EndFind(object sender, RoutedEventArgs e)
    {
        FindBar.Visibility = Visibility.Collapsed;
        Editor.Focus();
    }

    private void Next(object sender, RoutedEventArgs e) => Find(false);
    private void Previous(object sender, RoutedEventArgs e) => Find(true);
    private void ReplaceClicked(object sender, RoutedEventArgs e) => Replace(false);
    private void ReplaceAllClicked(object sender, RoutedEventArgs e) => Replace(true);

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        QueryHint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!FindBar.IsVisible) return;
        Find(false, true);
    }

    private void ReplacementChanged(object sender, TextChangedEventArgs e) =>
        ReplacementHint.Visibility = Replacement.Text == "" ? Visibility.Visible : Visibility.Collapsed;

    private void CountMatches(string text)
    {
        string term = Query.Text;
        int count = 0;
        if (term.Length > 0)
        {
            for (int cursor = 0; cursor < text.Length;)
            {
                int index = text.IndexOf(term, cursor, StringComparison.Ordinal);
                if (index < 0) break;
                count++;
                cursor = index + term.Length;
            }
        }
        ReplaceOne.IsEnabled = ReplaceMany.IsEnabled = count > 0;
        MatchCount.Text = term == "" ? "" : count == 0 ? Words.NotFound : string.Format(Words.MatchesTotal, count);
    }

    internal void Find(bool previous, bool first = false)
    {
        if (!FindBar.IsVisible) { OpenFind(false); return; }
        try
        {
            string text = Layout.Value.Text;
            CountMatches(text);
            var (start, length) = RichFlow.Selection(Editor, text.Length);
            var hit = TextEdits.Find(text, Query.Text, first ? 0 : previous ? start - 1 : start + length, previous);
            if (hit.Start >= 0)
            {
                Layout.Select(Editor, hit.Start, hit.Length);
                Editor.UpdateLayout();
                var location = Editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
                if (!location.IsEmpty && (location.Top < 0 || location.Bottom > Editor.ViewportHeight))
                    Editor.ScrollToVerticalOffset(Math.Max(0, Editor.VerticalOffset + location.Top - 28));
            }
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }

    internal void Replace(bool all)
    {
        if (Query.Text == "" || Query.Text == Replacement.Text) return;
        try
        {
            if (!all)
            {
                if (Editor.Selection.Text != Query.Text) { Find(false); return; }
                int start = RichFlow.Selection(Editor, Layout.Value.Text.Length).Start;
                var result = new StyledText.Builder();
                result.Add(Replacement.Text, Layout.Value.Slice(start, 1).Pieces[0].Style);
                Insert(result.Build(), focus: false);
                Find(false);
                return;
            }
            var (updated, count) = ContentValue.ReplaceAll(Query.Text, Replacement.Text);
            if (count == 0) { MatchCount.Text = Words.NotFound; return; }
            var first = Layout.Value.Text.IndexOf(Query.Text, StringComparison.Ordinal);
            Layout.Select(Editor, 0, Layout.Value.Text.Length);
            Insert(updated, focus: false);
            Layout.Select(Editor, first, Replacement.Text.Length);
            UpdateStatus();
            MatchCount.Text = string.Format(Words.Replaced, count);
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }
}
