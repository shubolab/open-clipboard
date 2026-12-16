using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal enum MarkTool { Pen, Arrow, Frame, Ellipse, Label, Cover, Crop }

// Each edit retains a small immutable scene referencing the previous scene.
// Preview and PNG export draw exactly the same geometry at source resolution.
internal sealed class MarkupPage
{
    internal const int MaxEdge = 8192;
    internal const int MaxPixels = 8388608;
    internal int Width { get; }
    internal int Height { get; }
    internal Drawing Scene { get; }

    internal static void Validate(int width, int height)
    {
        if (width < 1 || height < 1 || width > MaxEdge || height > MaxEdge || (long)width * height > MaxPixels)
            throw new InvalidDataException("可编辑最长边 8,192 像素、总计 8,388,608 像素以内的图片。");
    }

    internal MarkupPage(BitmapSource image)
    {
        Validate(image.PixelWidth, image.PixelHeight);
        Width = image.PixelWidth;
        Height = image.PixelHeight;
        Scene = new ImageDrawing(image, new Rect(0, 0, Width, Height));
        Scene.Freeze();
    }

    private MarkupPage(int width, int height, Drawing drawing)
    {
        Width = width;
        Height = height;
        Scene = new DrawingGroup
        {
            ClipGeometry = new RectangleGeometry(new Rect(0, 0, Width, Height)),
            Children = { drawing }
        };
        Scene.Freeze();
    }

    private MarkupPage Transform(int width, int height, Matrix matrix) => new(width, height,
        new DrawingGroup { Transform = new MatrixTransform(matrix), Children = { Scene } });

    internal MarkupPage Rotate(bool clockwise = true) => Transform(Height, Width, clockwise
        ? new Matrix(0, 1, -1, 0, Height, 0) : new Matrix(0, -1, 1, 0, 0, Width));

    internal Point Limit(Point point) =>
        new(Math.Max(0, Math.Min(Width, point.X)), Math.Max(0, Math.Min(Height, point.Y)));

    internal Rect Bounds(Point a, Point b)
    {
        var box = new Rect(Limit(a), Limit(b));
        if (box.Width < 1 || box.Height < 1) return Rect.Empty;
        return new Rect(new Point(Math.Floor(box.Left), Math.Floor(box.Top)),
            new Point(Math.Ceiling(box.Right), Math.Ceiling(box.Bottom)));
    }

    internal MarkupPage Crop(Point a, Point b)
    {
        var box = Bounds(a, b);
        if (box.IsEmpty || box.Width == Width && box.Height == Height) return this;
        return Transform((int)box.Width, (int)box.Height, new Matrix(1, 0, 0, 1, -box.Left, -box.Top));
    }

    internal MarkupPage Add(Drawing? mark) => mark == null ? this :
        new MarkupPage(Width, Height, new DrawingGroup { Children = { Scene, mark } });

