using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Fields = System.Collections.Generic.SortedDictionary<string, object>;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    // NSColor uses NSRGB / NSWhite byte components. Read two fixed indices
    // (root, class) in the inert property list. Never run an unarchiver,
    // resolve a class name, load an ICC profile or traverse an object graph.
    // https://sources.debian.org/src/gnustep-gui/0.28.0-3/Source/NSColor.m
    internal static ColorValue? ReadColor(byte[] data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is 0 or > NativeColor.Limit ||
            Parse(data, token, out bool cut, color: true) is not Fields map || cut ||
            !map.TryGetValue("$archiver", out var archiver) || archiver is not "NSKeyedArchiver" ||
            Integer(map, "$version") != 100000 ||
            !map.TryGetValue("$objects", out var objects) || objects is not List<object> entries ||
            entries.Count is < 3 or > 32 || entries[0] is not "$null" ||
            !map.TryGetValue("$top", out var top) || top is not Fields header) return null;

        static int Integer(Fields source, string key) =>
            source.TryGetValue(key, out var field) && field is Scalar { Integer: true } scalar &&
            int.TryParse(scalar.Display, NumberStyles.None, Stable, out int n) ? n : -1;

        Fields? Member(Fields source, string key)
        {
            if (!source.TryGetValue(key, out var id)) return null;
            int index = id switch
            {
                Scalar { Uid: ulong uid } when uid < (ulong)entries.Count => (int)uid,
                Fields { Count: 1 } pair => Integer(pair, "CF$UID"),
                _ => -1
            };
            return index > 0 && index < entries.Count ? entries[index] as Fields : null;
        }

        if (Member(header, "root") is not Fields color ||
            Member(color, "$class") is not Fields type || ReferenceEquals(type, color) ||
            !type.TryGetValue("$classname", out var name) || name is not "NSColor" ||
            !type.TryGetValue("$classes", out var chain) || chain is not List<object> { Count: 2 } bases ||
            bases[0] is not "NSColor" || bases[1] is not "NSObject") return null;

        int space = Integer(color, "NSColorSpace");
        bool gray = space is 3 or 4;
        if (!gray && space is not (1 or 2) || color.ContainsKey(gray ? "NSRGB" : "NSWhite") ||
            !color.TryGetValue(gray ? "NSWhite" : "NSRGB", out var components) ||
            components is not Scalar { Payload: byte[] bytes }) return null;
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0) --end;
        for (int i = 0; i < end; ++i)
            if (bytes[i] == 0 || bytes[i] >= 128) return null;
        string[] values = Encoding.ASCII.GetString(bytes, 0, end).Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        int expected = gray ? 1 : 3;
        if (values.Length < expected || values.Length > expected + 1) return null;
        byte[] parts = new byte[4];
        for (int i = 0; i < values.Length; ++i)
        {
            if (!double.TryParse(values[i], NumberStyles.Float, Stable, out double channel) ||
                double.IsNaN(channel) || double.IsInfinity(channel)) return null;
            parts[i] = (byte)Math.Round(Math.Min(1d, Math.Max(0d, channel)) * 255, MidpointRounding.AwayFromZero);
        }
        byte alpha = values.Length > expected ? parts[expected] : (byte)255;
        return new ColorValue(parts[0], gray ? parts[0] : parts[1], gray ? parts[0] : parts[2], alpha, alpha != 255);
    }
}
