using System;
using System.Windows;
using System.Windows.Controls;

namespace OpenClipboard.UI;

public partial class TitlePage : UserControl
{
    internal event Action<string>? Save;
    internal bool Dirty => Input.Text.Trim() != initial;
    private readonly string initial;

    internal TitlePage(Row row)
    {
        InitializeComponent();
        initial = Input.Text = row.Clip.Title;
        Source.Text = row.Meta;
        Excerpt.Text = row.Original;
        if (row.Thumbnail != null) Picture.Source = row.Thumbnail;
        else Picture.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    internal void Submit()
    {
        if (IsEnabled) Save?.Invoke(Input.Text);
    }

    private void SaveClicked(object sender, RoutedEventArgs e) => Submit();
}
