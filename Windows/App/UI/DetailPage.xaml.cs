using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

public partial class DetailPage : UserControl
{
    private readonly string initial;
    private readonly string[] terms;
    internal bool Editing { get; }
    internal bool Dirty => Editing && Body.Text != initial;
    internal event Action<string>? Save;
    internal event Action? EditRequested;
    internal event Action<bool, bool>? TakeRequested;

    internal DetailPage(Row? row, bool editing)
    {
        InitializeComponent();
        Editing = editing;
        Summary.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        Info.Text = row?.Meta ?? "";
        When.Text = row?.Date ?? "";
        Body.IsReadOnly = !editing;
        Body.Text = row?.Clip.Text ?? "";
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
        int start = previous ? Body.SelectionStart - 1 : Body.SelectionStart + Body.SelectionLength;
        var match = Results.Match(Body.Text, terms, start, previous);
        if (match.Start < 0) return;
        Matches.Visibility = Visibility.Visible;
        Body.Focus();
        Body.Select(match.Start, match.Length);
        int line = Body.GetLineIndexFromCharacterIndex(match.Start);
        if (line >= 0) Body.ScrollToLine(Math.Max(0, line - 2));
    }

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) UpdateLength();
    }

    private void UpdateLength()
    {
        Hint.Visibility = Editing && Body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Length.Text = $"{Body.Text.Length:N0} 字符" + (Editing ? "   ·   Ctrl + Enter 保存" : "");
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
}
