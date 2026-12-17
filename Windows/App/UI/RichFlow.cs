using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Render only newly constructed, literal runs. The FlowDocument is a view
// over the safe text model, never a deserialization target for clipboard data.
internal static class RichFlow
{
    internal static Run Create(string text, LetterStyle style, bool dark, bool compact = false, bool preview = false)
    {
        var run = new Run(text);
        if (style.Bold) run.FontWeight = FontWeights.Bold;
        if (style.Italic) run.FontStyle = FontStyles.Italic;
        if (style.Strike || style.Underline) run.TextDecorations = Decorations(style.Underline, style.Strike);
        if (style.Face != TypefaceKind.Default) run.FontFamily = new FontFamily(LetterStyle.DisplayFont(style.Face));
        if (!compact && style.HalfPoints != 0) run.FontSize = style.HalfPoints / 1.5;
        if (!preview && (style.Ink != null || style.Paper != null))
        {
            // Contrast adaptation is only for display. Keep the source colour
            // on the frozen brush so a round trip never saves theme colours.
            int surface = style.Paper ?? (dark ? 0x232530 : 0xFFFFFF);
            int foreground = style.Ink ?? (dark ? 0xF3F4FD : 0x202236);
            run.Foreground = BrushFor(foreground, surface, style.Ink == null);
            if (style.Paper is int paper) run.Background = BrushFor(paper);
        }
        return run;
    }

    internal static bool Dark => Application.Current?.TryFindResource("Card") is SolidColorBrush card && card.Color.R < 128;

    private static readonly DependencyProperty OriginalColor = DependencyProperty.RegisterAttached("OriginalColor",
        typeof(int), typeof(RichFlow), new PropertyMetadata(-2));

    internal static SolidColorBrush BrushFor(int rgb, int? background = null, bool automatic = false,
        int? display = null, bool transparent = false)
    {
        static Color From(int color) => Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
        static double Light(Color c) => (.2126 * c.R + .7152 * c.G + .0722 * c.B) / 255;
        var value = transparent ? Colors.Transparent : From(display ?? rgb);
        if (background is int behind)
        {
            double light = Light(From(behind));
            if (Math.Abs(light - Light(value)) < 0.34)
            {
                int end = light < 0.5 ? 255 : 0;
                byte Mix(byte channel) => (byte)((channel + 2 * end) / 3);
                value = Color.FromRgb(Mix(value.R), Mix(value.G), Mix(value.B));
            }
        }
        var brush = new SolidColorBrush(value);
        brush.SetValue(OriginalColor, automatic ? -1 : rgb);
        brush.Freeze();
        return brush;
    }

    private static int? ColorOf(Brush? brush, Brush? fallback)
    {
        if (brush is not SolidColorBrush solid || brush == fallback) return null;
        int original = (int)solid.GetValue(OriginalColor);
        if (original != -2) return original == -1 ? null : original;
        if (solid.Color.A == 0) return null;
        return solid.Color.R << 16 | solid.Color.G << 8 | solid.Color.B;
    }

    internal static TextDecorationCollection Decorations(bool under, bool strike)
    {
        var result = new TextDecorationCollection();
        if (under) result.Add(TextDecorations.Underline[0]);
        if (strike) result.Add(TextDecorations.Strikethrough[0]);
        result.Freeze();
        return result;
    }

