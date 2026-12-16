using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using static OpenClipboard.Core.SvgDocument;

namespace OpenClipboard.Platform;

internal sealed partial class SvgDrawing(SvgDocument svg)
{
    private readonly double width = svg.Box[2], height = svg.Box[3];
    private int budget = 65_536;

    internal BitmapSource Render(int longest)
    {
        var scale = longest / Math.Max(svg.Width, svg.Height);
        int w = Math.Max(1, (int)Math.Round(svg.Width * scale)), h = Math.Max(1, (int)Math.Round(svg.Height * scale));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            dc.PushTransform(View(w, h));
            Draw(dc, new Style(svg.Root));
            dc.Pop();
            dc.Pop();
        }
        var picture = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    private MatrixTransform View(int w, int h)
    {
        string aspect = svg.Root.Get("preserveAspectRatio") ?? "xMidYMid meet";
        double sx = w / width, sy = h / height, left = 0, top = 0;
        if (aspect != "none")
        {
            sx = sy = aspect.EndsWith("slice", StringComparison.Ordinal) ? Math.Max(sx, sy) : Math.Min(sx, sy);
            left = (w - width * sx) * (aspect.Contains("xMin") ? 0 : aspect.Contains("xMax") ? 1 : .5);
            top = (h - height * sy) * (aspect.Contains("YMin") ? 0 : aspect.Contains("YMax") ? 1 : .5);
        }
        if (sx > 1e6 || sy > 1e6) throw Invalid();
        return new MatrixTransform(sx, 0, 0, sy, left - svg.Box[0] * sx, top - svg.Box[1] * sy);
    }

    private sealed class Style(SvgNode node, Style? parent = null)
    {
        internal SvgNode Node => node;
        internal string? Get(string name) => node.Get(name) is string value && value != "inherit" ? value : parent?.Get(name);
    }

    private void Draw(DrawingContext dc, Style style)
    {
        var node = style.Node;
        if (node.Tag is "defs" or "title" or "desc" or "linearGradient" or "radialGradient" or "clipPath" ||
            node.Get("display") == "none") return;
        int pushes = 0;
        if (node.Get("transform") is string transform) { dc.PushTransform(TransformList(transform)); ++pushes; }
        if (node.Get("clip-path") is string clip && clip != "none") { dc.PushClip(Clip(svg.Resolve(clip))); ++pushes; }
        if (node.Get("opacity") is string alpha) { dc.PushOpacity(Opacity(alpha)); ++pushes; }
        if (node.Tag is "svg" or "g")
        {
            foreach (var child in node.Children) Draw(dc, new Style(child, style));
        }
        else if (style.Get("visibility") != "hidden")
        {
            if (node.Tag == "text") Text(dc, style);
            else
            {
                var shape = Shape(node, style.Get("fill-rule"));
                var fill = node.Tag == "line" ? null : Paint(style, "fill");
                dc.DrawGeometry(fill, Outline(style), shape);
            }
        }
        while (pushes-- > 0) dc.Pop();
    }

