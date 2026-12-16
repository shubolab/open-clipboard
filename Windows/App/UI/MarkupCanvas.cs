using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public sealed class MarkupCanvas : FrameworkElement
{
    private readonly List<Point> points = [];
    private MarkupPage? page;
    internal MarkTool Tool { get; set; }
    internal Color Ink { get; set; } = Color.FromRgb(237, 68, 78);
    internal double PenWidth { get; set; } = 4;
    internal string Label { get; set; } = "";
    internal bool Drawing => points.Count != 0;
    internal event Action<MarkupPage>? Changed;
    internal event Action? LabelRequested;

    internal void Show(MarkupPage next, double scale)
    {
        Cancel();
        page = next;
        Width = Math.Max(1, next.Width * scale);
        Height = Math.Max(1, next.Height * scale);
        Cursor = Cursors.Cross;
        InvalidateVisual();
    }

    internal void Cancel()
    {
        if (!Drawing) return;
        points.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    private Point Coordinates(MouseEventArgs e)
    {
        Point pos = e.GetPosition(this);
        return page!.Limit(new Point(pos.X * page.Width / Math.Max(1, ActualWidth), pos.Y * page.Height / Math.Max(1, ActualHeight)));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (page == null) return;
        e.Handled = true;
        if (Tool == MarkTool.Label && string.IsNullOrWhiteSpace(Label)) { LabelRequested?.Invoke(); return; }
        Focus();
        Cancel();
        if (!CaptureMouse()) return;
        points.Add(Coordinates(e));
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        points.Clear();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!Drawing) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }
        var pos = Coordinates(e);
        if (Tool == MarkTool.Pen && (points[points.Count - 1] - pos).Length < .3) return;
        if (points.Count == 1 || Tool == MarkTool.Pen && points.Count < 8192) points.Add(pos);
        else points[points.Count - 1] = pos;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (page == null || !Drawing) return;
        e.Handled = true;
        var position = Coordinates(e);
        points.Add(position);
        var next = Tool == MarkTool.Crop ? page.Crop(points[0], position)
            : page.Add(page.Mark(Tool, points, Ink, PenWidth, Label));
        Cancel();
        if (next != page) Changed?.Invoke(next);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (page == null || ActualWidth <= 0 || ActualHeight <= 0) return;
        var sx = ActualWidth / page.Width;
        var sy = ActualHeight / page.Height;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new ScaleTransform(sx, sy));
        dc.DrawDrawing(page.Scene);
        if (Drawing)
        {
            if (Tool == MarkTool.Crop)
            {
                var box = page.Bounds(points[0], points[points.Count - 1]);
                if (!box.IsEmpty)
                {
                    var frame = new RectangleGeometry(new Rect(0, 0, page.Width, page.Height));
                    var crop = new RectangleGeometry(box);
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(150, 15, 15, 25)), null,
                        new CombinedGeometry(GeometryCombineMode.Exclude, frame, crop));
                    dc.DrawRectangle(null, new Pen(Brushes.White, 1.5 / sx), box);
                    var grid = new Pen(new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)), 1 / sx);
                    for (int i = 1; i <= 2; ++i)
                    {
                        double x = box.X + box.Width * i / 3;
                        double y = box.Y + box.Height * i / 3;
                        dc.DrawLine(grid, new Point(x, box.Top), new Point(x, box.Bottom));
                        dc.DrawLine(grid, new Point(box.Left, y), new Point(box.Right, y));
                    }
                }
            }
            else if (page.Mark(Tool, points, Ink, PenWidth, Label) is Drawing mark) dc.DrawDrawing(mark);
        }
        dc.Pop();
        dc.Pop();
    }
}
