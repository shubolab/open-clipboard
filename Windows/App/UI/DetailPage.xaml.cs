using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

public partial class DetailPage : UserControl
{
    private readonly string initial;
    private readonly string[] terms;
    private readonly string fullText;
    private readonly TextSections sections;
    private int current;
    private bool autoSelected;
    internal bool HasManualSelection => !autoSelected && Body.SelectionLength > 0;
    internal long? ItemId { get; }
    internal bool Paged => sections.Count > 1;
    internal bool Editing { get; }
    internal bool Dirty => Editing && Body.Text != initial;
    internal event Action<string>? Save;
    internal event Action? EditRequested;
    internal event Action<bool, bool>? TakeRequested;

    internal DetailPage(Row? row, bool editing)
    {
        InitializeComponent();
        ItemId = row?.Clip.Id;
        Editing = editing;
        Summary.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        Info.Text = row == null ? "" : row.Clip.Title == "" ? row.Meta : row.Clip.Title + "  ·  " + row.Meta;
        Info.ToolTip = Info.Text;
        When.Text = row?.Date ?? "";
        Body.IsReadOnly = !editing;
        fullText = row?.Clip.Text ?? "";
        sections = new TextSections(fullText, !editing);
        Paging.Visibility = Paged ? Visibility.Visible : Visibility.Collapsed;
        Display(0);
        Body.SelectionChanged += (_, _) => autoSelected = false;
        initial = Body.Text;
        terms = !editing && row != null ? row.Terms : [];
        Commit.Content = editing ? "保存" : "复制";
        Commit.ToolTip = editing ? "Ctrl + Enter" : "Ctrl + C";
        if (editing && row?.Clip.HasFormatting == true) Info.Text = "修改后将保存为纯文本";
        Edit.Visibility = !editing && row?.Clip.Editable == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateLength();
        if (row?.Thumbnail != null)
        {
            ImageContainer.Visibility = Visibility.Visible;
            Length.Text = row.Caption;
            Picture.Source = row.Thumbnail;
            Body.Visibility = Visibility.Collapsed;
        }
        Loaded += (_, _) =>
        {
            if (Body.IsVisible) Body.Focus();
            else { Focusable = true; Focus(); }
            if (Editing) Body.CaretIndex = Body.Text.Length;
            else Jump(false);
        };
    }

    internal void ShowImage(ImageSource image) => Picture.Source = image;

    private void Previous(object sender, RoutedEventArgs e) => Jump(true);
    private void Next(object sender, RoutedEventArgs e) => Jump(false);

    internal void Jump(bool previous)
    {
        if (terms.Length == 0 || !Body.IsVisible) return;
        int start = sections.Start(current) + (previous ? Body.SelectionStart - 1 : Body.SelectionStart + Body.SelectionLength);
        var match = Results.Match(fullText, terms, start, previous);
        if (match.Start < 0) return;
        int page = sections.SectionAt(match.Start);
        if (page != current || match.Start + match.Length > sections.Start(current) + Body.Text.Length)
            Display(page, match.Start + match.Length);
        Matches.Visibility = Visibility.Visible;
        Body.Focus();
        var local = match.Start - sections.Start(current);
        Body.Select(local, match.Length);
        autoSelected = true;
        Body.UpdateLayout();
        int line = Body.GetLineIndexFromCharacterIndex(local);
        if (line >= 0) Body.ScrollToLine(Math.Max(0, line - 2));
    }

    private void Display(int page, int through = 0)
    {
        current = Math.Max(0, Math.Min(page, sections.Count - 1));
        Position.Text = $"第 {current + 1} / {sections.Count} 段";
        Body.Text = sections.Slice(current, through);
        Body.Select(0, 0);
        Body.ScrollToHome();
    }
    internal void Flip(int delta) => Display(current + delta);
    private void GoToStart(object sender, RoutedEventArgs e) => Display(0);
    private void GoBack(object sender, RoutedEventArgs e) => Flip(-1);
    private void GoNext(object sender, RoutedEventArgs e) => Flip(1);
    private void GoToEnd(object sender, RoutedEventArgs e) => Display(sections.Count - 1);

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) UpdateLength();
    }

    private void UpdateLength()
    {
        Hint.Visibility = Editing && Body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Length.Text = $"{(Editing ? Body.Text.Length : fullText.Length):N0} 字符" + (Editing ? "   ·   Ctrl + Enter 保存" : "");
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
