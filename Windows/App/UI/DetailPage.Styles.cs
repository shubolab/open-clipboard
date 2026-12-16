using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private StyledText? formatted;
    private bool useStyle = true;
    private double? resumeOffset;
    private RichFlow.Layout? richLayout;
    private TextBoxBase ActiveText => FormattedView ? RichBody : Body;
    private (int Start, int Length) PreviewSelection => FormattedView
        ? RichFlow.Selection(RichBody, fullText.Length) : (Body.SelectionStart, Body.SelectionLength);

    private int SearchOrigin(bool previous)
    {
        var (start, length) = PreviewSelection;
        return sections.Start(current) + (previous ? start - 1 : start + length);
    }

    private void SelectPreview(int start, int length)
    {
        if (FormattedView) richLayout!.Select(RichBody, start, length);
        else Body.Select(start, length);
    }

    private void MarkMatches()
    {
        if (Editing || targets != null || !IsLoaded) return;
        var query = FindBar.IsVisible ? FindBox.Text.Length == 0 ? [] : new[] { FindBox.Text } : terms;
        var position = Highlights.Set(ActiveText, Body.Text, query, PreviewSelection, FormattedView ? richLayout : null);
        if (FindBar.IsVisible && !Paged && position != "") FindStatus.Text = position;
    }

    private void RevealSelection()
    {
        RichBody.UpdateLayout();
        var rect = RichBody.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
        if (!rect.IsEmpty && (rect.Top < 12 || rect.Bottom > RichBody.ActualHeight - 12))
            RichBody.ScrollToVerticalOffset(Math.Max(0, RichBody.VerticalOffset + rect.Top - 42));
    }

    internal void BindContent(MainWindow panel, Row row)
    {
        if (!Editing && row.Clip.Kind == Kind.Pdf) { BindDocument(panel, row.Clip); return; }
        if (!Editing && targets is { Files: false, Count: 1 }) BindWeb(panel);
        Local?.Bind(panel, row.Clip);
        if (Editing || !row.Clip.HasFormatting || Paged || targets != null || !row.Clip.Editable ||
            row.Clip.Kind == Kind.Color) return;
        RichBody.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            async (_, e) =>
            {
                e.Handled = true;
                if (formatted == null || RichBody.Selection.IsEmpty) return;
                try
                {
                    var (start, length) = RichFlow.Selection(RichBody, formatted.Text.Length);
                    if (length == 0) return;
                    await panel.CopyFragment(formatted.Slice(start, length), () => false);
                    if (IsVisible) Length.Text = string.Format(Words.CopiedChars, length);
                }
                catch (Exception error) { if (IsVisible) Length.Text = MainWindow.FailureMessage(error); }
            }, (_, e) => { e.CanExecute = !RichBody.Selection.IsEmpty; e.Handled = true; }));
        Loaded += Load;

        async void Load(object sender, RoutedEventArgs e)
        {
            Loaded -= Load;
            try
            {
                var content = await panel.ReadStyles(row.Clip);
                if (!IsLoaded || !content.Styled || Digest != row.Clip.Digest) return;
                formatted = content.WindowsLines();
                if (formatted.Text != fullText) { formatted = null; return; }
                RichFlow.Show(RichBody, formatted);
                richLayout = new RichFlow.Layout(RichBody);
                ViewChoice.Visibility = Visibility.Visible;
                if (useStyle && (!HasManualSelection || resumeOffset.HasValue))
                    ViewStyles(true);
            }
            catch (Exception error) { if (IsVisible) Info.ToolTip = MainWindow.FailureMessage(error); }
        }
    }

    private void SwitchStyle(object sender, RoutedEventArgs e) => ViewStyles(!FormattedView);

    private bool FormattedView => RichCard.Visibility == Visibility.Visible;

    private void ViewStyles(bool display)
    {
        if (formatted == null || display == FormattedView) return;
        bool focus = RichBody.IsKeyboardFocusWithin || Body.IsKeyboardFocusWithin || ViewChoice.IsKeyboardFocusWithin;
        var (start, length) = PreviewSelection;
        bool automatic = autoSelected;
        double offset = resumeOffset ?? ActiveText.VerticalOffset;
        resumeOffset = null;
        Body.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
        RichCard.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        ViewChoice.Content = display ? Words.ShowPlain : Words.ShowFormatting;
        ViewChoice.ToolTip = display ? Words.ShowPlainHelp : Words.ShowStyledHelp;
        SelectPreview(start, length);
        autoSelected = automatic;
        if (focus) ActiveText.Focus();
        ActiveText.UpdateLayout();
        ActiveText.ScrollToVerticalOffset(offset);
        if (display && automatic && length > 0) RevealSelection();
        MarkMatches();
    }
}