    internal Drawing? Mark(MarkTool tool, IReadOnlyList<Point> points, Color color, double width, string label = "")
    {
        if (points.Count == 0) return null;
        var start = Limit(points[0]);
        var end = Limit(points[points.Count - 1]);
        var bounds = Bounds(start, end);
        width = Math.Min(128, Math.Max(.5, width));
        var brush = new SolidColorBrush(color);
        var pen = new Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        var mark = new DrawingGroup();
        using (var dc = mark.Open())
        {
            switch (tool)
            {
                case MarkTool.Cover:
                    if (bounds.IsEmpty) return null;
                    // Opaque fill, rounded outward to whole source pixels.
                    dc.DrawRectangle(Brushes.Black, null, bounds);
                    break;
                case MarkTool.Frame:
                    if (bounds.IsEmpty) return null;
                    dc.DrawRectangle(null, pen, bounds);
                    break;
                case MarkTool.Ellipse:
                    if (bounds.IsEmpty) return null;
                    dc.DrawEllipse(null, pen, new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
                        bounds.Width / 2, bounds.Height / 2);
                    break;
                case MarkTool.Arrow:
                    var direction = end - start;
                    if (direction.Length < 1) return null;
                    double head = Math.Min(direction.Length * .65, width * 4.7);
                    direction.Normalize();
                    var normal = new Vector(-direction.Y, direction.X);
                    var join = end - direction * head;
                    var tip = new StreamGeometry();
                    using (var path = tip.Open())
                    {
                        path.BeginFigure(end, true, true);
                        path.LineTo(join + normal * (head * .47), true, false);
                        path.LineTo(join - normal * (head * .47), true, false);
                    }
                    dc.DrawLine(pen, start, join + direction * (head * .15));
                    dc.DrawGeometry(brush, null, tip);
                    break;
                case MarkTool.Pen:
                    if (points.Count == 1 || points.Count == 2 && end == start)
                        dc.DrawEllipse(brush, null, start, width / 2, width / 2);
                    else
                    {
                        var shape = new StreamGeometry();
                        using (var path = shape.Open())
                        {
                            path.BeginFigure(start, false, false);
                            for (int i = 1; i < points.Count; i++) path.LineTo(Limit(points[i]), true, true);
                        }
                        dc.DrawGeometry(null, pen, shape);
                    }
                    break;
                case MarkTool.Label:
                    if (string.IsNullOrWhiteSpace(label)) return null;
                    double font = Math.Min(300, Math.Max(8, width * 5.5));
                    var ink = color.R * .3 + color.G * .59 + color.B * .11 > 155 ? Brushes.Black : Brushes.White;
                    var text = new FormattedText(label.Trim(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily(LetterStyle.DisplayFont(TypefaceKind.Default)), FontStyles.Normal, FontWeights.SemiBold,
                            FontStretches.Normal), font, ink, 1);
                    double padding = font * .28;
                    text.MaxTextWidth = Math.Max(1, Width - padding * 2);
                    text.MaxTextHeight = Math.Max(1, Height - padding);
                    text.Trimming = TextTrimming.CharacterEllipsis;
                    var box = new Size(text.Width + 2 * padding, text.Height + padding);
                    var point = new Point(Math.Max(0, Math.Min(end.X, Width - box.Width)),
                        Math.Max(0, Math.Min(end.Y, Height - box.Height)));
                    dc.DrawRoundedRectangle(brush, null, new Rect(point, box), padding, padding);
                    dc.DrawText(text, point + new Vector(padding, padding / 2));
                    break;
                default: return null;
            }
        }
        mark.Freeze();
        return mark;
    }

    // Start from a clean pixel surface, without metadata, an embedded
    // thumbnail, the original bitstream or any reversible drawing layers.
    internal BitmapSource Raster()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawDrawing(Scene);
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    internal static bool SamePixels(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return false;
        BitmapSource Pixels(BitmapSource raw) => raw.Format == PixelFormats.Pbgra32
            ? raw : new FormatConvertedBitmap(raw, PixelFormats.Pbgra32, null, 0);
        var left = Pixels(a);
        var right = Pixels(b);
        int stride = left.PixelWidth * 4;
        int chunk = Math.Min(32, left.PixelHeight);
        var x = new byte[stride * chunk];
        var y = new byte[x.Length];
        for (int row = 0; row < left.PixelHeight; row += chunk)
        {
            var area = new Int32Rect(0, row, left.PixelWidth, Math.Min(chunk, left.PixelHeight - row));
            left.CopyPixels(area, x, stride, 0);
            right.CopyPixels(area, y, stride, 0);
            if (!x.SequenceEqual(y)) return false;
        }
        return true;
    }
}

internal sealed class ImageEdits(BitmapSource image)
{
    internal const int MaxChanges = 128;
    private readonly List<MarkupPage> pages = [new(image)];
    private int index;
    internal bool CanUndo => index > 0;
    internal bool CanRedo => index + 1 < pages.Count;
    internal bool Full => index >= MaxChanges;
    internal MarkupPage Page => pages[index];

    internal void Apply(MarkupPage next)
    {
        if (next == Page || Full) return;
        if (CanRedo) pages.RemoveRange(index + 1, pages.Count - index - 1);
        pages.Add(next);
        index++;
    }

    internal void Undo() { if (CanUndo) index--; }
    internal void Redo() { if (CanRedo) index++; }
    internal void Reset() { index = 0; pages.RemoveRange(1, pages.Count - 1); }

    internal byte[]? Encode()
    {
        if (!CanUndo) return null;
        var result = Page.Raster();
        return MarkupPage.SamePixels(image, result) ? null : Pictures.AsPng(result);
    }
}
