using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
    }
}
