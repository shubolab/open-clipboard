using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using OpenClipboard.Core;
using static OpenClipboard.Core.SvgDocument;

namespace OpenClipboard.Platform;

internal sealed partial class SvgDrawing
{
    private static double Opacity(string? value) => Math.Min(1, Math.Max(0, Length(value, 1)));

    private Pen? Outline(Style style)
    {
        if (Paint(style, "stroke") is not Brush ink) return null;
        double weight = Length(style.Get("stroke-width"), Math.Sqrt((width * width + height * height) / 2), 1);
        if (weight is < 0 or > 32768) throw Invalid();
        if (weight == 0) return null;
        var cap = style.Get("stroke-linecap") switch
        {
            "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat
        };
        var pen = new Pen(ink, weight)
        {
            StartLineCap = cap, EndLineCap = cap,
            MiterLimit = Number(style.Get("stroke-miterlimit") ?? "4"),
            LineJoin = style.Get("stroke-linejoin") switch
            {
                "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter
            }
        };
        if (style.Get("stroke-dasharray") is string list && list != "none")
        {
            var values = Numbers(list, 128);
            if (values.Any(n => n < 0)) throw Invalid();
            if (values.Any(n => n > 0))
            {
                if (values.Length % 2 != 0) values = [.. values, .. values];
                pen.DashCap = cap;
                pen.DashStyle = new DashStyle(values.Select(n => n / weight), Number(style.Get("stroke-dashoffset") ?? "0") / weight);
            }
        }
        return pen;
    }

    private Brush? Paint(Style style, string name)
    {
        var color = style.Get(name) ?? (name == "stroke" ? "none" : "black");
        if (color == "none") return null;
        if (color == "currentColor") color = style.Get("color") ?? "black";
        Brush ink = color.StartsWith("url(", StringComparison.Ordinal)
            ? Gradient(svg.Resolve(color)) : new SolidColorBrush(ParseColor(color));
        ink.Opacity = Opacity(style.Get(name + "-opacity"));
        return ink;
    }

    private GradientBrush Gradient(SvgNode source)
    {
        if (source.Tag is not ("linearGradient" or "radialGradient")) throw Invalid();
        SvgNode? parent = source.Get("href") is string href ? svg.Resolve(href) : null;
        if (parent != null && (parent.Tag != source.Tag || parent.Get("href") != null)) throw Invalid();
        string? Get(string name) => source.Get(name) ?? parent?.Get(name);
        bool local = Get("gradientUnits") != "userSpaceOnUse";
        double w = local ? 1 : width, h = local ? 1 : height;
        GradientBrush brush;
        if (source.Tag == "linearGradient")
        {
            brush = new LinearGradientBrush
            {
                StartPoint = new Point(Length(Get("x1"), w, 0), Length(Get("y1"), h, 0)),
                EndPoint = new Point(Length(Get("x2"), w), Length(Get("y2"), h, 0))
            };
        }
        else
        {
            var center = new Point(Length(Get("cx"), w, w / 2), Length(Get("cy"), h, h / 2));
            double r = Length(Get("r") ?? "50%", Math.Sqrt((w * w + h * h) / 2));
            brush = new RadialGradientBrush
            {
                Center = center, RadiusX = r, RadiusY = r,
                GradientOrigin = new Point(Length(Get("fx"), w, center.X), Length(Get("fy"), h, center.Y))
            };
        }
        brush.MappingMode = local ? BrushMappingMode.RelativeToBoundingBox : BrushMappingMode.Absolute;
        if (Get("gradientTransform") is string transform)
        {
            if (local) brush.RelativeTransform = TransformList(transform);
            else brush.Transform = TransformList(transform);
        }
        brush.SpreadMethod = Get("spreadMethod") switch
        {
            "repeat" => GradientSpreadMethod.Repeat, "reflect" => GradientSpreadMethod.Reflect, _ => GradientSpreadMethod.Pad
        };
        double previous = 0;
        foreach (var stop in (source.Children.Count == 0 && parent != null ? parent : source).Children)
        {
            if (stop.Tag is "title" or "desc") continue;
            if (stop.Tag != "stop" || --budget < 0) throw Invalid();
            double offset = Math.Max(previous, Opacity(stop.Get("offset") ?? "0"));
            var color = ParseColor(stop.Get("stop-color") ?? "black");
            color.A = (byte)Math.Round(color.A * Opacity(stop.Get("stop-opacity")));
            brush.GradientStops.Add(new GradientStop(color, offset));
            previous = offset;
        }
        if (brush.GradientStops.Count == 0) throw Invalid();
        return brush;
    }

    private static Color ParseColor(string text)
    {
        if (text.Length is 0 or > 80) throw Invalid();
        var name = text.ToLowerInvariant();
        if (name[0] == '#')
        {
            var hex = name.Substring(1);
            if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => new string(c, 2)));
            if (hex.Length is not (6 or 8)) throw Invalid();
            byte Channel(int at) => byte.Parse(hex.Substring(at, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return Color.FromArgb(hex.Length == 8 ? Channel(6) : (byte)255, Channel(0), Channel(2), Channel(4));
        }
        if ((name.StartsWith("rgb(", StringComparison.Ordinal) || name.StartsWith("rgba(", StringComparison.Ordinal)) &&
            name.EndsWith(")", StringComparison.Ordinal))
        {
            int first = name.IndexOf('(') + 1;
            var parts = name.Substring(first, name.Length - first - 1)
                .Split([',', '/', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)) throw Invalid();
            byte Channel(int at) => (byte)Math.Round(Math.Max(0, Math.Min(255, Length(parts[at], 255))));
            return Color.FromArgb(parts.Length == 4 ? (byte)Math.Round(255 * Opacity(parts[3])) : (byte)255,
                Channel(0), Channel(1), Channel(2));
        }
        // No context colors, ICC profiles or other URI-based conversions.
        if (!name.All(c => c is >= 'a' and <= 'z')) throw Invalid();
        return (Color)ColorConverter.ConvertFromString(name.Replace("grey", "gray"));
    }
}
