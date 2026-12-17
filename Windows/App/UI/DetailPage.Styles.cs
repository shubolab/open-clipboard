using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private StyledText? formatted;
    private CancellationTokenSource? inlineRequest, fragmentCopy;
    internal InlinePreview? InlineContent { get; private set; }
    private (int Start, int Length, int First, int Last)? resumeImages;
    private (int Start, int Length, int First, int Last)? SelectedPictures()
    {
        var (start, length) = PreviewSelection;
        if (FormattedView)
            return InlineContent?.Endpoints(RichBody.Selection) is { } ends ? (start, length, ends.First, ends.Last) : null;
        return resumeImages is { } previous && previous.Start == start && previous.Length == length ? previous : null;
    }
    private bool useStyle = true;
    private double? resumeOffset;
    private RichFlow.Layout? richLayout;
    private TextBoxBase ActiveText => FormattedView ? RichBody : Body;
    private (int Start, int Length) PreviewSelection => FormattedView
        ? InlineContent != null ? richLayout!.Selection(RichBody) : RichFlow.Selection(RichBody, fullText.Length)
        : (Body.SelectionStart, Body.SelectionLength);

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
                if (formatted == null || RichBody.Selection.IsEmpty || fragmentCopy != null) return;
                using var request = fragmentCopy = new CancellationTokenSource();
                try
                {
                    if (InlineContent != null)
                    {
                        var slice = InlineContent.Selected(RichBody, richLayout!);
                        if (slice.Count == 0 && slice.Value.Text.Length == 0) return;
                        await panel.CopyInline(slice, request.Token);
                        if (!request.IsCancellationRequested && IsVisible)
                            Length.Text = slice.Count > 0 ? Words.CopiedOk : string.Format(Words.CopiedChars, slice.Value.Text.Length);
                    }
                    else
                    {
                        var (start, length) = RichFlow.Selection(RichBody, formatted.Text.Length);
                        if (length == 0) return;
                        await panel.CopyFragment(formatted.Slice(start, length), () => request.IsCancellationRequested);
                        if (!request.IsCancellationRequested && IsVisible) Length.Text = string.Format(Words.CopiedChars, length);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (IsVisible) Length.Text = MainWindow.FailureMessage(error); }
                finally { fragmentCopy = null; }
            }, (_, e) => { e.CanExecute = !RichBody.Selection.IsEmpty; e.Handled = true; }));
        Loaded += Load;

        async void Load(object sender, RoutedEventArgs e)
        {
            Loaded -= Load;
            using var request = inlineRequest = new CancellationTokenSource();
            try
            {
                var preview = await panel.ReadPreview(row.Clip, request.Token);
                var content = preview.Document.Value;
                if (request.IsCancellationRequested || !IsLoaded || Digest != row.Clip.Digest ||
                    !content.Styled && preview.Document.Count == 0) return;
                formatted = content;
                if (formatted.Text != fullText) { formatted = null; return; }
                InlineContent = preview.Document.Count > 0 ? preview : null;
                RichFlow.Show(RichBody, formatted, InlineContent);
                if (InlineContent != null)
                {
                    InlineContent.Fit(RichBody.ActualWidth);
                    RichBody.SizeChanged += (_, _) => InlineContent?.Fit(RichBody.ActualWidth);
                }
                richLayout = new RichFlow.Layout(RichBody);
                ViewChoice.Visibility = Visibility.Visible;
                if (useStyle && (!HasManualSelection || resumeOffset.HasValue))
                    ViewStyles(true);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (IsVisible) Info.ToolTip = MainWindow.FailureMessage(error); }
            finally { if (inlineRequest == request) inlineRequest = null; }
        }
    }

    private void SwitchStyle(object sender, RoutedEventArgs e) => ViewStyles(!FormattedView);

    private bool FormattedView => RichCard.Visibility == Visibility.Visible;

    private void ViewStyles(bool display)
    {
        if (formatted == null || display == FormattedView) return;
        bool focus = RichBody.IsKeyboardFocusWithin || Body.IsKeyboardFocusWithin || ViewChoice.IsKeyboardFocusWithin;
        var (start, length) = PreviewSelection;
        var figures = SelectedPictures();
        bool automatic = autoSelected;
        double offset = resumeOffset ?? ActiveText.VerticalOffset;
        resumeOffset = null;
        Body.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
        RichCard.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        ViewChoice.Content = display ? Words.ShowPlain : Words.ShowFormatting;
        ViewChoice.ToolTip = display ? Words.ShowPlainHelp : Words.ShowStyledHelp;
        SelectPreview(start, length);
        if (display && figures.HasValue) InlineContent?.Restore(RichBody.Selection, figures.Value.First, figures.Value.Last);
        resumeImages = display ? null : figures;
        autoSelected = automatic;
        if (focus) ActiveText.Focus();
        ActiveText.UpdateLayout();
        ActiveText.ScrollToVerticalOffset(offset);
        if (display && automatic && length > 0) RevealSelection();
        MarkMatches();
    }
}
