using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class InspectorWindow
{
    private string[] paths = [];
    private int fileIndex;
    internal FilePane? QuickFile => QuickHost.Content as FilePane;
    private bool openingUrl;

    private void ResetActions()
    {
        panel.Targets.Cancel(this);
        copying?.Cancel();
        if (QuickFile is FilePane file)
        {
            file.PreviewChanged -= UpdateContent;
            file.Reset();
            QuickHost.Content = null;
        }
        paths = [];
        Actions.Visibility = QuickHost.Visibility = FileNavigation.Visibility =
            Visit.Visibility = QuickToggle.Visibility = Visibility.Collapsed;
        Visit.ToolTip = ActionCaption.ToolTip = null;
        ActionCaption.Text = FileNumber.Text = "";
    }

    private void ShowActions()
    {
        if (showBytes || preview == null) return;
        if (preview.WebAddress is string address)
        {
            Actions.Visibility = Visit.Visibility = Visibility.Visible;
            Visit.ToolTip = ActionCaption.ToolTip = address;
            ActionCaption.Text = new Uri(address).Host;
            Visit.IsEnabled = !openingUrl;
            return;
        }
        // Identify is lexical only. Never probe a file until the user asks to
        // preview it. Paths with unsupported extensions remain visible as text.
        paths = preview.FilePaths.Where(p => FilePreview.Identify(p) != FileContent.Path).ToArray();
        if (paths.Length == 0) return;
        Actions.Visibility = QuickToggle.Visibility = Visibility.Visible;
        QuickToggle.Content = "快速查看";
        ActionCaption.Text = $"{paths.Length} 个可预览路径  ·  尚未读取";
        ActionCaption.ToolTip = "按 F4 读取普通本机文件，跳过网络路径、链接与云端占位文件。";
    }

    private void ToggleQuickView()
    {
        if (Busy || showBytes || preview == null || paths.Length == 0) return;
        if (QuickFile != null)
        {
            Display(false);
            Formats.Focus();
            return;
        }
        // Start at the line selected by the user when possible.
        string text = Body.Text;
        int start = Body.SelectionStart, end = start;
        while (start > 0 && text[start - 1] is not ('\r' or '\n')) --start;
        while (end < text.Length && text[end] is not ('\r' or '\n')) ++end;
        int index = Math.Max(0, Array.IndexOf(paths, text.Substring(start, end - start)));
        copying?.Cancel();
        QuickToggle.Content = "显示文件地址";
        Body.Visibility = Visibility.Collapsed;
        QuickHost.Visibility = Visibility.Visible;
        FileNavigation.Visibility = paths.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        var file = new FilePane(true, false, inspecting: true);
        file.PreviewChanged += UpdateContent;
        QuickHost.Content = file;
        ShowFile(index);
        Formats.Focus();
    }

    private void ShowFile(int index)
    {
        if (QuickFile == null || index < 0 || index >= paths.Length) return;
        copying?.Cancel();
        fileIndex = index;
        ActionCaption.Text = TargetList.FileName(paths[index]);
        ActionCaption.ToolTip = paths[index];
        FileNumber.Text = $"{index + 1} / {paths.Length}";
        PreviousFile.IsEnabled = index > 0;
        NextFile.IsEnabled = index + 1 < paths.Length;
        QuickFile.Target(paths[index], index);
        UpdateContent();
        if (!stale) Status.Text = (paths.Length > 1 ? "← → 切换文件    ·    " : "") +
            "F4 显示路径    ·    Ctrl + C 复制当前预览";
    }

    private void UpdateContent()
    {
        if (QuickFile is not FilePane file) return;
        bool page = file.Pdf.Current != null;
        Copy.IsEnabled = page || file.Picture.Source != null || file.Document.Text.Length > 0;
        if (!Copy.IsEnabled) copying?.Cancel();
        Copy.ToolTip = page ? "复制当前页图片  Ctrl+C" : "复制当前预览  Ctrl+C";
        Caption.Text = DataSize.Text + "  ·  仅预览当前文件";
        Caption.ToolTip = "剪贴板中的路径列表大小为 " + DataSize.Text + "。文件大小见预览下方。";
    }

    private bool HandleFileKey(Key key, bool repeat)
    {
        if (showBytes || paths.Length == 0) return false;
        if (key == Key.F4) { if (!repeat) ToggleQuickView(); return true; }
        if (QuickFile is not FilePane file) return false;
        if (file.Pdf.Handle(key, repeat, paths.Length == 1)) return true;
        if (paths.Length < 2 || key is not (Key.Left or Key.Right) || file.Document.IsKeyboardFocusWithin) return false;
        if (!repeat) ShowFile(fileIndex + (key == Key.Left ? -1 : 1));
        return true;
    }

    private void QuickClicked(object sender, RoutedEventArgs e) => ToggleQuickView();
    private void FileBack(object sender, RoutedEventArgs e) => ShowFile(fileIndex - 1);
    private void FileNext(object sender, RoutedEventArgs e) => ShowFile(fileIndex + 1);

    private async void VisitClicked(object sender, RoutedEventArgs e)
    {
        if (Busy || openingUrl || showBytes || preview?.WebAddress is not string address ||
            !Bookmark.ValidAddress(address)) return;
        var source = preview;
        openingUrl = true;
        Visit.IsEnabled = false;
        try { await panel.Targets.Open(this, address, TargetAction.Browser,
            () => !closed && preview == source && !stale && !showBytes); }
        catch (Exception)
        {
            if (!closed && preview == source && !showBytes) Status.Text = "无法在默认浏览器中打开，可以复制网址后再试。";
        }
        finally { openingUrl = false; Visit.IsEnabled = true; }
    }
}
