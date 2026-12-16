using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DiagnosticsPage : UserControl
{
    private readonly MainWindow panel;
    private readonly DiagnosticLog log;
    private DiagnosticLog.Snapshot snapshot;
    private bool confirming, saving;
    private string? exported;
    private CancellationTokenSource? sharing;

    internal DiagnosticsPage(MainWindow panel, DiagnosticLog log)
    {
        this.panel = panel;
        this.log = log;
        snapshot = log.Take();
        InitializeComponent();
        Render(Words.LocalSnapshot);
        Loaded += (_, _) => Scroll.Focus();
        Unloaded += (_, _) => sharing?.Cancel();
    }

    private void Render(string message)
    {
        confirming = false;
        exported = null;
        AfterExport.Visibility = Visibility.Collapsed;
        Refresh.Visibility = Save.Visibility = Visibility.Visible;
        Clear.Content = Words.ClearChanges;
        Clear.IsEnabled = snapshot.Events.Count > 0;
        Status.Text = message;
        Rows.Children.Clear();
        foreach (var (name, value) in snapshot.Rows)
        {
            if (Rows.Children.Count > 0) Rows.Children.Add(new Border { Style = (Style)FindResource("SeparatorLine") });
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(ForegroundProperty, "Secondary");
            row.Children.Add(label);
            row.Children.Add(new TextBlock
            {
                Text = value, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right, Margin = new Thickness(10, 0, 0, 0), FontWeight = FontWeights.SemiBold
            });
            Rows.Children.Add(row);
        }
        Count.Text = $"{snapshot.Events.Count} / 100";
        Changes.Text = snapshot.EventText;
        Changes.ScrollToHome();
    }

    private void Update()
    {
        if (saving) return;
        snapshot = log.Take();
        Render(Words.Refreshed);
    }

    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (saving) return;
        if (!confirming)
        {
            confirming = true;
            Clear.Content = Words.ConfirmClear;
            Status.Text = Words.ClearShown;
            return;
        }
        log.ClearThrough(snapshot);
        snapshot = log.Take();
        Render(Words.ClearedChanges);
    }

    private void RefreshClicked(object sender, RoutedEventArgs e) => Update();
    private void SaveClicked(object sender, RoutedEventArgs e) => Export();

    private async void Export()
    {
        if (saving) return;
        saving = true;
        Save.IsEnabled = Refresh.IsEnabled = Clear.IsEnabled = false;
        try
        {
            var result = await panel.SaveDiagnosticReport(snapshot);
            if (!IsLoaded) return;
            Render(result.Message);
            if (result.Path != null) ShowExport(result.Path);
        }
        finally { saving = false; Save.IsEnabled = Refresh.IsEnabled = true; }
    }

    internal void ShowExport(string path)
    {
        exported = path;
        Status.Text = Words.ReportExported;
        Save.Visibility = Refresh.Visibility = Visibility.Collapsed;
        AfterExport.Visibility = Visibility.Visible;
        Clear.IsEnabled = false;
        Done.Focus();
    }

    private void DoneClicked(object sender, RoutedEventArgs e)
    {
        if (saving) return;
        Render(Words.ReportExported);
        Scroll.Focus();
    }

    private async void ShareClicked(object sender, RoutedEventArgs e)
    {
        if (saving || exported == null || !IsLoaded) return;
        using var cancel = sharing = new CancellationTokenSource();
        var path = exported;
        var displayed = snapshot;
        saving = true;
        ShareReport.IsEnabled = Done.IsEnabled = false;
        bool verified = false;
        try
        {
            var package = await Task.Run(() => SharePackage.Report(displayed, path, cancel.Token), cancel.Token);
            verified = true;
            if (!IsLoaded || path != exported || cancel.IsCancellationRequested) return;
            await SharePicker.Open(panel, package);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (IsLoaded && !cancel.IsCancellationRequested)
            {
                if (verified) Status.Text = Words.ShareUnavailable;
                else Render(Words.VerifyReport);
            }
        }
        finally
        {
            saving = false;
            sharing = null;
            ShareReport.IsEnabled = Done.IsEnabled = true;
        }
    }

    internal bool HandleKey(Key key, ModifierKeys mods, bool repeat)
    {
        if (key == Key.Escape && sharing != null) sharing.Cancel();
        else if (key == Key.Escape && exported != null) DoneClicked(this, new RoutedEventArgs());
        else if (key == Key.Escape && confirming) Render(Words.Cancelled);
        else if (mods == ModifierKeys.None && key == Key.F5) { if (!repeat) Update(); }
        else if (mods == ModifierKeys.Control && key == Key.S) { if (!repeat) Export(); }
        else return false;
        return true;
    }
}
