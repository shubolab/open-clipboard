using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Private to one visible reader. The history-card style cache must never
// retain full resolution attachments or decoded presentation bitmaps.
internal sealed class InlinePreview
{
    internal InlineDocument Document { get; }
    internal readonly List<InlineUIContainer> Figures = [];
    private readonly BitmapSource[] pictures;

    internal InlinePreview(InlineDocument document, CancellationToken token)
    {
        Document = document;
        pictures = new BitmapSource[document.Count];
        // Cap thumbnail area across a long selection. Individual originals
        // are kept separately for copying without a display-size conversion.
        int edge = Math.Min(560, (int)Math.Sqrt(4_000_000d / Math.Max(1, pictures.Length)));
        for (int i = 0; i < pictures.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            pictures[i] = Pictures.Decode(document.Images[i].Png, edge);
        }
    }

    internal void Render(InlineCollection target, Action<StyledText, bool> append)
    {
        int start = 0;
        Figures.Clear();
        for (int i = 0; i < pictures.Length; i++)
        {
            var entry = Document.Images[i];
            if (entry.Start > start) append(Document.Value.Slice(start, entry.Start - start), false);
            var item = new Presentation(entry, pictures[i], i);
            var figure = new InlineUIContainer(item.View()) { Tag = item, BaselineAlignment = BaselineAlignment.Center };
            Figures.Add(figure);
            target.Add(figure);
            start = entry.Start + entry.Length;
        }
        if (start < Document.Value.Text.Length) append(Document.Value.Slice(start, Document.Value.Text.Length - start), false);
    }

    internal sealed class Presentation(InlinePicture picture, BitmapSource bitmap, int index)
    {
        internal InlinePicture Picture { get; } = picture;

        internal Image View()
        {
            var view = new Image
            {
                Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                MaxHeight = 168, MaxWidth = 288, Margin = new Thickness(1, 6, 1, 6),
                IsHitTestVisible = false, Focusable = false
            };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            string size = string.Format(Words.Pixels, Picture.Width, Picture.Height);
            string? label = TitleResponse.Clean(Picture.Alt);
            AutomationProperties.SetName(view, label == null ? size : label + " · " + size);
            AutomationProperties.SetAutomationId(view, "InlineImage" + (index + 1));
            return view;
        }
    }

    // WPF reconstructs some embedded UI elements as empty Grid placeholders
    // when undoing a deletion. Populating the placeholder leaves the text tree
    // and native redo stack unchanged. Use only our own frozen thumbnail.
    internal static void RestoreViews(RichTextBox editor)
    {
        for (var p = editor.Document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                p.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer
                { Tag: Presentation item, Child: Grid { Children.Count: 0 } grid })
                grid.Children.Add(item.View());
    }

    internal void Place(int i, TextPointer position)
    {
        // An end pointer on a TextRange can expand to include an image
        // just inserted after it. Delete only the single placeholder in
        // this run, never an adjacent InlineUIContainer.
        var marker = new char[1];
        if (position.GetTextInRun(LogicalDirection.Forward, marker, 0, 1) != 1 ||
            marker[0] != '\uFFFC' || position.DeleteTextInRun(1) != 1)
            throw new System.IO.InvalidDataException(Words.ImageSaveFailed);
        var item = new Presentation(Document.Images[i], pictures[i], i);
        _ = new InlineUIContainer(item.View(), position)
        {
            BaselineAlignment = BaselineAlignment.Center, Tag = item
        };
    }

    internal void Fit(double viewport)
    {
        double width = Math.Max(72, Math.Min(288, viewport - 54));
        foreach (var figure in Figures) ((Image)figure.Child).MaxWidth = width;
    }

    private static bool Contains(TextSelection selection, InlineUIContainer figure) =>
        selection.Start.CompareTo(figure.ContentStart) <= 0 && selection.End.CompareTo(figure.ContentEnd) >= 0;

    // A picture may have no text counterpart. Preserve endpoint pictures
    // separately across a detach, suspension or round trip to plain text.
    internal (int First, int Last)? Endpoints(TextSelection selection)
    {
        if (selection.IsEmpty) return null;
        int first = Figures.FindIndex(f => Contains(selection, f));
        return first < 0 ? null : (first, Figures.FindLastIndex(f => Contains(selection, f)));
    }

    internal void Restore(TextSelection selection, int first, int last)
    {
        if (first < 0 || last < first || last >= Figures.Count) return;
        var start = Figures[first].ElementStart;
        var end = Figures[last].ElementEnd;
        bool empty = selection.IsEmpty;
        selection.Select(empty || selection.Start.CompareTo(start) > 0 ? start : selection.Start,
            empty || selection.End.CompareTo(end) < 0 ? end : selection.End);
    }

    internal InlineDocument Selected(RichTextBox box, RichFlow.Layout layout)
    {
        var (start, length) = layout.Selection(box);
        int end = start + length;
        var images = new HashSet<InlinePicture>();
        foreach (var figure in Figures)
        {
            if (!Contains(box.Selection, figure)) continue;
            var picture = ((Presentation)figure.Tag).Picture;
            start = Math.Min(start, picture.Start);
            end = Math.Max(end, picture.Start + picture.Length);
            images.Add(picture);
        }
        return Document.Slice(start, end - start, images.Contains);
    }
}
