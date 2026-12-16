using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    internal DocumentPages? Pdf { get; private set; }
    private int firstPage;
    private CancellationTokenSource? documentRead, pageCopy;

    private void SetDocument(Core.Clip item, int page)
    {
        firstPage = page;
        Body.Visibility = Visibility.Collapsed;
        PdfCard.Visibility = Visibility.Visible;
        Pdf = new DocumentPages();
        Length.Text = "PDF  ·  " + DatabaseRow.Size(item.Cost);
        Export.ToolTip = Words.SavePdfTip;
        Commit.ToolTip = CopyRecord.ToolTip = Words.CopyPdf;
        DocumentNotice(Words.ReadingPdf);
    }

    private void DocumentNotice(string text)
    {
        var label = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        PdfCard.Child = label;
    }

    private void BindDocument(MainWindow panel, Core.Clip item)
    {
        var view = Pdf!;
        Loaded += async (_, _) =>
        {
            documentRead?.Cancel();
            using var reading = documentRead = new CancellationTokenSource();
            try
            {
                var bytes = await panel.LoadPdf(item, reading.Token);
                if (documentRead != reading || !IsLoaded) return;
                PdfCard.Child = view;
                view.Open(bytes, firstPage);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (documentRead == reading && IsLoaded) DocumentNotice(MainWindow.FailureMessage(error));
            }
            finally { if (documentRead == reading) documentRead = null; }
        };
        Unloaded += (_, _) =>
        {
            documentRead?.Cancel();
            pageCopy?.Cancel();
            view.Reset();
        };
        view.Changed += () =>
        {
            firstPage = view.Position;
            pageCopy?.Cancel();
            Length.Text = "PDF  ·  " + DatabaseRow.Size(item.Cost);
        };
        view.CopyRequested += async frame =>
        {
            if (!IsLoaded || pageCopy != null || view.Current != frame) return;
            using var copying = pageCopy = new CancellationTokenSource();
            try
            {
                await panel.CopyInspection(frame.Picture, "", copying.Token);
                if (!copying.IsCancellationRequested) Length.Text = string.Format(Words.CopiedPage, frame.Page + 1);
            }
            catch (Exception error)
            {
                if (!copying.IsCancellationRequested) Length.Text = MainWindow.FailureMessage(error);
            }
            finally { if (pageCopy == copying) pageCopy = null; }
        };
    }
}
