using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        if (term.Length > 0 && !(term.Contains("\uFFFC") && Layout.Draft.Count > 0))
        {
            for (int cursor = 0; cursor < text.Length;)
            {
                int index = text.IndexOf(term, cursor, StringComparison.Ordinal);
                if (index < 0) break;
                if (++count > 10000 && book != null) break;
                cursor = index + term.Length;
            }
        }
        ReplaceOne.IsEnabled = ReplaceMany.IsEnabled = count > 0;
        MatchCount.Text = term == "" ? "" : count == 0 ? Words.NotFound :
            book != null && count > 10000 ? Words.ManyMatches : string.Format(Words.MatchesTotal, count);
    }

    internal void Find(bool previous, bool first = false)
    {
        if (!FindBar.IsVisible) { OpenFind(false); return; }
        try
        {
            string visible = Layout.Value.Text;
            string text = book?.Read(visible) ?? visible;
            CountMatches(text);
            if (Query.Text.Contains("\uFFFC") && Layout.Draft.Count > 0) return;
            var (start, length) = Layout.Selection(Editor);
            start += book?.Start ?? 0;
            var hit = TextEdits.Find(text, Query.Text, first ? 0 : previous ? start - 1 : start + length, previous);
            if (hit.Start >= 0)
            {
                int local = hit.Start - (book?.Start ?? 0);
                if (book != null && (local < 0 || local + hit.Length > visible.Length))
                {
                    book.Reveal(visible, hit.Start, hit.Length);
                    ShowSection(hit.Start, hit.Length);
                }
                else
                {
                    Layout.Select(Editor, local, hit.Length);
                    ScrollToSelection();
                }
            }
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }

    internal void Replace(bool all)
    {
        if (Query.Text == "" || Query.Text == Replacement.Text) return;
        try
        {
            if (Query.Text.Contains("\uFFFC") && Layout.Draft.Count > 0) return;
            if (!all)
            {
                if (Editor.Selection.Text != Query.Text) { Find(false); return; }
                int start = Layout.Selection(Editor).Start;
                var result = new StyledText.Builder();
                result.Add(Replacement.Text, Layout.Value.Slice(start, 1).Pieces[0].Style);
                Insert(result.Build(), focus: false);
                Find(false);
                return;
            }
            if (book != null)
            {
                string visible = Layout.Value.Text;
                string full = book.Read(visible);
                var (next, total) = TextEdits.ReplaceAll(full, Query.Text, Replacement.Text, Core.Clip.MaxCapturedText);
                if (total < 0) throw new InvalidDataException(Words.TextTooLong);
                if (total == 0) { MatchCount.Text = Words.NotFound; return; }
                int hit = full.IndexOf(Query.Text, StringComparison.Ordinal);
                book.Replace(visible, next, hit, Replacement.Text.Length);
                ShowSection(hit, Replacement.Text.Length);
                MatchCount.Text = string.Format(Words.Replaced, total);
                return;
            }
            var (updated, count) = ContentValue.ReplaceAll(Query.Text, Replacement.Text);
            if (count == 0) { MatchCount.Text = Words.NotFound; return; }
            var first = Layout.Value.Text.IndexOf(Query.Text, StringComparison.Ordinal);
            if (Layout.Draft.Count == 0)
            {
                Layout.Select(Editor, 0, Layout.Value.Text.Length);
                Insert(updated, focus: false);
            }
            else ReplaceAroundPictures();
            Layout.Select(Editor, first, Replacement.Text.Length);
            UpdateStatus();
            MatchCount.Text = string.Format(Words.Replaced, count);
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }

    // The full replacement has already passed the length and run budgets.
    // Change only text intervals with a hit, in reverse order so the old
    // offsets stay valid. Leave every image in place, in one undo unit.
    private void ReplaceAroundPictures()
    {
        var draft = Layout.Draft;
        int from = 0;
        var edits = new List<(int Start, int Length, StyledText Value)>();
        for (int i = 0; i <= draft.Count; ++i)
        {
            int end = i == draft.Count ? draft.Value.Text.Length : draft.Images[i].Start;
            if (end > from)
            {
                var part = draft.Value.Slice(from, end - from);
                var (text, count) = part.ReplaceAll(Query.Text, Replacement.Text);
                if (count > 0) edits.Add((from, end - from, text));
            }
            from = end + 1;
        }
        using (Editor.DeclareChangeBlock())
            for (int i = edits.Count - 1; i >= 0; --i)
            {
                var edit = edits[i];
                Layout.Select(Editor, edit.Start, edit.Length);
                Insert(edit.Value, focus: false);
            }
    }
}
