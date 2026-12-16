using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class FilePane : UserControl
{
    private string path = "";
    private FileContent kind;
    private CancellationTokenSource? request;
    internal bool EnabledForGroup { get; private set; }

    internal FilePane(bool enabled)
    {
        InitializeComponent();
        EnabledForGroup = enabled;
        Loaded += (_, _) => Render();
        Unloaded += (_, _) => Reset();
    }

    internal void Target(string value)
    {
        if (path == value) return;
        path = value;
        kind = FilePreview.Identify(path);
        string name = TargetList.FileName(value);
        int dot = name.LastIndexOf('.');
        string suffix = dot >= 0 && name.Length - dot is >= 2 and <= 8 ? name.Substring(dot + 1).ToUpperInvariant() : "文件";
        Extension.Text = suffix;
        Icon.Kind = kind switch { FileContent.Image => "Image", FileContent.Text => "Text", _ => "Files" };
        Render();
    }

    private void Reset()
    {
        request?.Cancel();
        request = null;
        Picture.Source = null;
        Document.Clear();
        Document.Visibility = Visibility.Collapsed;
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        Badge.Visibility = ActualHeight >= 205 ? Visibility.Visible : Visibility.Collapsed;
        ContentArea.Visibility = ActualHeight >= 80 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTip();
    }

    private void UpdateTip()
    {
        Summary.ToolTip = Message.Visibility == Visibility.Visible ? Detail.Text : Summary.Text;
    }

    private void Status(string text, string summary)
    {
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Detail.Text = text;
        Summary.Text = summary;
        UpdateTip();
    }

    private async void Render()
    {
        Reset();
        Toggle.Visibility = kind != FileContent.Path || EnabledForGroup ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Content = EnabledForGroup ? "停止预览" : "预览内容  F4";
        Toggle.ToolTip = EnabledForGroup ? "停止读取本组文件  F4" : "按需读取本机文件，组内翻页也会预览  F4";
        Refresh.Visibility = EnabledForGroup && kind != FileContent.Path ? Visibility.Visible : Visibility.Collapsed;
        Refresh.IsEnabled = false;
        if (kind == FileContent.Path)
        {
            Status(LocalFile.Candidate(path) ? "此类型暂不提供内容预览" : "只预览普通本机文件", "仅记录路径");
            return;
        }
        if (!EnabledForGroup)
        {
            Status("开启后可随翻页预览本组本机文件", kind == FileContent.Image ? "图片  ·  未读取" : "文本  ·  未读取");
            return;
        }
        if (!IsLoaded) return;
        Status("正在读取本机文件…", "读取中");
        using var source = request = new CancellationTokenSource();
        try
        {
            var result = await FilePreview.Load(path, source.Token);
            if (request != source || !IsLoaded) return;
            Status("", result.Description + "  ·  " + DatabaseRow.Size(result.Size));
            Picture.Source = result.Image;
            if (result.Text != null)
            {
                Document.Text = result.Text;
                Document.Select(0, 0);
                Document.ScrollToHome();
                Document.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request == source && IsLoaded) Status(error switch
            {
                FileNotFoundException or DirectoryNotFoundException => "未找到原文件，仍可复制路径",
                UnauthorizedAccessException => "没有权限读取此文件",
                InvalidDataException invalid => invalid.Message,
                IOException => "无法读取文件，请检查是否被占用",
                _ => "无法显示此文件的内容"
            }, "预览不可用");
        }
        finally
        {
            if (request == source) { request = null; Refresh.IsEnabled = true; }
        }
    }

    internal void Switch()
    {
        if (kind == FileContent.Path && !EnabledForGroup) return;
        EnabledForGroup = !EnabledForGroup;
        Render();
    }

    internal bool Handle(Key key, bool repeat)
    {
        if (key == Key.F4) { if (!repeat) Switch(); }
        else if (key == Key.F5 && EnabledForGroup) { if (!repeat) Render(); }
        else return false;
        return true;
    }

    private void ToggleClicked(object sender, RoutedEventArgs e) => Switch();
    private void RefreshClicked(object sender, RoutedEventArgs e) => Render();
}