    private Geometry Clip(SvgNode clip)
    {
        if (clip.Tag != "clipPath" || clip.Get("clipPathUnits") == "objectBoundingBox") throw Invalid();
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var child in clip.Children)
        {
            var geometry = Shape(child, child.Get("clip-rule"));
            if (child.Get("transform") is string t) geometry.Transform = TransformList(t);
            group.Children.Add(geometry);
        }
        if (clip.Get("transform") is string transform) group.Transform = TransformList(transform);
        return group;
    }

    private Geometry Shape(SvgNode node, string? rule)
    {
        double X(string name) => Length(node.Get(name), width, 0);
        double Y(string name) => Length(node.Get(name), height, 0);
        switch (node.Tag)
        {
            case "rect":
                double rx = X("rx"), ry = Y("ry");
                return new RectangleGeometry(new Rect(X("x"), Y("y"), X("width"), Y("height")),
                    node.Get("rx") == null ? ry : rx, node.Get("ry") == null ? rx : ry);
            case "line":
                return new LineGeometry(new Point(X("x1"), Y("y1")), new Point(X("x2"), Y("y2")));
            case "ellipse": return new EllipseGeometry(new Point(X("cx"), Y("cy")), X("rx"), Y("ry"));
            case "circle":
                double r = Length(node.Get("r"), Math.Sqrt((width * width + height * height) / 2), 0);
                return new EllipseGeometry(new Point(X("cx"), Y("cy")), r, r);
            case "polyline":
            case "polygon":
            case "path":
                string path = node.Tag == "path" ? node.Get("d") ?? "" :
                    "M" + node.Get("points") + (node.Tag == "polygon" ? "Z" : "");
                if (path.Length == 0) return new PathGeometry();
                if (path[0] is not ('m' or 'M') || InvalidPath.IsMatch(path)) throw Invalid();
                for (Match n = Coordinate.Match(path); n.Success; n = n.NextMatch())
                {
                    if (--budget < 0) throw Invalid();
                    Number(n.Value);
                }
                var shape = Geometry.Parse((rule == "evenodd" ? "F0 " : "F1 ") + path);
                if (shape.Bounds.Width > 1e7 || shape.Bounds.Height > 1e7) throw Invalid();
                return shape.Clone();
            default: throw Invalid();
        }
    }

    private static readonly Regex InvalidPath = Pattern(@"[^0-9MmLlHhVvCcSsQqTtAaZzEe.,+\s-]");
    private static readonly Regex Coordinate = Pattern(@"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?");
    private static readonly Regex Operation = Pattern(@"\G[\s,]*([a-zA-Z]+)\s*\(([^()]*)\)");
    private static Regex Pattern(string text) => new(text, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static MatrixTransform TransformList(string list)
    {
        var matrix = Matrix.Identity;
        int start = 0, count = 0;
        while (start < list.Length)
        {
            var m = Operation.Match(list, start);
            if (!m.Success || ++count > 64) throw Invalid();
            start = m.Index + m.Length;
            var n = Numbers(m.Groups[2].Value, 6);
            var part = Matrix.Identity;
            switch (m.Groups[1].Value)
            {
                case "translate" when n.Length is 1 or 2: part.Translate(n[0], n.Length == 1 ? 0 : n[1]); break;
                case "rotate" when n.Length == 1: part.Rotate(n[0]); break;
                case "rotate" when n.Length == 3: part.RotateAt(n[0], n[1], n[2]); break;
                case "scale" when n.Length is 1 or 2: part.Scale(n[0], n[n.Length - 1]); break;
                case "skewX" when n.Length == 1: part.Skew(n[0], 0); break;
                case "skewY" when n.Length == 1: part.Skew(0, n[0]); break;
                case "matrix" when n.Length == 6: part = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]); break;
                default: throw Invalid();
            }
            matrix.Prepend(part);
            if (new[] { matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.OffsetX, matrix.OffsetY }
                .Any(v => double.IsNaN(v) || Math.Abs(v) > 1e7)) throw Invalid();
        }
        return new MatrixTransform(matrix);
    }

    private void Text(DrawingContext dc, Style style)
    {
        double x = Length(style.Node.Get("x"), width, 0), y = Length(style.Node.Get("y"), height, 0);
        Write(style);

        void Write(Style s)
        {
            foreach (var child in s.Node.Children)
            {
                if (child.Tag is "title" or "desc") continue;
                if (child.Tag == "#text") { Run(s, child.Text); continue; }
                if (child.Tag != "tspan") throw Invalid();
                x = Length(child.Get("x"), width, x);
                y = Length(child.Get("y"), height, y);
                Write(new Style(child, s));
            }
        }

        void Run(Style s, string value)
        {
            var fill = Paint(s, "fill");
            if (fill == null) return;
            // Map logical families to installed UI fonts, never a document URI.
            var family = s.Get("font-family") switch { "serif" => "Georgia", "monospace" => "Consolas", _ => "Segoe UI" };
            var face = new Typeface(new FontFamily(family), s.Get("font-style") == "italic" ? FontStyles.Italic : FontStyles.Normal,
                s.Get("font-weight") is "bold" or "600" or "700" or "800" or "900" ? FontWeights.Bold : FontWeights.Normal,
                FontStretches.Normal);
            double pixels = Length(s.Get("font-size"), 16);
            if (pixels is < .1 or > 4096) throw Invalid();
            var line = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, pixels, fill, 1d);
            double adjust = s.Get("text-anchor") switch { "middle" => line.Width / 2, "end" => line.Width, _ => 0 };
            dc.DrawText(line, new Point(x - adjust, y - line.Baseline));
            x += line.WidthIncludingTrailingWhitespace;
        }
    }
}
