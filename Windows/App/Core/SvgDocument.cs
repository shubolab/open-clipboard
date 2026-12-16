using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace OpenClipboard.Core;

// Only model a small static vocabulary. There is no DOM, stylesheet loader,
// resource resolver, embedded document or arbitrary XAML deserialization.
internal sealed class SvgNode(string tag)
{
    internal string Tag { get; } = tag;
    internal Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    internal List<SvgNode> Children { get; } = [];
    internal string Text { get; set; } = "";
    internal string? Get(string key) => Values.TryGetValue(key, out string value) ? value : null;
}

internal sealed class SvgDocument
{
    internal const int Limit = 512 * 1024;
    internal const string Mime = "image/svg+xml", Apple = "public.svg-image";
    internal static readonly string[] Formats = [Mime, "SVG", "image/svg", Apple];
    internal static string? Format(string value) => Array.Find(Formats, f => f.Equals(value, StringComparison.OrdinalIgnoreCase));

    // HGLOBAL may be rounded up to an allocation boundary, and programs
    // often include a UTF-8 NUL terminator. Disk files get no such allowance.
    internal static byte[] FromClipboard(byte[] input)
    {
        int count = input.Length;
        while (count != 0 && input[count - 1] == 0 && input.Length - count < 64) --count;
        if (count == 0 || count > Limit || input[count - 1] == 0) throw Invalid();
        if (count == input.Length) return input;
        var bytes = new byte[count];
        Buffer.BlockCopy(input, 0, bytes, 0, count);
        return bytes;
    }
    internal SvgNode Root { get; }
    internal Dictionary<string, SvgNode> References { get; } = new(StringComparer.Ordinal);
    internal double Width { get; }
    internal double Height { get; }
    internal double[] Box { get; }

    private SvgDocument(SvgNode root)
    {
        Root = root;
        var view = root.Get("viewBox");
        double[] bounds = view == null ? [] : Numbers(view, 4);
        if (view != null && (bounds.Length != 4 || bounds[2] <= 0 || bounds[3] <= 0)) throw Invalid();
        Width = Length(root.Get("width"), view == null ? 300 : bounds[2]);
        Height = Length(root.Get("height"), view == null ? 150 : bounds[3]);
        if (Width is < 1 or > 16384 || Height is < 1 or > 16384 || Width * Height > 16_000_000)
            throw new InvalidDataException("SVG 尺寸超过预览上限。");
        Box = view == null ? [0, 0, Width, Height] : bounds;
    }

    internal static InvalidDataException Invalid() => new("仅支持 512 KiB 以内的简单静态 SVG。");

