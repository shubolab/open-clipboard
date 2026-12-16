using System;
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
    private static void CheckRichView(MainWindow panel, History history, SerialWorker worker, Action<string> render)
    {
        var entry = history.Get(history.Items.Single(c => c.HasFormatting).Id);
        var styled = StyledText.Read(entry);
        var row = new Row(entry.Item, [], DateTime.Now);
        panel.Detail(row, false);
        var page = (DetailPage)panel.Page.Content;
        WaitFor(() => page.RichBody.IsVisible, "formatted text preview default");
        render("rich-preview");
        var layout = new RichFlow.Layout(page.RichBody);
        Check(styled.Text == layout.Value.Text, "rich visual layout retains CRLF");
        Check(styled.SameAs(layout.Value), "preview reads back original styles, not theme adjustments");
        int index = styled.Text.IndexOf("速写本", StringComparison.Ordinal);
        layout.Select(page.RichBody, index, 3);
        Check(page.HasManualSelection && page.RichBody.Selection.Text == "速写本" &&
            RichFlow.Selection(page.RichBody, styled.Text.Length) == (index, 3), "rich selection maps to exact UTF-16 range");
        var pinned = panel.GetPreview(row, page);
        pinned.Left = pinned.Top = -24000;
        pinned.ShowActivated = pinned.ShowInTaskbar = false;
        pinned.Show();
        WaitFor(() => pinned.Detail.RichBody.Selection.Text == "速写本", "detach retains formatted selection");
        var display = pinned.Detail.RichBody;
        var original = display.Document;
        var runs = ((Paragraph)original.Blocks.FirstBlock).Inlines.OfType<Run>().ToArray();
        Run title = runs.First(r => r.Text == "旅行清单"), mark = runs.First(r => r.Text == "速写本");
        var ink = ((SolidColorBrush)title.Foreground).Color;
        var paper = ((SolidColorBrush)mark.Background).Color;
        Check(ink == Color.FromRgb(0x57, 0x48, 0xcc) && paper == Color.FromRgb(255, 235, 172), "light shows original colors");
        Theme.Apply("Dark");
        Pump();
        Check(((SolidColorBrush)title.Background).Color.A == 0 && ((SolidColorBrush)title.Foreground).Color != ink &&
            ((SolidColorBrush)mark.Background).Color != paper, "live dark preview removes neutral paper, tints highlights and corrects ink");
        Check(styled.SameAs(new RichFlow.Layout(display).Value) && display.Document == original &&
            display.Selection.Text == "速写本", "live appearance preserves original source, document and selection");
        PreviewColors.Configure(false);
        Pump();
        Check(((SolidColorBrush)title.Foreground).Color == ink && ((SolidColorBrush)mark.Background).Color == paper &&
            display.Selection.Text == "速写本", "original-color switch applies to open previews");
        PreviewColors.Configure(true);
        Theme.Apply("Light");
        Pump();
        Check(((SolidColorBrush)title.Foreground).Color == ink && ((SolidColorBrush)mark.Background).Color == paper &&
            styled.SameAs(new RichFlow.Layout(display).Value), "light restores source from the model");
        pinned.Close();
        page.OpenFind();
        Check(page.FindBox.Text == "速写本" && page.RichBody.IsVisible && page.HasManualSelection &&
            page.FindStatus.Text == "1/1", "find in formatted content seeds the selected text without changing view");
        page.FindBox.Text = "电";
        Pump();
        Check(page.RichBody.Selection.Text == "电" && !page.HasManualSelection && page.FindBox.IsKeyboardFocused &&
            page.FindStatus.Text == "1/2", "rich find highlights current result without hijacking copy");
        render("rich-find");
        Check(page.Highlights.Count == 2 && page.Highlights.Drawn == 2, "both visible results have matching geometry");
        page.Jump(false);
        Check(page.FindStatus.Text == "2/2", "find next in place");
        page.Jump(false);
        Check(page.FindStatus.Text == "1/2", "rich find wraps");
        page.Jump(true);
        Check(page.FindStatus.Text == "2/2", "rich find wraps backward");
        int second = styled.Text.LastIndexOf('电');
        Check(RichFlow.Selection(page.RichBody, styled.Text.Length) == (second, 1) &&
            styled.SameAs(new RichFlow.Layout(page.RichBody).Value), "search decoration stays outside the formatted document");
        page.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Check(page.Body.IsVisible && page.FindBar.IsVisible && page.Body.SelectionStart == second &&
            !page.HasManualSelection && page.Highlights.Drawn == 2, "plain view retains search position and marks");
        render("rich-find-plain");
        page.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(page.RichBody.IsVisible && page.FindBar.IsVisible && page.FindStatus.Text == "2/2", "switch back to rich preview");
        page.FindBox.Text = "、速写本";
        Check(page.RichBody.Selection.Text == "、速写本", "matches spanning multiple style runs");
        page.FindBox.Text = "不存在";
        Check(page.Highlights.Count == 0 && page.RichBody.Selection.IsEmpty && page.FindStatus.Text == "无匹配",
            "clears stale rich results");
        panel.ShowHistory();
        Theme.Apply("Dark");
        panel.Detail(row, false);
        page = (DetailPage)panel.Page.Content;
        WaitFor(() => page.RichBody.IsVisible, "dark formatted text preview");
        render("rich-dark");
        Check(styled.SameAs(new RichFlow.Layout(page.RichBody).Value), "dark theme never changes stored colors");
        panel.ShowHistory();
        panel.Detail(new Row(entry.Item, ["清单", "速写本"], DateTime.Now), false);
        page = (DetailPage)panel.Page.Content;
        WaitFor(() => page.ViewChoice.IsVisible, "history search loads formatted content");
        render("rich-auto");
        Check(page.RichBody.IsVisible && page.RichBody.Selection.Text == "清单",
            $"history search arrives with rich rendering {page.RichBody.IsVisible}, {page.HasManualSelection}, [{page.RichBody.Selection.Text}] [{page.Body.SelectedText}]");
        Check(page.Matches.IsVisible && !page.HasManualSelection, "history result preserves full-item copy");
        page.Jump(false);
        render("rich-matches");
        Check(page.RichBody.Selection.Text == "速写本" && page.Highlights.Drawn == 2, "multiple search terms kept on dark canvas");
        page.Jump(true);
        Check(page.RichBody.Selection.Text == "清单", "reverse search on the same document");
        panel.ShowHistory();
        panel.Search.Text = "清单 速写本";
        WaitFor(() => panel.List.Items.Count == 1 && ((Row)panel.List.Items[0]).Clip.Id == entry.Item.Id, "filtered styled card");
        var card = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
        var caption = (CaptionBlock)card.Template.FindName("Caption", card);
        WaitFor(() => caption.Inlines.OfType<Run>().Any(r => r.Text == "清单" && r.FontWeight == FontWeights.Bold &&
            r.Background != null), "filtered card keeps emphasis under search highlight");
        render("rich-search");
        panel.Search.Clear();
        Pump();
        Theme.Apply("Light");

        var lines = new StyledText.Builder();
        lines.Add("开头🌿\n" + string.Concat(Enumerable.Repeat("海边散步，听浪声。\n", 300)), new LetterStyle { Ink = 0x186565 });
        lines.Add("尾声🌿", new LetterStyle { Bold = true });
        var longItem = worker.Run(() => history.Add(lines.Build().Encode("Photos"))).Result;
        panel.Detail(new Row(longItem, ["尾声🌿"], DateTime.Now), false);
        page = (DetailPage)panel.Page.Content;
        WaitFor(() => page.RichBody.IsVisible && page.RichBody.VerticalOffset > 500, "rich result scrolls into view");
        render("rich-end");
        Check(page.RichBody.Selection.Text == "尾声🌿" && page.Highlights.Drawn == 1,
            "LF input normalizes before finding emoji and scrolling to the final paragraph");
        page.OpenFind();
        page.FindBox.Text = "散步";
        WaitFor(() => page.RichBody.VerticalOffset < 60 && page.FindStatus.Text == "1/300", "find jumps back to first visible line");
        page.Jump(true);
        WaitFor(() => page.RichBody.VerticalOffset > 500 && page.FindStatus.Text == "300/300", "backward wraps to end");
        render("rich-many");
        Check(page.Highlights.Drawn > 4 && page.Highlights.Drawn < 80, "only marks within viewport are painted after scrolling");
        panel.ShowHistory();
        worker.Run(() => history.Delete(longItem.Id)).Wait();

        var box = new RichTextBox();
        var block = new Paragraph(new Run("A🌿"));
        block.Inlines.Add(new LineBreak());
        block.Inlines.Add(new Run("B"));
        box.Document = new FlowDocument(block);
        box.Document.Blocks.Add(new Paragraph(new Run("C")));
        var map = new RichFlow.Layout(box);
        Check(map.Value.Text == "A🌿\r\nB\r\nC", "paragraphs and line breaks use CRLF");
        map.Select(box, 5, 4);
        Check(box.Selection.Text == "B\r\nC", "selection through paragraph boundary");
        CheckAdaptiveColors();
    }

    private static void CheckAdaptiveColors()
    {
        static double Channel(int value)
        {
            double s = (value & 255) / 255.0;
            return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
        }
        static double L(int rgb) => .2126 * Channel(rgb >> 16) + .7152 * Channel(rgb >> 8) + .0722 * Channel(rgb) + .05;
        static double Ratio(int a, int b) => Math.Max(L(a), L(b)) / Math.Min(L(a), L(b));
        var random = new Random(4211);
        for (int i = 0; i < 65536; i++)
        {
            int paper = i < 256 ? i * 0x010101 : random.Next(0x1000000);
            int ink = i < 256 ? paper : random.Next(0x1000000);
            int corrected = PreviewColors.Readable(ink, paper);
            if (Ratio(corrected, paper) < 4.5 || Ratio(ink, paper) >= 4.5 && ink != corrected)
                throw new InvalidOperationException($"Contrast regression {ink:X6}/{paper:X6} => {corrected:X6}");
        }
        Check(PreviewColors.DarkPaper(0xEFEFEF, 0x232530) == null &&
            PreviewColors.DarkPaper(0x1D2230, 0x232530) == 0x1D2230 &&
            PreviewColors.DarkPaper(0xFFEE77, 0x232530) is not (null or 0xFFEE77),
            "adapt only light paper and correct 65,536 ink pairs to 4.5:1");
        var sample = new StyledText.Builder();
        var code = new LetterStyle { Face = TypefaceKind.Mono, Paper = 0xFBF3CC, Ink = 0x463E20 };
        sample.Add("let", code);
        sample.Add(" ");
        sample.Add("item", code);
        var card = new CaptionBlock { HistoryCard = true };
        PreviewColors.Bind(card, card.Inlines, sample.Build());
        Check(card.Paper != null && ((SolidColorBrush)card.Inlines.FirstInline.Background).Color.A == 0,
            "a uniform code background extends over the caption");
        sample.Add(" mixed");
        Check(PreviewColors.UniformPaper(sample.Build()) == null, "partial highlights stay on their text");
        PreviewColors.Clear(card);
        Check(card.Paper == null, "recycled card drops its canvas");
        var scrolling = new RichTextBox { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Visible };
        var host = new Window { Content = scrolling, Width = 350, Height = 180, Left = -23000, Top = -23000,
            ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var lines = new StyledText.Builder();
            lines.Add(string.Join("\r\n", Enumerable.Repeat("green 🌿", 400)), code);
            RichFlow.Show(scrolling, lines.Build());
            host.Show();
            Pump();
            scrolling.ScrollToVerticalOffset(480);
            Pump();
            double offset = scrolling.VerticalOffset;
            Theme.Apply("Dark");
            Pump();
            Check(offset > 200 && Math.Abs(scrolling.VerticalOffset - offset) < 1, "dark adjustment keeps the scrolled viewport");
        }
        finally { host.Close(); Theme.Apply("Light"); }
    }
}
