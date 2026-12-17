using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class TextEditorWindow : Window
{
    private readonly MainWindow panel;
    private readonly Clip? source;
    private readonly string? destination;
    private readonly InlineDocument initial;
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(155) };
    private readonly CancellationTokenSource lifetime = new();
    private TaskCompletionSource<bool>? closing;
    private RichFlow.Layout? layout;
    private bool rich, closed, approved, changed, restoring, transferring, clearing;
    // Mirror only mode switches, never duplicate the editor's text/undo data.
    private readonly List<bool> undoModes = [], redoModes = [];
    private int completedUnits;
    private int zoom = 100, plainSize = 12;
    internal bool Saving { get; private set; }
    internal bool Rich => rich;
    internal bool CanInsert => !closed && !Customizing && !Saving && !transferring && IsVisible && Workspace.IsEnabled &&
        !Query.IsKeyboardFocusWithin && !Replacement.IsKeyboardFocusWithin;
    internal int Revision { get; private set; }
    internal long? ItemId => source?.Id;
    internal RichFlow.Layout Layout => layout ??= new RichFlow.Layout(Editor);
    internal StyledText ContentValue => rich ? Layout.Value : StyledText.Plain(Layout.Value.Text);
    internal InlineDocument Draft => rich ? Layout.Draft : new InlineDocument(ContentValue, []);
    internal bool Dirty => book?.Dirty(Layout.Value.Text) ??
        (changed && (!Draft.SameAs(initial) || !rich && source?.HasFormatting == true));
    private bool ClosedOrBusy => closed || Saving || transferring || !Workspace.IsEnabled;

    internal TextEditorWindow(MainWindow panel, Clip? source, StyledText content, bool useStyles,
        ClipGroup? group, bool demo, InlinePreview? pictures = null)
    {
        this.panel = panel;
        this.source = source;
        destination = group?.CanAdd == true ? group.Key : null;
        if (source?.LongText == true) book = new LongDraft(content.Text);
        rich = book == null && (useStyles || source?.HasFormatting == true);
        InitializeComponent();
        InitializeToolbar();
        Heading.Text = source == null ? Words.NewText : Words.EditText;
        Title = Heading.Text + (source == null ? "" : " #" + source.Id) + " · Open Clipboard";
        Subtitle.Text = (demo ? Words.SamplePrefix : "") + (source != null
            ? "#" + source.Id + "  ·  " + (source.Title.Length != 0 ? source.Title : Row.DisplaySource(source.Source))
            : Words.SaveToPrefix + (group?.CanAdd == true ? group.Label : Words.All));
        Subtitle.ToolTip = Subtitle.Text;
        initial = pictures?.Document.Symbols() ??
            new InlineDocument(book == null ? content.WindowsLines() : StyledText.Plain(book.Visible), []);
        RichFlow.Show(Editor, initial.Value, pictures);
        Editor.CaretPosition = Editor.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        Editor.TextChanged += Edited;
        Editor.SelectionChanged += (_, _) =>
        {
            ++Revision;
            if (!restoring) UpdateTools();
        };
        WireClipboard();
        SizeChanged += (_, _) => Family.MaxWidth = ActualWidth < 630 ? 82 : 90;
        StateChanged += (_, _) => SizeIcon.Kind = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            closed = true;
            refresh.Stop();
            lifetime.Cancel();
            lifetime.Dispose();
            closing?.TrySetResult(true);
        };
        refresh.Tick += (_, _) => UpdateStatus();
        Loaded += (_, _) =>
        {
            Editor.Focus();
            Editor.ScrollToHome();
            if (book != null)
            {
                var (start, length) = ResumeAt;
                book.Locate(start, length);
                ShowSection(start, length);
            }
            if (pictures?.Document.OmittedImages == true) Notice(Words.UnsupportedPictures);
            else if (source?.HasFormatting == true && !initial.Value.Styled && initial.Count == 0)
                Notice(Words.UnsupportedStyles);
        };
        SetMode(rich);
        UpdateStatus();
        SetZoom(100);
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        layout = null;
        ++Revision;
        if (loadingSection) return;
        changed = true;
        if (Message.IsVisible) Message.Visibility = Visibility.Collapsed;
        if (e.UndoAction is UndoAction.Undo or UndoAction.Redo) InlinePreview.RestoreViews(Editor);
        TrackMode(e.UndoAction);
        Modified.Visibility = Visibility.Visible;
        refresh.Stop();
        refresh.Start();
        UpdateTools();
    }

    private void TrackMode(UndoAction action)
    {
        static bool Pop(List<bool> stack)
        {
            if (stack.Count == 0) return false;
            bool last = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            return last;
        }
        switch (action)
        {
            case UndoAction.Create:
                book?.DiscardRedo();
                ++completedUnits;
                if (undoModes.Count >= Editor.UndoLimit) undoModes.RemoveAt(0);
                undoModes.Add(clearing);
                redoModes.Clear();
                break;
            case UndoAction.Undo:
                bool conversion = Pop(undoModes);
                redoModes.Add(conversion);
                if (conversion) ShowMode(true);
                break;
            case UndoAction.Redo:
                bool redo = Pop(redoModes);
                undoModes.Add(redo);
                // WPF has already cleared the formatting. Replaying the
                // clear command here would introduce another undo unit.
                if (redo) ShowMode(false);
                break;
            case UndoAction.Clear:
                undoModes.Clear();
                redoModes.Clear();
                break;
        }
    }

    private void UpdateStatus()
    {
        refresh.Stop();
        if (closed) return;
        try
        {
            var text = Layout.Value.Text;
            bool dirty = Dirty;
            Modified.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
            Hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            int count = Layout.Draft.Count;
            Status.Text = (rich ? Words.RichText : Words.PlainTextLabel) + "   ·   " +
                Words.CharacterCount(book?.Length(text) ?? text.Length - count) +
                (count > 0 ? "   ·   " + Words.CountPictures(count) : "") + (dirty ? Words.Unsaved : Words.EditorSaveKey);
            Status.ToolTip = Status.Text;
            Commit.IsEnabled = book != null ? book.Length(text) > 0 : !string.IsNullOrWhiteSpace(text);
            if (book != null && book.Length(text) > Core.Clip.MaxCapturedText)
                throw new InvalidDataException(Words.TextTooLong);
            if (FindBar.IsVisible) CountMatches(book?.Read(text) ?? text);
        }
        catch (InvalidDataException error) { Notice(error.Message); Commit.IsEnabled = false; }
        UpdateTools();
    }

    private void Notice(string text, bool offerCopy = false)
    {
        Feedback.Text = text;
        SaveCopy.Visibility = offerCopy && source != null ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    internal void SetMode(bool value)
    {
        if (book != null && value) { Notice(Words.SectionHelp); return; }
        if (rich && !value)
        {
            // One native undo unit restores the styling and the selection.
            clearing = true;
            try
            {
                using (Editor.DeclareChangeBlock())
                {
                    var spans = Layout.Draft.Images.Select(p => Layout.Range(p.Start, 1)).ToArray();
                    for (int i = spans.Length - 1; i >= 0; --i) spans[i].Text = "";
                    new TextRange(Editor.Document.ContentStart, Editor.Document.ContentEnd).ClearAllProperties();
                }
            }
            finally { clearing = false; }
            if (source?.HasFormatting == true) changed = true;
        }
        ShowMode(value);
    }

    private void ShowMode(bool value)
    {
        rich = value;
        Editor.FontSize = (rich ? 12 : plainSize) * 4.0 / 3;
        Editor.Document.FontSize = Editor.FontSize;
        Mode.Content = rich ? Words.UsePlain : Words.UseStyled;
        Mode.ToolTip = rich ? Words.RemoveStyles : Words.AllowStyles;
        Tools.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
        PlainTools.Visibility = rich ? Visibility.Collapsed : Visibility.Visible;
        ArrangeTools();
        layout = null;
        UpdateStatus();
    }

    private void ChangeMode(object sender, RoutedEventArgs e) { Editor.Focus(); SetMode(!rich); }
    private void SaveClicked(object sender, RoutedEventArgs e) => _ = Save();
    private void SaveCopyClicked(object sender, RoutedEventArgs e) => _ = Save(true);

    internal async Task<bool> Save(bool copy = false)
    {
        if (closed || Saving || transferring) return false;
        if (Customizing) Palette.Finish(true);
        Prompt.Visibility = Visibility.Collapsed;
        bool saved = false;
        try
        {
            if (!copy && source != null && !Dirty) { saved = true; return true; }
            var draft = book == null ? Draft : new InlineDocument(StyledText.Plain(book.Read(Layout.Value.Text)), []);
            if (string.IsNullOrWhiteSpace(draft.Value.Text)) throw new InvalidDataException(Words.NeedContent);
            Saving = true;
            Workspace.IsEnabled = false;
            Status.Text = Words.Saving;
            int? caret = !copy && book != null ? book.Start + Layout.Selection(Editor).Start : null;
            await panel.SaveDraft(copy ? null : source, draft, copy ? null : destination, caret);
            saved = true;
            return true;
        }
        catch (Exception error)
        {
            Notice(MainWindow.FailureMessage(error), true);
            return false;
        }
        finally
        {
            Saving = false;
            if (saved) Finish();
            else
            {
                Resume();
                UpdateStatus();
            }
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (approved || Dispatcher.HasShutdownStarted) return;
        if (Customizing) Palette.Finish(false);
        if (!Saving && !transferring)
        {
            try { if (!Dirty) return; }
            catch (InvalidDataException) { }
        }
        e.Cancel = true;
        if (Saving || transferring) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Workspace.IsEnabled = false;
        Prompt.Visibility = Visibility.Visible;
        Stay.Focus();
    }

    // An app exit visits each open draft, including saves already in flight.
    // Completing a save closes this window. Cancel or failure aborts the exit.
    internal Task<bool> RequestClose()
    {
        if (closed) return Task.FromResult(true);
        if (transferring) { Activate(); return Task.FromResult(false); }
        if (closing != null) return closing.Task;
        var request = closing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Close();
        return request.Task;
    }

    private void Resume()
    {
        Prompt.Visibility = Visibility.Collapsed;
        Workspace.IsEnabled = true;
        Editor.Focus();
        closing?.TrySetResult(false);
        closing = null;
    }

    private void Finish()
    {
        approved = true;
        Close();
    }

    private void StayClicked(object sender, RoutedEventArgs e) => Resume();
    private void DiscardClicked(object sender, RoutedEventArgs e) => Finish();
    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClicked(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();
    private void UndoClicked(object sender, RoutedEventArgs e) => UndoEdit(false);
    private void RedoClicked(object sender, RoutedEventArgs e) => UndoEdit(true);

    private void SetZoom(int percent)
    {
        zoom = Math.Max(25, Math.Min(400, percent));
        Scale.Content = zoom + "%";
        Editor.LayoutTransform = new ScaleTransform(zoom / 100.0, zoom / 100.0);
    }

    private void ZoomOut(object sender, RoutedEventArgs e) => SetZoom(zoom - 25);
    private void ZoomIn(object sender, RoutedEventArgs e) => SetZoom(zoom + 25);
    private void ResetZoom(object sender, RoutedEventArgs e)
    {
        SetZoom(100);
        plainSize = 12;
        if (!rich) Editor.Document.FontSize = Editor.FontSize = 16;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control, shift = mods == ModifierKeys.Shift;
        bool both = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        if (Prompt.IsVisible)
        {
            if (key == Key.Escape) { Resume(); e.Handled = true; }
            else if (key == Key.S && ctrl) { if (!e.IsRepeat) _ = Save(); e.Handled = true; }
            return;
        }
        if (Saving) { e.Handled = true; return; }
        if (both && key == Key.T)
        {
            if (!e.IsRepeat) { if (Customizing) Palette.Finish(true); else Customize(); }
            e.Handled = true;
            return;
        }
        if (Customizing)
        {
            if (key == Key.Escape) { Palette.Finish(false); e.Handled = true; }
            else if (key == Key.S && (ctrl || both)) { if (!e.IsRepeat) _ = Save(both); e.Handled = true; }
            return;
        }
        if (ctrl && key is Key.S or Key.Enter || both && key == Key.S)
        { if (!e.IsRepeat) _ = Save(both); }
        else if (key == Key.Escape && FindBar.IsVisible) EndFind(this, e);
        else if (key == Key.Escape || key == Key.W && ctrl) { if (!e.IsRepeat) Close(); }
        else if (ctrl && key is Key.F or Key.H) OpenFind(key == Key.H);
        else if (ctrl && key == Key.N) { if (!e.IsRepeat) panel.EditText(null, this); }
        else if ((key == Key.F3 && (mods == ModifierKeys.None || shift)) || (ctrl || both) && key == Key.G ||
                 key == Key.Enter && Query.IsKeyboardFocusWithin && (mods == ModifierKeys.None || shift)) Find(shift || both);
        else if (key == Key.Enter && Replacement.IsKeyboardFocusWithin) Replace(false);
        else if (Query.IsKeyboardFocusWithin || Replacement.IsKeyboardFocusWithin) return;
        else if (book != null && ctrl && key is Key.PageUp or Key.PageDown or Key.Home or Key.End)
            ChangeSection(key == Key.Home ? 0 : key == Key.End ? int.MaxValue :
                book.Page + (key == Key.PageUp ? -1 : 1), key == Key.End);
        else if (ctrl && key is Key.D0 or Key.NumPad0) ResetZoom(this, e);
        else if ((ctrl || both) && key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
            ChangeSize(key is Key.OemPlus or Key.Add ? 1 : -1);
        else if (ctrl && key is Key.B or Key.I or Key.U)
        {
            if (book != null) Notice(Words.SectionHelp);
            else if (!e.IsRepeat)
            {
                if (!rich) SetMode(true);
                Toggle(key == Key.B ? "bold" : key == Key.I ? "italic" : "under");
            }
        }
        else if (both && key == Key.V) { if (!e.IsRepeat) _ = Paste(true); }
        else if (ctrl && key == Key.V || shift && key == Key.Insert) { if (!e.IsRepeat) _ = Paste(false); }
        else if (ctrl && key is Key.X or Key.C && !Editor.Selection.IsEmpty) { if (!e.IsRepeat) _ = Copy(key == Key.X); }
        else if (ctrl && key == Key.Z && (Editor.CanUndo || book?.CanUndo == true)) UndoEdit(false);
        else if ((ctrl && key == Key.Y || both && key == Key.Z) && (Editor.CanRedo || book?.CanRedo == true)) UndoEdit(true);
        else if (both && key is Key.L or Key.N or Key.OemComma or Key.OemPeriod ||
                 ctrl && key is Key.L or Key.E or Key.R or Key.J or Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            // Block WPF's paragraph/list commands: this editor stores text runs.
        }
        else return;
        e.Handled = true;
    }
}
