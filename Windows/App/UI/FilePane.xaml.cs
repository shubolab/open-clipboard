using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class FilePane : UserControl
{
    private string path = "";
    private FileContent kind;
    private string? expandedSummary;
    private CancellationTokenSource? request, copy;
    private int startPage;
    private readonly bool inspecting;
    internal event Action? PreviewChanged;
    private string pageInfo = "";
    internal bool EnabledForGroup { get; private set; }

    private MainWindow? panel;
    private Core.Clip? clip;
    private int slot = -1;
    internal bool SnapshotOnly { get; private set; }
    private bool HasSnapshot => panel != null && clip?.FileImages.Any(s => s.Index == slot) == true;
    internal FileSnapshot? Shown { get; private set; }

    internal FilePane(bool enabled, bool snapshotOnly, int resumePage = 0, bool inspecting = false)
    {
        InitializeComponent();
        startPage = resumePage;
        this.inspecting = inspecting;
        if (!inspecting) Pdf.CopyRequested += CopyPage;
        Pdf.Changed += () =>
        {
            copy?.Cancel();
            Status("", pageInfo);
        };
        EnabledForGroup = enabled;
        SnapshotOnly = snapshotOnly;
        Loaded += (_, _) => Render();
        Unloaded += (_, _) => Reset();
    }

    internal void Bind(MainWindow host, Core.Clip item)
    {
        panel = host;
        UpdateClip(item);
    }

    internal void UpdateClip(Core.Clip item)
    {
        bool reload = clip?.FileImages != item.FileImages;
        clip = item;
        if (reload && IsLoaded) Render(sameFile: true);
    }

    internal void Target(string value, int position)
    {
        if (path == value && slot == position) return;
        if (slot >= 0) { SnapshotOnly = false; startPage = 0; }
        slot = position;
        path = value;
        kind = FilePreview.Identify(path);
        string name = TargetList.FileName(value);
        int dot = name.LastIndexOf('.');
        string suffix = dot >= 0 && name.Length - dot is >= 2 and <= 8 ? name.Substring(dot + 1).ToUpperInvariant() : "文件";
        Extension.Text = suffix;
        Icon.Kind = kind switch { FileContent.Image => "Image", FileContent.Text or FileContent.Pdf => "Text", _ => "Files" };
        Render();
    }

    internal void Reset()
    {
        request?.Cancel();
        request = null;
        copy?.Cancel();
        Pdf.Reset();
        Shown = null;
        Picture.Source = null;
        Document.Clear();
        Document.Visibility = Visibility.Collapsed;
        PreviewChanged?.Invoke();
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        Badge.Visibility = ActualHeight >= 205 ? Visibility.Visible : Visibility.Collapsed;
        ContentArea.Visibility = ActualHeight >= 80 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTip();
    }

    private void UpdateTip()
    {
        Summary.ToolTip = Message.Visibility == Visibility.Visible ? Detail.Text : expandedSummary ?? Summary.Text;
    }

    private void Status(string text, string summary, string? complete = null)
    {
        expandedSummary = complete;
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Detail.Text = text;
        Summary.Text = summary;
        UpdateTip();
        PreviewChanged?.Invoke();
    }

    private async void Render(bool sameFile = false)
    {
        if (sameFile && Pdf.TiffPosition is int page) startPage = page;
        Reset();
        if (IsLoaded && !HasSnapshot) SnapshotOnly = false;
        Stored.Visibility = HasSnapshot ? Visibility.Visible : Visibility.Collapsed;
        Stored.Content = "查看快照";
        Stored.IsEnabled = true;
        Stored.ToolTip = "仅查看保存的图片，不读取原文件  F6";
        Toggle.Visibility = !inspecting && (kind != FileContent.Path || EnabledForGroup) ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Content = EnabledForGroup ? "停止预览" : SnapshotOnly ? "读取原图  F4" : "预览内容  F4";
        Toggle.ToolTip = EnabledForGroup ? "停止读取本组文件  F4" : "按需读取本机文件，组内翻页也会预览  F4";
        Refresh.Visibility = EnabledForGroup && kind != FileContent.Path ? Visibility.Visible : Visibility.Collapsed;
        Refresh.IsEnabled = false;
        if (!SnapshotOnly && kind == FileContent.Path)
        {
            Status(LocalFile.Candidate(path) ? "此类型暂不提供内容预览" : "只预览普通本机文件", "仅记录路径");
            return;
        }
        if (!SnapshotOnly && !EnabledForGroup)
        {
            if (HasSnapshot) Status("可查看复制时的图片，或按 F4 读取原文件", "已保留快照");
            else Status("开启后可随翻页预览本组本机文件",
                (kind switch { FileContent.Image => "图片", FileContent.Pdf => "PDF", _ => "文本" }) + "  ·  未读取");
            return;
        }
        if (!IsLoaded) return;
        Status(SnapshotOnly ? "正在读取图片快照…" : "正在读取本机文件…", "读取中");
        using var source = request = new CancellationTokenSource();
        try
        {
            FilePreview? result = null;
            if (!SnapshotOnly)
            {
                try { result = await FilePreview.Load(path, source.Token); }
                catch (Exception e) when (HasSnapshot && e is FileNotFoundException or DirectoryNotFoundException)
                {
                    // An explicit group preview can fall back to the retained
                    // bytes for this page. Never materialize sibling images.
                }
            }
            if (request != source || !IsLoaded) return;
            string prefix = "";
            if (result == null)
            {
                Stored.IsEnabled = false;
                var token = source.Token;
                var image = await panel!.ReadSnapshot(clip!, slot, token);
                result = await Task.Run(() => FilePreview.RenderImage(image.Bytes, token, image.Format == "SVG"), token);
                if (request != source || !IsLoaded) return;
                Shown = image;
                Stored.Content = "另存快照";
                Stored.ToolTip = "按原格式保存这张快照  F6";
                prefix = SnapshotOnly ? "快照  ·  " : "快照 · 原图缺失  ·  ";
            }
            else if (HasSnapshot) prefix = "原图  ·  ";
            string summary = prefix + result.Description + "  ·  " + DatabaseRow.Size(result.Size);
            string compact = Shown == null ? summary :
                prefix + result.Description.Substring(result.Description.LastIndexOf('·') + 1).Trim();
            Status("", compact, summary);
            Picture.Source = result.Image;
            if (result.PdfBytes != null || result.Tiff != null)
            {
                pageInfo = prefix + "PgUp / PgDn 翻页  ·  " + DatabaseRow.Size(result.Size);
                if (result.Tiff != null) Pdf.Open(result.Tiff, startPage);
                else Pdf.Open(result.PdfBytes!, startPage);
            }
            startPage = 0;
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
            if (request == source) { request = null; Refresh.IsEnabled = Stored.IsEnabled = true; PreviewChanged?.Invoke(); }
        }
    }

    private async void CopyPage(PageFrame frame)
    {
        if (copy != null || panel == null || Pdf.Current != frame) return;
        using var source = copy = new CancellationTokenSource();
        try
        {
            await panel.CopyInspection(frame.Picture, "", source.Token);
            if (!source.IsCancellationRequested) Status("", $"第 {frame.Page + 1} 页已复制为图片", pageInfo);
        }
        catch (Exception error)
        {
            if (!source.IsCancellationRequested) Status("", MainWindow.FailureMessage(error));
        }
        finally { if (copy == source) copy = null; }
    }

    internal void Switch()
    {
        if (kind == FileContent.Path && !EnabledForGroup) return;
        SnapshotOnly = false;
        EnabledForGroup = !EnabledForGroup;
        Render(sameFile: EnabledForGroup);
    }

    internal bool Handle(Key key, bool repeat)
    {
        if (key == Key.F4) { if (!repeat) Switch(); }
        else if (key == Key.F5 && EnabledForGroup) { if (!repeat) Reload(); }
        else if (key == Key.F6 && HasSnapshot) { if (!repeat && Stored.IsEnabled) ViewOrSave(); }
        else return false;
        return true;
    }

    private void ViewOrSave()
    {
        if (!HasSnapshot || !IsLoaded) return;
        if (Shown != null)
        {
            panel!.ExportSnapshot(Window.GetWindow(this), clip!, Shown);
            return;
        }
        SnapshotOnly = true;
        Render(sameFile: true);
    }

    private void Reload() { SnapshotOnly = false; Render(sameFile: true); }
    private void StoredClicked(object sender, RoutedEventArgs e) => ViewOrSave();
    private void ToggleClicked(object sender, RoutedEventArgs e) => Switch();
    private void RefreshClicked(object sender, RoutedEventArgs e) => Reload();
}
