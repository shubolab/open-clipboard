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
        string suffix = dot >= 0 && name.Length - dot is >= 2 and <= 8 ? name.Substring(dot + 1).ToUpperInvariant() : Words.File;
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
        Stored.Content = Words.Snapshot;
        Stored.IsEnabled = true;
        Stored.ToolTip = Words.ViewSnapshotTip;
        Toggle.Visibility = !inspecting && (kind != FileContent.Path || EnabledForGroup) ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Content = EnabledForGroup ? Words.StopPreview : SnapshotOnly ? Words.LoadOriginal : Words.PreviewFile;
        Toggle.ToolTip = EnabledForGroup ? Words.StopGroupRead : Words.LoadGroupHelp;
        Refresh.Visibility = EnabledForGroup && kind != FileContent.Path ? Visibility.Visible : Visibility.Collapsed;
        Refresh.IsEnabled = false;
        if (!SnapshotOnly && kind == FileContent.Path)
        {
            Status(LocalFile.Candidate(path) ? Words.UnsupportedPreview : Words.RegularFileOnly, Words.PathOnly);
            return;
        }
        if (!SnapshotOnly && !EnabledForGroup)
        {
            if (HasSnapshot) Status(Words.SnapshotHint, Words.SnapshotSaved);
            else Status(Words.BatchPreviewHelp,
                (kind switch { FileContent.Image => Words.Image, FileContent.Pdf => "PDF", _ => Words.Text }) + Words.Unread);
            return;
        }
        if (!IsLoaded) return;
        Status(SnapshotOnly ? Words.LoadingSnapshot : Words.LoadingFile, Words.Reading);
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
                Stored.Content = Words.SaveSnapshotAs;
                Stored.ToolTip = Words.SaveSnapshotTip;
                prefix = SnapshotOnly ? Words.SnapshotPrefix : Words.MissingSnapshotPrefix;
            }
            else if (HasSnapshot) prefix = Words.ImagePrefix;
            string summary = prefix + result.Description + "  ·  " + DatabaseRow.Size(result.Size);
            string compact = Shown == null ? summary :
                prefix + result.Description.Substring(result.Description.LastIndexOf('·') + 1).Trim();
            Status("", compact, summary);
            Picture.Source = result.Image;
            if (result.PdfBytes != null || result.Tiff != null)
            {
                pageInfo = prefix + Words.PageKeys + DatabaseRow.Size(result.Size);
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
                FileNotFoundException or DirectoryNotFoundException => Words.MissingFile,
                UnauthorizedAccessException => Words.AccessDenied,
                InvalidDataException invalid => invalid.Message,
                IOException => Words.FileBusy,
                _ => Words.CannotShowFile
            }, Words.NoPreview);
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
            if (!source.IsCancellationRequested) Status("", string.Format(Words.PageCopied, frame.Page + 1), pageInfo);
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
