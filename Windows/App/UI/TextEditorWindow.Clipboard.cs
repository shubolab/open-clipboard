using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class TextEditorWindow
{
    private void WireClipboard()
    {
        DataObject.AddPastingHandler(Editor, (_, e) => e.CancelCommand());
        void Bind(RoutedCommand command, Action action, bool needsSelection = false)
        {
            Editor.CommandBindings.Add(new CommandBinding(command,
                (_, e) => { e.Handled = true; action(); },
                (_, e) => { e.CanExecute = !ClosedOrBusy && (!needsSelection || !Editor.Selection.IsEmpty); e.Handled = true; }));
        }
        Bind(ApplicationCommands.Paste, () => _ = Paste(false));
        Bind(ApplicationCommands.Copy, () => _ = Copy(false), true);
        Bind(ApplicationCommands.Cut, () => _ = Copy(true), true);
        // Override the built-in menu so its paste and paste-as-text commands
        // both use the restricted reader, including keyboard menu activation.
        var menu = new ContextMenu();
        Editor.ContextMenu = menu;
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            if (!Editor.Selection.IsEmpty)
            {
                Option(menu, Words.Cut, () => _ = Copy(true), "Ctrl+X");
                Option(menu, Words.Copy, () => _ = Copy(false), "Ctrl+C");
            }
            Option(menu, Words.Paste, () => _ = Paste(false), "Ctrl+V");
            if (rich) Option(menu, Words.PastePlain, () => _ = Paste(true), "Ctrl+Shift+V");
            Option(menu, book == null ? Words.SelectAll : Words.SelectSection, Editor.SelectAll, "Ctrl+A");
            menu.Items.Add(new Separator());
            Option(menu, Words.FindReplace, () => OpenFind(true), "Ctrl+H");
        };
        Editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            SetZoom(zoom + Math.Sign(e.Delta) * 25);
            e.Handled = true;
        };
    }

    internal async Task Copy(bool cut)
    {
        if (ClosedOrBusy || Editor.Selection.IsEmpty) return;
        int revision = Revision;
        var token = lifetime.Token;
        transferring = true;
        try
        {
            var content = Draft;
            var (start, length) = Layout.Selection(Editor);
            if (length == 0) return;
            var range = content.Slice(start, length, p => p.Start >= start && p.Start < start + length);
            await panel.CopyInline(range, token);
            if (!closed && revision == Revision && cut) Editor.Selection.Text = "";
        }
        catch (Exception error) { if (!closed) Notice(MainWindow.FailureMessage(error)); }
        finally { transferring = false; }
    }

    internal async Task Paste(bool plain)
    {
        if (ClosedOrBusy) return;
        int revision = Revision;
        uint sequence = SystemClipboard.Sequence;
        bool formatted = rich && !plain;
        transferring = true;
        var token = lifetime.Token;
        try
        {
            var value = await Task.Run(() => new InlinePreview(SystemClipboard.ReadInsertion(sequence, formatted, token), token));
            if (closed || revision != Revision || sequence != SystemClipboard.Sequence || formatted != (rich && !plain))
            {
                if (!closed) Notice(Words.PasteAgain);
                return;
            }
            Insert(value.Document.Value, pictures: value.Document.Count == 0 ? null : value);
            if (value.Document.OmittedImages) Notice(Words.PasteTextOnly);
        }
        catch (Exception error) { if (!closed) Notice(MainWindow.FailureMessage(error)); }
        finally { transferring = false; }
    }

    internal void Insert(StyledText fragment, bool focus = true, InlinePreview? pictures = null)
    {
        var content = pictures?.Document.Value ?? fragment.WindowsLines();
        var (start, length) = Layout.Selection(Editor);
        if (book != null && book.Length(Layout.Value.Text) - length + content.Text.Length > Core.Clip.MaxCapturedText)
            throw new InvalidDataException(Words.TextTooLong);
        if ((long)Layout.Value.Text.Length - length + content.Text.Length > Core.Clip.MaxText)
            throw new InvalidDataException(Words.TooLongAfterPaste);
        if (pictures != null)
        {
            var all = Layout.Draft.Images.Where(p => p.Start < start || p.Start >= start + length)
                .Concat(pictures.Document.Images).ToArray();
            if (!rich || all.Length > PictureDocument.MaxImages ||
                all.Sum(p => (long)p.Width * p.Height) > PictureDocument.MaxPixels ||
                all.Sum(p => (long)p.Png.Length) * 4 / 3 >= TextFormats.Limit)
                throw new InvalidDataException(Words.InlineLimit);
        }
        if (focus) Editor.Focus();
        restoring = true;
        int undo = completedUnits;
        try
        {
            using (Editor.DeclareChangeBlock())
            {
                Editor.Selection.Text = content.Text;
                layout = null;
                if (rich && (content.Styled || pictures != null) && content.Text.Length != 0)
                {
                    Layout.Range(start, content.Text.Length).ClearAllProperties();
                    var map = new RichFlow.Layout(Editor);
                    int index = start;
                    // Bind all ranges before the first formatting operation
                    // splits a run and changes the underlying symbol offsets.
                    var ranges = content.Pieces.Select(part =>
                    {
                        var range = map.Range(index, part.Text.Length);
                        index += part.Text.Length;
                        return (range, part.Style);
                    }).ToArray();
                    foreach (var (range, style) in ranges) Format(range, style);
                }
                if (pictures != null)
                {
                    var map = new RichFlow.Layout(Editor);
                    var symbols = pictures.Document.Images.Select(p => map.Symbol(start + p.Start)).ToArray();
                    for (int i = symbols.Length - 1; i >= 0; --i) pictures.Place(i, symbols[i]);
                }
                layout = null;
                if (pictures != null)
                {
                    var inserted = Layout.Draft.Images.Where(p => p.Start >= start && p.Start < start + content.Text.Length);
                    if (!inserted.Select(p => (p.Start - start, p.Png)).SequenceEqual(
                        pictures.Document.Images.Select(p => (p.Start, p.Png))) ||
                        Layout.Value.Text.Substring(start, content.Text.Length) != content.Text)
                        throw new InvalidDataException(Words.ImageSaveFailed);
                }
                Layout.Select(Editor, start + content.Text.Length, 0);
            }
        }
        catch when (pictures != null)
        {
            // Only undo the compound insertion, never a preceding edit if
            // validation failed before the first WPF change.
            if (completedUnits != undo && Editor.CanUndo) Editor.Undo();
            throw;
        }
        finally { restoring = false; layout = null; }
        UpdateStatus();
    }

    private static void Format(TextRange range, LetterStyle style)
    {
        if (style.Bold) range.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        if (style.Italic) range.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Italic);
        if (style.Underline || style.Strike)
            range.ApplyPropertyValue(Inline.TextDecorationsProperty, RichFlow.Decorations(style.Underline, style.Strike));
        if (style.HalfPoints > 0) range.ApplyPropertyValue(TextElement.FontSizeProperty, style.HalfPoints / 1.5);
        if (style.Face != TypefaceKind.Default)
            range.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(LetterStyle.DisplayFont(style.Face)));
        if (style.Ink != null || style.Paper != null)
            range.ApplyPropertyValue(TextElement.ForegroundProperty, EditorColors.Ink(style.Ink, style.Paper));
        if (style.Paper is int paper) range.ApplyPropertyValue(TextElement.BackgroundProperty, EditorColors.Paper(paper));
    }
}
