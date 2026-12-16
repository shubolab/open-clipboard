using System;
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

    internal DiagnosticsPage(MainWindow panel, DiagnosticLog log)
    {
        this.panel = panel;
        this.log = log;
        snapshot = log.Take();
        InitializeComponent();
        Render("本机快照");
        Loaded += (_, _) => Scroll.Focus();
    }

    private void Render(string message)
    {
        confirming = false;
        Clear.Content = "清除变化";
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
        Render("已刷新");
    }

    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (saving) return;
        if (!confirming)
        {
            confirming = true;
            Clear.Content = "确认清除";
            Status.Text = "仅清除此页所列变化";
            return;
        }
        log.ClearThrough(snapshot);
        snapshot = log.Take();
        Render("已清除所列变化");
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
            string result = await panel.SaveDiagnosticReport(snapshot);
            if (IsLoaded) Render(result);
        }
        finally { saving = false; Save.IsEnabled = Refresh.IsEnabled = true; }
    }

    internal bool HandleKey(Key key, ModifierKeys mods, bool repeat)
    {
        if (key == Key.Escape && confirming) Render("已取消");
        else if (mods == ModifierKeys.None && key == Key.F5) { if (!repeat) Update(); }
        else if (mods == ModifierKeys.Control && key == Key.S) { if (!repeat) Export(); }
        else return false;
        return true;
    }
}