    internal static SvgDocument Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > Limit || Array.IndexOf(bytes, (byte)0) >= 0) throw Invalid();
        try
        {
            var source = new UTF8Encoding(false, true).GetString(bytes);
            using var xml = XmlReader.Create(new StringReader(source.TrimStart('\uFEFF')), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = Limit, IgnoreComments = true
            });
            SvgDocument? svg = null;
            var stack = new Stack<SvgNode>();
            int count = 0, attributes = 0, text = 0;
            while (xml.Read())
            {
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (++count > 4096 || xml.Depth >= 64 || (attributes += xml.AttributeCount) > 32768 ||
                            xml.NamespaceURI is not ("" or "http://www.w3.org/2000/svg") ||
                            (svg == null ? xml.LocalName != "svg" : !Element(xml.LocalName))) throw Invalid();
                        var node = new SvgNode(xml.LocalName);
                        ReadProperties(xml, node);
                        if (svg == null) svg = new SvgDocument(node);
                        else stack.Peek().Children.Add(node);
                        if (node.Get("id") is string id)
                        {
                            if (id.Length is 0 or > 256 || svg.References.ContainsKey(id)) throw Invalid();
                            svg.References.Add(id, node);
                        }
                        if (!xml.IsEmptyElement) stack.Push(node);
                        break;
                    case XmlNodeType.EndElement:
                        stack.Pop();
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        if (stack.Peek().Tag is "title" or "desc") break;
                        if (stack.Peek().Tag is not ("text" or "tspan") || (text += xml.Value.Length) > 8192) throw Invalid();
                        // Mixed text + tspan content must retain source order.
                        if (++count > 4096) throw Invalid();
                        stack.Peek().Children.Add(new SvgNode("#text") { Text = xml.Value });
                        break;
                    case XmlNodeType.XmlDeclaration:
                        if (xml.GetAttribute("encoding") is string encoding &&
                            !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) throw Invalid();
                        break;
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        break;
                    default: throw Invalid();
                }
            }
            return svg ?? throw Invalid();
        }
        catch (Exception error) when (error is XmlException or DecoderFallbackException or RegexMatchTimeoutException)
        {
            throw Invalid();
        }
    }

    private static bool Element(string tag) => tag is "title" or "desc" or "defs" or "g" or "path" or "rect" or
        "circle" or "ellipse" or "line" or "polyline" or "polygon" or "linearGradient" or "radialGradient" or
        "stop" or "clipPath" or "text" or "tspan";

    private static bool Presentation(string name) => name is "fill" or "stroke" or "color" or "stroke-width" or
        "stroke-linecap" or "stroke-linejoin" or "stroke-miterlimit" or "stroke-dasharray" or "stroke-dashoffset" or
        "fill-rule" or "fill-opacity" or
        "stroke-opacity" or "opacity" or "clip-path" or "clip-rule" or "stop-color" or "stop-opacity" or
        "font-family" or "font-size" or "font-weight" or "font-style" or "text-anchor" or "display" or "visibility";

    private static void ReadProperties(XmlReader xml, SvgNode node)
    {
        string? style = null;
        while (xml.MoveToNextAttribute())
        {
            if (xml.Prefix == "xmlns" || xml.Name is "xmlns" or "xml:space") continue;
            string key = xml.LocalName, value = xml.Value.Trim();
            if (xml.NamespaceURI.Length != 0 && !(xml.NamespaceURI == "http://www.w3.org/1999/xlink" && key == "href"))
                throw Invalid();
            if (key == "style") { style = value; continue; }
            if (!Presentation(key) && key is not ("viewBox" or "width" or "height" or "preserveAspectRatio" or
                "id" or "class" or "version" or "transform" or "d" or "points" or "x" or "y" or "cx" or "cy" or
                "r" or "rx" or "ry" or "x1" or "x2" or "y1" or "y2" or "fx" or "fy" or "gradientUnits" or
                "gradientTransform" or "spreadMethod" or "offset" or "href" or "clipPathUnits" or "role" or
                "aria-hidden" or "aria-label" or "focusable" or "shape-rendering")) throw Invalid();
            if (key == "href" && (node.Tag is not ("linearGradient" or "radialGradient") ||
                !value.StartsWith("#", StringComparison.Ordinal))) throw Invalid();
            Set(node, key, value);
        }
        xml.MoveToElement();
        if (style == null) return;
        foreach (var property in style.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(property)) continue;
            int split = property.IndexOf(':');
            if (split <= 0) throw Invalid();
            string key = property.Substring(0, split).Trim();
            if (!Presentation(key)) throw Invalid();
            Set(node, key, property.Substring(split + 1).Trim());
        }
    }

    private static readonly Regex Reference = new(@"\Aurl\(\s*#([A-Za-z0-9_.:-]{1,256})\s*\)\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static void Set(SvgNode node, string key, string value)
    {
        if (value.IndexOfAny(['\\', '@']) >= 0 || value.Contains("/*") ||
            value.IndexOf("url", StringComparison.OrdinalIgnoreCase) >= 0 && key is not ("id" or "aria-label" or "class") &&
            (key is not ("fill" or "stroke" or "clip-path") || !Reference.IsMatch(value))) throw Invalid();
        node.Values[key] = value;
    }

    internal SvgNode Resolve(string value)
    {
        string id = value.StartsWith("#", StringComparison.Ordinal) ? value.Substring(1) : Reference.Match(value).Groups[1].Value;
        return References.TryGetValue(id, out var node) ? node : throw Invalid();
    }

    internal static double Number(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ||
            double.IsNaN(n) || Math.Abs(n) > 1_000_000) throw Invalid();
        return n;
    }

    internal static double Length(string? value, double basis, double? fallback = null)
    {
        if (value == null) return fallback ?? basis;
        if (value.EndsWith("%", StringComparison.Ordinal)) return Number(value.Substring(0, value.Length - 1)) * basis / 100;
        if (value.Length <= 2) return Number(value);
        double factor = value.Substring(value.Length - 2) switch
        {
            "px" => 1, "pt" => 96d / 72, "in" => 96, "cm" => 96 / 2.54, "mm" => 96 / 25.4, "em" => 16, _ => 0
        };
        return factor == 0 ? Number(value) : factor * Number(value.Substring(0, value.Length - 2));
    }

    internal static double[] Numbers(string text, int max)
    {
        string[] fields = text.Split([' ', ',', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length > max) throw Invalid();
        return Array.ConvertAll(fields, Number);
    }
}
