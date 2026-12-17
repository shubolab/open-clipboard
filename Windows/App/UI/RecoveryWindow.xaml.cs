using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class RecoveryWindow : Window
{
    private readonly string path;

    internal RecoveryWindow(DamagedHistory failure)
    {
        path = failure.FilePath;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        Title = Words.HistoryRecovery + " · Open Clipboard";
        FileName.Text = Path.GetFileName(path);
        Folder.Text = @"%LOCALAPPDATA%\OpenClipboard\Windows";
        FileName.ToolTip = Folder.ToolTip = path;
        Loaded += (_, _) => Quit.Focus();
    }

    private void QuitClicked(object sender, RoutedEventArgs e) => DialogResult = false;
    private void CreateClicked(object sender, RoutedEventArgs e) => DialogResult = true;

    private async void RevealClicked(object sender, RoutedEventArgs e)
    {
        Reveal.IsEnabled = false;
        try { await Task.Run(() => Exports.Reveal(path, true)); }
        catch (Exception)
        {
            Status.Text = Words.FileNotLocated;
            Status.Visibility = Visibility.Visible;
        }
        finally { Reveal.IsEnabled = true; }
    }
}
