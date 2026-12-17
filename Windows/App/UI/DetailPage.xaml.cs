using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DetailPage : UserControl
{
    private readonly string initial;
    private readonly string[] terms;
    private readonly string fullText;
    private readonly TextSections sections;
    private readonly TargetList? targets;
    private int current, targetVersion;

    // Returning to the same page after a different target must not revive an older request.
    internal Func<bool> TargetScope()
    {
        int version = targetVersion;
        return () => IsVisible && IsLoaded && version == targetVersion && Picker == null;
    }
    private bool autoSelected;
    internal FilePane? Local => FileHost.Content as FilePane;
    internal TargetPane? Overview => FileHost.Content as TargetPane;
    internal TargetPicker? Picker => Chooser.Content as TargetPicker;
    internal bool HasManualSelection => Local is { Document.IsKeyboardFocusWithin: true } pane
        ? pane.Document.SelectionLength > 0 : !autoSelected && (FormattedView ? !RichBody.Selection.IsEmpty : Body.SelectionLength > 0);
    internal long? ItemId { get; }
    internal Row? DisplayedRow { get; private set; }
    internal string? Digest { get; private set; }
    internal bool Represents(Clip item) => !Editing && ItemId == item.Id && Digest == item.Digest &&
        DisplayedRow?.Clip.Kind == item.Kind;
    internal bool Paged => sections.Count > 1 || GroupedImage;
    internal (int Start, int Length) TextPosition
    {
        get
        {
            var (start, length) = PreviewSelection;
            return (sections.Start(current) + start, length);
        }
    }
    internal bool Editing { get; }
    internal bool Dirty => Editing && Body.Text != initial;
    internal event Action<string>? Save;
    internal event Action? EditRequested;
    internal event Action<bool, bool>? TakeRequested;
    internal event Action? PasteRequested;
    internal event Action<OutputFormat>? ConvertRequested;
    internal event Action? ExportRequested;
    internal event Action? ShareRequested;
    internal event Action<string, TargetAction>? OpenRequested;
    internal string? CurrentTarget => targets?.Values[current];

    private DateTime? copiedUtc;
    internal void RefreshTime() => When.Text = copiedUtc is DateTime utc ? Row.LocalTimestamp(utc) : "";

    internal void UpdateInfo(Row? row)
    {
        DisplayedRow = row;
        Summary.Visibility = row == null || (Local != null && ActualHeight < 376) || (initialAddress != null && ActualHeight < 345) ? Visibility.Collapsed : Visibility.Visible;
        Info.Text = row == null ? "" : row.Clip.Title == "" ? row.Meta : row.Clip.Title + "  ·  " + row.Meta;
        Info.ToolTip = Info.Text;
        DetachHandle.ToolTip = Info.Text + Words.DragOutTip;
        copiedUtc = row?.Clip.CopiedUtc;
        RefreshTime();
        if (row != null) Local?.UpdateClip(row.Clip);
    }

    // A detached preview and a minimized history window need the same
    // coordinates, without keeping a document, bitmap or WPF page alive.
    internal sealed class ReadingPosition(DetailPage page)
    {
        internal long? Id { get; } = page.ItemId;
        internal string? Digest { get; } = page.Digest;
        internal int Section { get; } = page.current;
        internal int Image { get; } = page.ImageIndex;
        internal (int Start, int Length) Selection { get; } = page.PreviewSelection;
        internal (int Start, int Length, int First, int Last)? Inline { get; } = page.SelectedPictures();
        internal double Offset { get; } = page.resumeOffset ?? page.ActiveText.VerticalOffset;
        internal bool Automatic { get; } = page.autoSelected;
        internal bool Styled { get; } = page.formatted == null ? page.useStyle : page.FormattedView;
        internal bool ResumeStyled { get; } = page.FormattedView || page.resumeOffset.HasValue;
        internal bool Files { get; } = page.Local?.EnabledForGroup == true;
        internal bool Snapshot { get; } = page.Local?.SnapshotOnly == true;
        internal int Pdf { get; } = page.Local?.Pdf.Position ?? page.Pdf?.Position ?? 0;
        internal Visibility Matches { get; } = page.Matches.Visibility;
        internal string? Find { get; } = page.FindBar.Visibility == Visibility.Visible ? page.FindBox.Text : null;
        internal string Status { get; } = page.FindStatus.Text;
    }

    // Embedded web pages and local file viewers have independent state.
    // Never restart a request or drop a draft because of a window action.
    internal bool CanUnload => !Editing && targets == null && ItemId.HasValue && Picker == null;
    internal Image Picture => (Image)ImageContainer.Child;

    // HwndSource can remember the last focused element until the next
    // activation, even after Unloaded. Detach the decoded payload and the
    // commands that capture the old Row before discarding a reader.
    internal void ReleasePreview()
    {
        CancelPicture();
        if (!CanUnload) return;
        if (ImageContainer.Child is Image { Source: not null })
        {
            // A disconnected Image retains the last rendered frame even
            // after its Source is cleared. Drop the visual with that frame.
            Picture.Source = null;
            ImageContainer.Child = null;
            System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(this)?.ResetChildrenCache();
        }
        Save = null;
        EditRequested = PasteRequested = ExportRequested = ShareRequested = null;
        OpenRequested = null;
        TakeRequested = null;
        ConvertRequested = null;
        DisplayedRow = null;
        Digest = null;
        Highlights.Release();
        RichBody.CommandBindings.Clear();
        if (formatted != null)
        {
            formatted = null;
            richLayout = null;
            InlineContent = null;
            RichCard.Visibility = Visibility.Collapsed;
            PreviewColors.Clear(RichBody);
            // UI Automation owns the rich control's original text container
            // while it has focus. Remove the blocks in that very document.
            RichBody.IsUndoEnabled = false;
            if (RichBody.Document.Blocks.FirstBlock is System.Windows.Documents.Paragraph paragraph)
                paragraph.Inlines.Clear();
            RichBody.Document.Blocks.Clear();
        }
    }

    internal DetailPage(Row? row, bool editing, ReadingPosition? from = null, int imageIndex = 0, int? textOffset = null)
    {
        InitializeComponent();
        ItemId = row?.Clip.Id;
        Digest = row?.Clip.Digest;
        Editing = editing;
        UpdateInfo(row);
        Body.IsReadOnly = !editing;
        if (!editing && row?.Targets is { Count: > 0 }) targets = row.Targets;
        string text = row?.Clip.Text ?? "";
        // The formatted WPF document uses Windows line endings. Use the same
        // UTF-16 positions for the plain view and for an early search before
        // the attachment arrives. Clipboard output still reads the original.
        if (!editing && targets == null && row?.Clip.HasFormatting == true && text.Length <= TextSections.Size)
            text = StyledText.Plain(text).WindowsLines().Text;
        sections = targets == null ? new TextSections(text, !editing) : new TextSections(targets.Preview());
        fullText = sections.Text;
        Paging.Visibility = Paged ? Visibility.Visible : Visibility.Collapsed;
        if (targets != null)
        {
            Address.Visibility = Visibility.Visible;
            FirstPage.ToolTip = Words.FirstItem;
            PrevPage.ToolTip = Words.PreviousItem;
            NextPage.ToolTip = Words.NextItem;
            LastPage.ToolTip = Words.LastItem;
            PageChoice.ToolTip = targets.Files ? Words.SelectGroupFile : Words.SelectGroupUrl;
            AddressIcon.Kind = targets.Files ? "Files" : "Link";
        }
        else
        {
            PickerSymbol.Visibility = Visibility.Collapsed;
            PageChoice.IsHitTestVisible = false;
        }
        // Copy only view coordinates. A pinned window must not hold onto the
        // original inspector or its parent after it has been closed.
        bool resume = !editing && from != null && from.Id == ItemId && from.Digest == Digest;
        if (targets is { Files: true } or { Count: > 1 })
        {
            FileHost.Content = targets.Files ? new FilePane(resume && from!.Files,
                resume && from!.Snapshot, resume ? from!.Pdf : 0) :
                new TargetPane(targets, index => Display(index));
            FileHost.Visibility = Visibility.Visible;
            FileRow.Height = new GridLength(1, GridUnitType.Star);
            PathRow.Height = GridLength.Auto;
            SizeChanged += (_, _) => FitFileView();
            FindBar.IsVisibleChanged += (_, _) => FitFileView();
            Body.MaxHeight = 64;
            Body.FontSize = 13;
            Body.Padding = new Thickness(11, 8, 11, 8);
            FindHint.Text = targets.Files ? Words.FindInPaths : Words.FindInLinks;
            FindButton.ToolTip = FindHint.Text + "  Ctrl+F";
        }
        (int start, int length) = resume ? from!.Selection : (0, 0);
        double offset = resume ? from!.Offset : 0;
        bool automatic = resume && from!.Automatic;
        // The old digest no longer matches after an edit. Use only a bounded
        // caret, never a range selected against another revision of the text.
        int caret = !resume && !editing && row?.Clip.Kind == Kind.Text && !row.Clip.HasFormatting &&
            textOffset is int at ? Math.Min(Math.Max(0, at), fullText.Length) : -1;
        if (caret > 0 && caret < fullText.Length && (char.IsLowSurrogate(fullText[caret]) ||
            fullText[caret - 1] == '\r' && fullText[caret] == '\n')) --caret;
        if (resume)
        {
            useStyle = from!.Styled;
            resumeImages = from.Inline;
            if (from.ResumeStyled) resumeOffset = offset;
            int page = from.Section;
            Display(page, sections.Start(page) + start + length);
            Matches.Visibility = from.Matches;
        }
        else Display(caret >= 0 ? sections.SectionAt(caret) : targets?.Best ?? 0);
        // Assigning a document moves the inactive rich view's caret. It must
        // not turn a pending automatic search hit into a manual selection.
        Body.SelectionChanged += (_, _) => { if (!FormattedView) autoSelected = false; };
        RichBody.SelectionChanged += (_, _) => { if (FormattedView) autoSelected = false; };
        if (!editing && targets == null)
        {
            Highlights.Observe(Body, RichBody);
            Body.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(MatchScrolled));
            RichBody.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(MatchScrolled));
        }
        initial = Body.Text;
        terms = !editing && row != null ? row.Terms : [];
        Commit.Content = editing ? Words.Save : Words.Copy;
        Commit.ToolTip = editing ? "Ctrl + Enter" : Words.CopyOriginalTip;
        if (editing && row?.Clip.HasFormatting == true) Info.Text = Words.EditsPlain;
        Edit.Visibility = !editing && row?.Clip.Editable == true ? Visibility.Visible : Visibility.Collapsed;
        Share.Visibility = Export.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        UpdateLength();
        if (!editing && row?.Clip.Kind == Kind.Color)
        {
            var value = ColorValue.FromText(row.Clip.Text);
            ColorContainer.Visibility = Visibility.Visible;
            Swatch.Background = ColorSwatch.Paint(value, 10);
            HexCode.Text = value.Hex;
            RgbCode.Text = value.Functional;
            if (value.HasAlpha)
            {
                RgbLabel.Text = "RGBA";
                Rgb.ToolTip = Words.CopyRgba;
                AlphaBadge.Visibility = Visibility.Visible;
                OpaqueHue.Fill = new SolidColorBrush(Color.FromRgb(value.Red, value.Green, value.Blue));
                OpacityText.Text = string.Format(Words.OpacityPercent, value.Alpha * 100d / 255);
            }
            System.Windows.Automation.AutomationProperties.SetName(Hex, Words.CopyHex + "  " + HexCode.Text);
            System.Windows.Automation.AutomationProperties.SetName(Rgb, Rgb.ToolTip + "  " + RgbCode.Text);
            Body.Visibility = Visibility.Collapsed;
            Length.Text = Words.OriginalPrefix + row.Clip.Text.Trim();
        }
        if (row?.Thumbnail != null)
        {
            ImageContainer.Visibility = Visibility.Visible;
            Edit.Visibility = Visibility.Visible;
            Edit.Content = Words.Markup;
            Edit.ToolTip = Words.EditImageTip;
            ImageIndex = resume ? from!.Image : imageIndex;
            UpdateImage(row);
            Body.Visibility = Visibility.Collapsed;
        }
        if (!editing && row?.Clip.Kind == Kind.Pdf)
            SetDocument(row.Clip, resume ? from!.Pdf : 0);
        FindButton.Visibility = Body.Visibility;
        if (editing)
        {
            FindHint.Text = Words.FindCase;
            FindBox.ToolTip = Words.ReplaceHint;
            FindButton.ToolTip = Words.ReplaceTip;
        }
        if (resume && from!.Find != null)
        {
            FindBox.Text = from.Find;
            FindBar.Visibility = Visibility.Visible;
            FindStatus.Text = from.Status;
        }
        SizeChanged += (_, _) => { FitActions(); FitImages(); };
        // Keep the residual column in layout so growing the window can bring
        // the count back without an ellipsis squeezed between two buttons.
        Length.SizeChanged += (_, _) => Length.Visibility = Length.ActualWidth < 48 || CountInPager ?
            Visibility.Hidden : Visibility.Visible;
        Matches.IsVisibleChanged += (_, _) => FitActions();
        Unloaded += (_, _) => { ++findVersion; ++targetVersion; };
        Loaded += (_, _) =>
        {
            if (Body.IsVisible) Body.Focus();
            else if (CanUnload && Window.GetWindow(this) is MainWindow panel) panel.Focus();
            else { Focusable = true; Focus(); }
            if (Editing) Body.CaretIndex = Body.Text.Length;
            else if (resume)
            {
                Body.Select(start, length);
                followMatch = autoSelected = automatic;
                Body.ScrollToVerticalOffset(offset);
            }
            else if (caret >= 0)
            {
                Body.CaretIndex = caret - sections.Start(current);
                ScrollToText(Body.CaretIndex);
            }
            else Jump(false);
            MarkMatches();
        };
    }

    // Only the temporary history panel has a destination. Detached previews
    // and database details always keep their original single copy button.
    private string? targetName;
    private bool sequence;

    internal void SetDestination(string? name, bool separatePictures = true)
    {
        if (Editing) return;
        targetName = name;
        sequence = GroupedImage && separatePictures;
        bool paste = name != null;
        PasteRecord.Visibility = CopyRecord.Visibility = paste ? Visibility.Visible : Visibility.Collapsed;
        Commit.Visibility = paste ? Visibility.Collapsed : Visibility.Visible;
        string action = paste ? (sequence ? Words.PasteSequenceTo : Words.PasteToPrefix) + name : "";
        PasteRecord.ToolTip = paste ? action + "  Enter" : null;
        System.Windows.Automation.AutomationProperties.SetName(PasteRecord, action);
        FitActions();
    }

    private void ShareClicked(object sender, RoutedEventArgs e) => ShareRequested?.Invoke();

    private void FitActions()
    {
        // In a compact window favor actions over metadata. The arrows for
        // search hits can coexist with both paste and share at minimum width.
        if (Editing) return;
        bool tight = ActualWidth < 414 && Matches.IsVisible;
        var gap = new Thickness(0, 0, tight ? 4 : 8, 0);
        Edit.Margin = Matches.Margin = gap;
        Edit.Padding = new Thickness(tight ? 8 : 13, 0, tight ? 8 : 13, 0);
        foreach (var button in new[] { CopyRecord, Share, Export, FindButton })
        {
            button.Margin = gap;
            button.Width = tight ? 32 : 35;
            button.Padding = new Thickness(tight ? 6 : 9, 0, tight ? 6 : 9, 0);
        }
        if (targetName == null) { Destination.Text = ""; return; }
        double icon = tight ? 36 : 43;
        double available = ActualWidth - 32 - (Matches.IsVisible ? 66 + gap.Right : 0) -
            (Edit.Visibility == Visibility.Visible ? tight ? 48 : 60 : 0) -
            (FindButton.Visibility == Visibility.Visible ? icon : 0) - 3 * icon;
        Destination.MaxWidth = Math.Max(46, Math.Min(174, available - 25));
        Destination.Text = Destination.MaxWidth < 85 ? Words.Paste :
            (sequence && Destination.MaxWidth >= 135 ? Words.PasteSequenceTo : Words.PasteToPrefix) + targetName;
    }

    private void PasteClicked(object sender, RoutedEventArgs e)
    {
        if (targetName != null) PasteRequested?.Invoke();
    }

    private void FitFileView()
    {
        bool small = ActualHeight < 376;
        bool tiny = ActualHeight < (FindBar.IsVisible ? 312 : 262);
        Summary.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        Paging.Margin = Address.Margin = new Thickness(0, 0, 0, small ? 4 : 10);
        Address.Padding = small ? new Thickness(8, 3, 8, 3) : new Thickness(12);
        Address.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
        Body.MaxHeight = Overview != null ? (small ? 76 : 84) : small ? 36 : 64;
        Body.ToolTip = small ? CurrentTarget : null;
        FileHost.Margin = new Thickness(0, small ? 4 : 9, 0, 0);
    }

    private void Previous(object sender, RoutedEventArgs e) => Jump(true);
    private void Next(object sender, RoutedEventArgs e) => Jump(false);

    internal async void Jump(bool previous)
    {
        if (FindBar.IsVisible) { FindLocal(previous, false); return; }
        if (terms.Length == 0) return;
        if (!ActiveText.IsVisible) return;
        int start = SearchOrigin(previous);
        if (fullText.Length <= Core.Clip.MaxText) { ShowHit(Results.Match(fullText, terms, start, previous)); return; }
        // A folded search over millions of code units can take longer than
        // the next keypress. The user's new page, selection or query wins.
        int version = ++findVersion;
        var before = PreviewSelection;
        var match = await Task.Run(() => Results.Match(fullText, terms, start, previous));
        if (version == findVersion && IsLoaded && ActiveText.IsVisible && !FindBar.IsVisible &&
            PreviewSelection == before) ShowHit(match);
    }

    private void ShowHit((int Start, int Length) match)
    {
        if (match.Start < 0) return;
        int page = Editing ? 0 : sections.SectionAt(match.Start);
        if (!Editing && (page != current || match.Start + match.Length > sections.Start(current) + Body.Text.Length))
            Display(page, match.Start + match.Length);
        if (!FindBar.IsVisible) { Matches.Visibility = Visibility.Visible; ActiveText.Focus(); }
        var local = match.Start - sections.Start(current);
        SelectPreview(local, match.Length);
        followMatch = autoSelected = true;
        MarkMatches();
        if (FormattedView) { RevealSelection(); return; }
        ScrollToText(local);
    }

    private void ScrollToText(int local)
    {
        Body.UpdateLayout();
        int line = Body.GetLineIndexFromCharacterIndex(local);
        if (line >= 0) Body.ScrollToLine(Math.Max(0, line - 2));
    }

    private bool followMatch, reflowPending;

    private void MatchScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (!autoSelected || sender != ActiveText || !ActiveText.IsVisible || !IsLoaded) return;
        bool InView()
        {
            var rect = FormattedView
                ? RichBody.Selection.Start.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward)
                : Body.GetRectFromCharacterIndex(Body.SelectionStart);
            return !rect.IsEmpty && rect.Top >= 0 && rect.Bottom <= ActiveText.ActualHeight;
        }
        // The same scroll offset points to different lines after rewrapping.
        // Follow a visible automatic match, but respect a reader who has
        // already scrolled away or selected a different passage.
        if (e.ViewportWidthChange == 0 && e.ViewportHeightChange == 0)
        {
            if (!reflowPending && e.VerticalChange != 0 && e.ExtentHeightChange == 0) followMatch = InView();
            return;
        }
        if (reflowPending || !followMatch) return;
        reflowPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            reflowPending = false;
            if (!IsLoaded || !autoSelected || sender != ActiveText || !ActiveText.IsVisible || InView()) return;
            if (FormattedView) RevealSelection();
            else ScrollToText(Body.SelectionStart);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Display(int page, int through = 0)
    {
        ++findVersion;
        ++targetVersion;
        current = Math.Max(0, Math.Min(page, sections.Count - 1));
        FirstPage.IsEnabled = PrevPage.IsEnabled = current > 0;
        LastPage.IsEnabled = NextPage.IsEnabled = current + 1 < sections.Count;
        Position.Text = string.Format(targets == null ? Words.SectionPosition : Words.ItemPosition, current + 1, sections.Count);
        if (targets != null)
        {
            var action = DocumentOpening.ActionFor(targets.Values[current], targets.Files);
            Open.Content = action == TargetAction.Document ? Words.OpenOriginal : TargetCommands.Label(action);
            Open.ToolTip = action switch
            {
                TargetAction.Document => Words.OpenOriginalTip,
                TargetAction.Locate => Words.RevealCurrentTip,
                _ => Words.OpenCurrentLinkTip
            };
            LocateOriginal.Visibility = action == TargetAction.Document ? Visibility.Visible : Visibility.Collapsed;
            AddressIcon.Visibility = action == TargetAction.Document ? Visibility.Collapsed : Visibility.Visible;
            ResourceName.Text = targets.Files ? targets.Names[current] : new Uri(targets.Values[current]).Host;
            ResourceName.ToolTip = FileLabel.Tip(sections.Slice(current, 0));
            Overview?.Highlight(current);
            Local?.Target(targets.Values[current], current);
            if (FileHost.Content != null && ActualHeight < 376) Body.ToolTip = CurrentTarget;
        }
        Body.Text = sections.Slice(current, through);
        Body.Select(0, 0);
        Body.ScrollToHome();
        if (IsLoaded) MarkMatches();
    }
    internal void Flip(int delta)
    {
        if (GroupedImage) { ShowImage(ImageIndex + delta); return; }
        if (current + delta >= 0 && current + delta < sections.Count) Display(current + delta);
    }
    private void GoToStart(object sender, RoutedEventArgs e) { if (GroupedImage) ShowImage(0); else Display(0); }
    private void GoBack(object sender, RoutedEventArgs e) => Flip(-1);
    private void GoNext(object sender, RoutedEventArgs e) => Flip(1);
    private void GoToEnd(object sender, RoutedEventArgs e)
    {
        if (GroupedImage) ShowImage(DisplayedRow!.Clip.ImageCount - 1); else Display(sections.Count - 1);
    }

    private void ChoosePage(object sender, RoutedEventArgs e) => ChooseTarget();
    internal void ChooseTarget(bool open = false, Action? cancel = null, bool locate = false)
    {
        if (targets == null || Picker != null || locate && !targets.Files) return;
        if (targets.Count == 1) { if (open) OpenTarget(locate: locate); return; }
        ++findVersion;
        ++targetVersion;
        Preview.Visibility = Visibility.Hidden;
        Chooser.Content = new TargetPicker(targets, current, open, locate, index =>
        {
            Chooser.Visibility = Visibility.Collapsed;
            Chooser.Content = null;
            Preview.Visibility = Visibility.Visible;
            if (index == null && cancel != null) { cancel(); return; }
            if (index != null && index != current) Display(index.Value);
            if (FindBar.IsVisible) FindBox.Focus();
            else Body.Focus();
            if (index != null && open) OpenTarget(locate: locate);
        });
        Chooser.Visibility = Visibility.Visible;
    }

    internal void OpenTarget(bool edge = false, bool locate = false)
    {
        if (targets == null || locate && !targets.Files) return;
        var value = webAddress?.AbsoluteUri ?? targets.Values[current];
        OpenRequested?.Invoke(value, edge && !targets.Files ? TargetAction.Edge :
            DocumentOpening.ActionFor(value, targets.Files, locate));
    }
    internal void ExportItem() => ExportRequested?.Invoke();
    private void OpenClicked(object sender, RoutedEventArgs e) => OpenTarget();
    private void LocateClicked(object sender, RoutedEventArgs e) => OpenTarget(locate: true);
    private void ExportClicked(object sender, RoutedEventArgs e) => ExportItem();
    private void HexClicked(object sender, RoutedEventArgs e) => ConvertRequested?.Invoke(OutputFormat.Hex);
    private void RgbClicked(object sender, RoutedEventArgs e) => ConvertRequested?.Invoke(OutputFormat.Rgb);

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (Editing && FindBar.IsVisible) { ++findVersion; FindStatus.Text = ""; }
        if (IsInitialized) UpdateLength();
    }

    private bool CountInPager => !Editing && !GroupedImage && targets == null && sections.Count > 1;

    private void UpdateLength()
    {
        Hint.Visibility = Editing && Body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Length.Text = targets is { Count: > 1 } ? Words.CopyGroup : targets is { Files: true } ? Words.Reference :
            Words.CharacterCount(Editing ? Body.Text.Length : fullText.Length) + (Editing ? Words.CtrlEnterSave : "");
        // Keep the whole count beside the current section, including when a
        // destination and both match arrows occupy the entire footer.
        if (CountInPager)
        {
            Length.Visibility = Visibility.Hidden;
            TotalCharacters.Text = Length.Text;
            TotalCharacters.Visibility = Visibility.Visible;
        }
        Commit.IsEnabled = !Editing || !string.IsNullOrWhiteSpace(Body.Text);
    }

    private void EditClicked(object sender, RoutedEventArgs e) => EditRequested?.Invoke();
    private void SubmitClicked(object sender, RoutedEventArgs e)
    {
        if (Editing) Submit();
        else Take(false, copy: true);
    }
    internal void Submit() { if (Commit.IsEnabled) Save?.Invoke(Body.Text); }
    internal void Take(bool plain, bool copy = false) => TakeRequested?.Invoke(plain, copy);
    internal void EditItem() => EditRequested?.Invoke();
}
