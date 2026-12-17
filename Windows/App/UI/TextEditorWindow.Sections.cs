using System;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class TextEditorWindow
{
    private readonly LongDraft? book;
    private bool loadingSection;
    internal (int Start, int Length) ResumeAt { get; set; }

    private void MoveSection(object sender, RoutedEventArgs e)
    {
        if (book == null) return;
        ChangeSection(sender == StartSection ? 0 : sender == EndSection ? int.MaxValue :
            book.Page + (sender == PrevSection ? -1 : 1), sender == EndSection);
    }

    private void ChangeSection(int target, bool end)
    {
        if (book == null || ClosedOrBusy || Customizing) return;
        try
        {
            book.Move(Layout.Value.Text, target);
            ShowSection(end ? book.Text.Length : book.Start, 0);
            Editor.Focus();
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }

    private void ShowSection(int at, int length)
    {
        if (book == null) return;
        refresh.Stop();
        loadingSection = true;
        try
        {
            ++Revision;
            Editor.IsUndoEnabled = false;
            RichFlow.Show(Editor, StyledText.Plain(book.Visible));
            Editor.Document.FontSize = Editor.FontSize;
            layout = null;
            undoModes.Clear();
            redoModes.Clear();
            Sections.Visibility = Visibility.Visible;
            StartSection.IsEnabled = PrevSection.IsEnabled = book.Page > 0;
            EndSection.IsEnabled = NextSection.IsEnabled = book.Page + 1 < book.Count;
            PartNumber.Text = string.Format(Words.SectionPosition, book.Page + 1, book.Count);
            Layout.Select(Editor, at - book.Start, length);
            Editor.ScrollToHome();
        }
        finally { Editor.IsUndoEnabled = true; loadingSection = false; }
        UpdateStatus();
        ScrollToSelection();
    }

    private void ScrollToSelection()
    {
        Editor.UpdateLayout();
        var location = Editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
        if (!location.IsEmpty && (location.Top < 0 || location.Bottom > Editor.ViewportHeight))
            Editor.ScrollToVerticalOffset(Math.Max(0, Editor.VerticalOffset + location.Top - 28));
    }

    private void UndoEdit(bool redo)
    {
        Editor.Focus();
        if (redo ? Editor.CanRedo : Editor.CanUndo)
        {
            if (redo) Editor.Redo(); else Editor.Undo();
            return;
        }
        if (book == null || ClosedOrBusy || !(redo ? book.CanRedo : book.CanUndo)) return;
        // Never replace pending input if a control cleared its own undo stack.
        try
        {
            if (Layout.Value.Text != book.Visible) return;
            ShowSection(book.Replay(redo), 0);
        }
        catch (InvalidDataException error) { Notice(error.Message); }
    }
}
