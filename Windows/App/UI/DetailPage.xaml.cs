using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

public partial class DetailPage : UserControl
{
    private readonly string initial;
    internal bool Editing { get; }
    internal bool Dirty => Editing && Body.Text != initial;
    internal event Action<string>? Save;
    internal event Action? EditRequested;
    internal event Action? CopyRequested;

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
        Commit.Content = editing ? "保存" : "复制";
        Commit.ToolTip = editing ? "Ctrl + Enter" : "Enter";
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
        };
    }

    internal void ShowImage(ImageSource image) => Picture.Source = image;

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
        else Copy();
    }
    internal void Submit() { if (Commit.IsEnabled) Save?.Invoke(Body.Text); }
    internal void Copy() => CopyRequested?.Invoke();
}
