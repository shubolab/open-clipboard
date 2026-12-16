using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static bool CaptionFits(TextBlock label)
    {
        // Measure the actual runs with no clipping or ellipsis to detect
        // matches present in accessibility text but outside the rendered line.
        var full = new TextBlock
        {
            FontFamily = label.FontFamily, FontWeight = label.FontWeight, FontStyle = label.FontStyle, FontSize = label.FontSize,
            LineHeight = label.LineHeight, LineStackingStrategy = label.LineStackingStrategy, TextWrapping = label.TextWrapping,
            Language = label.Language
        };
        TextOptions.SetTextFormattingMode(full, TextOptions.GetTextFormattingMode(label));
        foreach (var run in label.Inlines.OfType<Run>())
            full.Inlines.Add(new Run(run.Text) { FontFamily = run.FontFamily, FontWeight = run.FontWeight,
                FontStyle = run.FontStyle, FontSize = run.FontSize });
        full.Measure(new Size(label.ActualWidth, double.PositiveInfinity));
        return full.DesiredSize.Height <= label.MaxHeight + .1 &&
            (label.TextWrapping != TextWrapping.NoWrap ||
             UnwrappedWidth() <= label.ActualWidth + .1);

        double UnwrappedWidth()
        {
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return full.DesiredSize.Width;
        }
    }

    private static void CheckSearchCaptions(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        Theme.Apply("Light");
        Check(CaptionLayout.Marks(new string('a', 100), ["a"]).Count() == 32, "bounded highlights");
        Check(CaptionLayout.Marks("no", Enumerable.Range(1, 16).Select(x => x.ToString()).Concat(["no"]).ToArray()).Count() == 0,
            "only first 16 words are painted");
        Check(CaptionLayout.Marks("cafe\u0301", ["cafe"]).Single().Length == 5, "keep the diacritic with its letter");
        Check(CaptionLayout.Marks("re\u0301sume\u0301 2", ["resume"]).Single() == (0, 8) &&
            CaptionLayout.Marks("résumé!", ["re\u0301sume\u0301"]).Single() == (0, 6), "mid-word diacritics and punctuation boundaries");
        foreach (string atom in new[] { "👩🏽‍💻", "🏳️‍🌈", "✍️", "👨‍👩‍👧‍👦", "🇨🇳", "e\u0301" })
        {
            var sample = StyledText.Plain(string.Concat(Enumerable.Repeat(atom, 34)) + "港口" + atom + "行李" + atom + "车票");
            var large = new Row(Text(new string('x', 249) + atom + new string('z', 100)).Item, [], DateTime.Now);
            Check(large.Caption.Replace(atom, "").All(c => c is 'x' or '…'), "initial excerpt edge preserves " + atom);
            for (int i = 6; i < 45; i += 2)
            {
                var trimmed = CaptionLayout.Select(sample, ["港口"], part => part.Text.Length <= i);
                Check(trimmed.Text.Contains("港口") &&
                    trimmed.Text.Replace(atom, "").All(c => "港口行李车票…".Contains(c)), "do not split " + atom);
            }
        }
        const string head = "清晨从车站出发，沿着老街一路往南，穿过红色的拱桥，就能看到";
        const string focus = "湖畔";
        const string note = "的咖啡馆。二楼的窗边位子能看见整片湖面。";
        const string title = "十二月周末散步路线和摄影时间表 · 第一站集合地点、用餐地点与沿途的注意事项";
        const string prose = "出发前记得给相机充好电，在地图上标出集合地点，到湖畔等日出。";
        var html = FormattedHtml(head + "<b>湖畔</b><i>的咖啡馆。</i>" + note.Substring(5));
        using var store = History.Demo([]);
        var rich = store.Add(Entry.FromText(head + focus + note, "chrome", html, null));
        store.Rename(rich.Id, title);
        var narrow = store.Add(Text(prose));
        var url = store.Add(Text("https://example.org/journal/december/walking/2026/湖畔/冬日"));
        var tagged = store.Add(Text("早上八点见，带上水和相机。"));
        store.Rename(tagged.Id, title + " · 湖畔手记");
        var shortLine = store.Add(Text("湖畔的日落时间是 17:26"));
        var longNote = store.Add(Text("车站时刻表和沿途步行指南，请在周日前确认返程车次。" + new string('春', 250000) + head + focus + note));
        var app = Application.Current;
        var previous = app.MainWindow;
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false,
            Left = -23100, Top = -23100, Width = 366, Height = 744, ShowActivated = false
        };
        app.MainWindow = panel;
        try
        {
            panel.Show();
            panel.Search.Text = focus;
            WaitFor(() => panel.List.Items.Count == 6 && panel.List.Items.Cast<Row>().All(r => r.Terms.Contains(focus)), "matched text and titles");
            CaptionBlock Caption(Clip clip)
            {
                var row = panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == clip.Id);
                var item = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(row);
                return (CaptionBlock)item.Template.FindName("Caption", item);
            }
            void Cards(ViewMode mode, string shot)
            {
                panel.SwitchView(mode);
                WaitFor(() => panel.CurrentView == mode && panel.List.Items.Count == 6 && panel.List.IsHitTestVisible,
                    "loaded " + mode);
                Pump();
                panel.UpdateLayout();
                WaitFor(() => Caption(rich).Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeights.Bold),
                    "formatted search caption");
                RenderExample(panel, shot, screenshots);
                foreach (var item in new[] { rich, narrow, url, tagged, shortLine, longNote })
                {
                    var label = Caption(item);
                    Check(label.Text.Contains(focus) && label.Inlines.OfType<Run>().Any(r => r.Text.Contains(focus) && r.Background != null),
                        "keyword visible in " + mode);
                    if (mode == ViewMode.Grid)
                    {
                        var run = label.Inlines.OfType<Run>().First(r => r.Text.Contains(focus));
                        var start = run.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                        var end = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                        Check(!start.IsEmpty && !end.IsEmpty && Math.Abs(start.Y - end.Y) < label.LineHeight / 2 &&
                            end.Top < label.ActualHeight, "short grid match stays on one visible line");
                    }
                    Check(!label.Text.StartsWith("…，") && CaptionFits(label), $"caption fits {mode}, width={label.ActualWidth}: {label.Text}");
                }
                Check(Caption(rich).Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeights.Bold && r.Text.Contains(focus)),
                    "style preserved around a trimmed match");
                Check(Caption(shortLine).Text == shortLine.Text, "keep natural short captions");
            }
            Cards(ViewMode.Compact, "search-compact");
            Cards(ViewMode.Rich, "search-rich");
            Cards(ViewMode.Grid, "search-grid");
            panel.SwitchView(ViewMode.Rich);
            panel.Search.Text = "车站 湖畔";
            WaitFor(() => panel.List.Items.Count == 2 && panel.List.IsHitTestVisible, "two widely spaced hits");
            void Verify(Clip clip)
            {
                var result = Caption(clip);
                Check(CaptionFits(result) && result.Text.Contains("车站") && result.Text.Contains(focus) &&
                    result.Inlines.OfType<Run>().Count(r => r.Background != null) >= 2, "match both terms in " + result.Text);
            }
            WaitFor(() => Caption(rich).Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeights.Bold),
                "rich styles loaded in multi-word result");
            RenderExample(panel, "search-two", screenshots);
            Verify(longNote);
            Verify(rich);
            panel.Width = 1120;
            RenderExample(panel, "search-wide", screenshots);
            Check(Caption(rich).Text == title + "  ·  " + rich.Text, "wide caption restores complete title and body");
            Verify(longNote);
            panel.Width = 366;
            panel.SwitchView(ViewMode.Compact);
            Pump();
            Verify(longNote);
            Verify(rich);
            panel.Search.Text = focus;
            WaitFor(() => panel.List.Items.Count == 6 && panel.List.IsHitTestVisible, "switch back to original search");
            WaitFor(() => Caption(rich).Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeights.Bold), "rich caption after filter");
            foreach (string color in new[] { "Light", "Dark" })
            {
                Theme.Apply(color);
                Pump();
                foreach (var item in new[] { rich, url, narrow })
                {
                    var run = Caption(item).Inlines.OfType<Run>().Single(r => r.Text == focus);
                    int Rgb(Brush brush)
                    {
                        var c = ((SolidColorBrush)brush).Color;
                        return (c.R << 16) | (c.G << 8) | c.B;
                    }
                    Check(run.Foreground == app.Resources["HighlightInk"] && run.Background == app.Resources["Highlight"] &&
                        PreviewColors.Readable(Rgb(run.Foreground), Rgb(run.Background)) == Rgb(run.Foreground),
                        color + " match ink has 4.5:1 contrast, including links and formatted runs");
                }
            }
            RenderExample(panel, "search-dark", screenshots);
            foreach (double width in new[] { 440, 556, 642, 760, 521, 366 })
            {
                panel.Width = width;
                Pump();
                Check(CaptionFits(Caption(rich)) && Caption(rich).Text.Contains(focus) &&
                    Caption(narrow).Text.Contains(focus), $"resized to {width}");
            }
            panel.Search.Clear();
            Pump();
            Check(Caption(rich).Text.StartsWith(title) && Caption(rich).ToolTip == null &&
                store.Get(longNote.Id).Item.Text == longNote.Text && store.Get(rich.Id).Attachment!.SequenceEqual(TextFormats.Pack(html, null)!),
                "clearing search restores normal content and metadata, backing records unchanged");
            Theme.Apply("Light");
        }
        finally
        {
            app.MainWindow = previous;
            panel.Disconnect();
            panel.Close();
        }
    }
}
