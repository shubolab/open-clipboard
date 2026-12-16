using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckRichView(MainWindow panel, History history, Action<string> render)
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
        Check(page.FindBox.Text == "速写本" && page.Body.IsVisible, "find in formatted content seeds the selected text");
        page.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(page.RichBody.IsVisible && !page.FindBar.IsVisible, "switch back to rich preview");
        panel.ShowHistory();
        Theme.Apply("Dark");
        panel.Detail(row, false);
        page = (DetailPage)panel.Page.Content;
        WaitFor(() => page.RichBody.IsVisible, "dark formatted text preview");
        render("rich-dark");
        Check(styled.SameAs(new RichFlow.Layout(page.RichBody).Value), "dark theme never changes stored colors");
        panel.ShowHistory();
        Theme.Apply("Light");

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