    internal static void Show(RichTextBox box, StyledText text, InlinePreview? preview = null)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var document = new FlowDocument(paragraph) { PagePadding = new Thickness(0) };
        document.Resources[typeof(Paragraph)] = new Style(typeof(Paragraph))
        {
            Setters = { new Setter(Block.MarginProperty, new Thickness(0)) }
        };
        if (box.IsReadOnly) PreviewColors.Bind(box, paragraph.Inlines, text, pictures: preview);
        else
        {
            bool dark = Dark;
            void Write(StyledText block, bool _)
            {
                foreach (var (part, style) in block.Pieces)
                    paragraph.Inlines.Add(Create(part, style, dark));
            }
            if (preview?.Document.Count > 0) preview.Render(paragraph.Inlines, Write);
            else Write(text, false);
        }
        box.Document = document;
        box.CaretPosition = document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
    }

    private static LetterStyle ReadStyle(Inline run, RichTextBox box)
    {
        var decorations = run.TextDecorations;
        return new LetterStyle
        {
            Bold = run.FontWeight.ToOpenTypeWeight() >= 600,
            Italic = run.FontStyle != FontStyles.Normal,
            Underline = decorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true,
            Strike = decorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true,
            Ink = ColorOf(run.Foreground, box.Foreground), Paper = ColorOf(run.Background, box.Background),
            Face = run.FontFamily == box.FontFamily ? default : LetterStyle.DisplayFace(run.FontFamily.Source),
            HalfPoints = Math.Abs(run.FontSize - box.FontSize) < 0.01 && run.ReadLocalValue(TextElement.FontSizeProperty) == DependencyProperty.UnsetValue
                ? 0 : LetterStyle.ClampSize((int)Math.Round(1.5 * run.FontSize))
        };
    }

    // TextPointer offsets include formatting symbols. Map only visible UTF-16
    // positions for selections, replace and partial copies. Paragraph boundaries
    // have two characters in the clipboard representation, just like Shift+Enter.
    internal sealed class Layout
    {
        private readonly List<(int Offset, int Length, TextPointer Start, TextPointer End, bool Break)> runs = [];
        private readonly TextPointer origin;
        internal StyledText Value { get; }
        internal InlineDocument Draft { get; }

        internal Layout(RichTextBox box)
        {
            var value = new StyledText.Builder();
            var images = new List<InlinePicture>();
            origin = box.Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            TextPointer? pending = null;
            int offset = 0;
            for (TextPointer? p = box.Document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                void Break(TextPointer start, TextPointer end)
                {
                    runs.Add((offset, 2, start, end, true));
                    value.Add("\r\n");
                    offset += 2;
                }
                switch (p.GetPointerContext(LogicalDirection.Forward))
                {
                    case TextPointerContext.Text when p.Parent is Inline run:
                        string part = p.GetTextInRun(LogicalDirection.Forward);
                        runs.Add((offset, part.Length, p, p.GetPositionAtOffset(part.Length), false));
                        value.Add(part, ReadStyle(run, box));
                        offset += part.Length;
                        break;
                    case TextPointerContext.ElementStart:
                        if (p.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer
                            { Tag: InlinePreview.Presentation item } figure)
                        {
                            var picture = item.Picture;
                            // Preview uses the original Unicode text offsets.
                            // An editable object is one atomic symbol even
                            // when the browser supplied a long caption.
                            int length = box.IsReadOnly ? picture.Length : 1;
                            if (length == 0) break;
                            if (!box.IsReadOnly) images.Add(picture.AtSymbol(offset));
                            runs.Add((offset, length, figure.ElementStart, figure.ElementEnd, true));
                            offset += length;
                            value.Add(new string('\uFFFC', length));
                        }
                        else if (p.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer)
                            throw new System.IO.InvalidDataException(Words.ImageSaveFailed);
                        else if (p.GetAdjacentElement(LogicalDirection.Forward) is LineBreak line)
                            Break(line.ElementStart, line.ElementEnd);
                        else if (pending != null && p.GetAdjacentElement(LogicalDirection.Forward) is Paragraph next)
                        {
                            Break(pending, next.ContentStart);
                            pending = null;
                        }
                        break;
                    case TextPointerContext.ElementEnd when p.Parent is Paragraph paragraph:
                        pending = paragraph.ContentEnd;
                        break;
                }
            }
            Value = value.Build();
            Draft = new InlineDocument(Value, images.ToArray());
        }

        private TextPointer At(int index, bool end)
        {
            int low = 0, high = runs.Count - 1;
            while (low <= high)
            {
                int mid = (high + low) / 2;
                var run = runs[mid];
                int delta = index - run.Offset;
                if (delta < 0 || end && delta == 0 && mid > 0) high = mid - 1;
                else if (delta > run.Length || !end && delta == run.Length && mid + 1 < runs.Count) low = mid + 1;
                else if (delta == 0) return run.Start;
                else if (run.Break && !end && delta < run.Length &&
                    run.Start.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer) return run.Start;
                else if (run.Break || delta == run.Length) return run.End;
                else return run.Start.GetPositionAtOffset(delta, end ? LogicalDirection.Backward : LogicalDirection.Forward);
            }
            return runs.Count == 0 || index <= 0 ? origin : runs[runs.Count - 1].End;
        }

        // InlineUIContainer contributes a WPF object symbol regardless of
        // its alt text. Compare actual pointers against the same ranges we
        // used for search rather than assuming TextRange.Text has its width.
        private int Offset(TextPointer pointer)
        {
            int low = 0, high = runs.Count - 1;
            while (low <= high)
            {
                int mid = (high + low) / 2;
                var run = runs[mid];
                if (pointer.CompareTo(run.Start) < 0) high = mid - 1;
                else if (pointer.CompareTo(run.End) >= 0) low = mid + 1;
                else return run.Offset + (run.Break ? 0 : run.Start.GetOffsetToPosition(pointer));
            }
            return low < runs.Count ? runs[low].Offset : Value.Text.Length;
        }

        internal (int Start, int Length) Selection(RichTextBox box)
        {
            int start = Offset(box.Selection.Start);
            return (start, Math.Max(0, Offset(box.Selection.End) - start));
        }

        internal TextRange Range(int start, int length)
        {
            var begin = At(start, false);
            return new TextRange(begin, length == 0 ? begin : At(start + length, true));
        }

        // TextRange normalizes the first character's start to before the
        // Run. Inserting an object requires an actual in-run position.
        internal TextPointer Symbol(int offset) => At(offset, false).GetPositionAtOffset(0, LogicalDirection.Forward);

        internal void Select(RichTextBox box, int start, int length)
        {
            var range = Range(start, length);
            box.Selection.Select(range.Start, range.End);
        }
    }

    internal static (int Start, int Length) Selection(RichTextBox box, int maximum)
    {
        int start = Math.Min(maximum, new TextRange(box.Document.ContentStart, box.Selection.Start).Text.Length);
        return (start, Math.Min(maximum - start, box.Selection.Text.Length));
    }
}
