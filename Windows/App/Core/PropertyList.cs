using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

// A data-only reader. The only values produced are strings, scalar display
// tokens, arrays and string-keyed dictionaries. In particular a UID or a
// $class field never resolves to a runtime type, resource or another archive.
internal static partial class PropertyList
{
    internal const int Limit = 256 * 1024;
    internal const string FileNames = "NSFilenamesPboardType";
    internal const string Links = "WebURLsWithTitlesPboardType";
    internal const string WebKit = "dyn.ah62d4rv4gu8zs3pcnzme2641rf4guzdmsv0gn64uqm10c6xenv61a3k";
    internal static readonly string[] Names = ["com.apple.property-list", "com.apple.xml-property-list",
        "com.apple.binary-property-list", "application/x-plist", "application/x-apple-binary-plist",
        FileNames, Links, WebKit];

    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Little = new UnicodeEncoding(false, false, true);
    private static readonly Encoding Big = new UnicodeEncoding(true, false, true);
    private static readonly CultureInfo Stable = CultureInfo.InvariantCulture;
    private sealed class Scalar(string display, bool integer = false, ulong? uid = null, byte[]? payload = null)
    {
        internal string Display { get; } = display;
        internal bool Integer { get; } = integer;
        internal ulong? Uid { get; } = uid;
        internal byte[]? Payload { get; } = payload;
    }
    private static Scalar Boolean(bool value) => new(value ? "true" : "false");
    private static Scalar Date(DateTime value) => new(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", Stable));
    private static Scalar Real(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) throw Invalid();
        return new Scalar(value.ToString("R", Stable));
    }

    private static InvalidDataException Invalid() => new(Words.BadPlist);
    private static readonly object End = new();

    // Count visits, not distinct offsets. One binary value may be referenced
    // thousands of times. Bound expanded strings separately from object count.
    private sealed class Budget(CancellationToken token, bool color, bool archive = false)
    {
        private int remaining = archive ? 16384 : 1024, characters = Limit, payload = ArchiveLimit;
        internal int MaxObjects => archive ? 16384 : Limit;
        internal bool Cut { get; private set; }

        internal Scalar Data(byte[] bytes, int offset, int length)
        {
            // The inspector displays only the length. For the small, explicit
            // color reader, keep a bounded sequence of component bytes.
            byte[]? components = null;
            if (archive && (payload -= length) < 0) throw Invalid();
            if (archive || color && length is > 0 and <= 256 && Charge(length))
            {
                components = new byte[length];
                Buffer.BlockCopy(bytes, offset, components, 0, length);
            }
            return new Scalar("<" + length.ToString("N0", Stable) + Words.ByteSuffix, payload: components);
        }

        internal bool Enter(int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 16 || remaining-- <= 0) Cut = true;
            return !Cut;
        }

        internal bool Charge(int length)
        {
            if (length > characters) Cut = true;
            else characters -= length;
            return !Cut;
        }
    }

    internal static bool Binary(byte[] bytes) => bytes.Length >= 6 && bytes[0] == 'b' && bytes[1] == 'p' &&
        bytes[2] == 'l' && bytes[3] == 'i' && bytes[4] == 's' && bytes[5] == 't';

    private static Encoding XmlEncoding(byte[] bytes) => bytes.Length < 2 ? Utf8 :
        bytes[0] == 0xff && bytes[1] == 0xfe || bytes[1] == 0 ? Little :
        bytes[0] == 0xfe && bytes[1] == 0xff || bytes[0] == 0 ? Big : Utf8;

    internal static bool Signature(byte[] bytes)
    {
        if (Binary(bytes)) return true;
        if (bytes.Length < 6 || bytes[0] is not (0 or 9 or 10 or 13 or 32 or 60 or 0xef or 0xfe or 0xff)) return false;
        var encoding = XmlEncoding(bytes);
        int size = Math.Min(1024, bytes.Length);
        var chars = new char[1024];
        int count;
        try { count = encoding.GetDecoder().GetChars(bytes, 0, size, chars, 0, false); }
        catch (DecoderFallbackException) { return false; }
        var prefix = new string(chars, 0, count).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return prefix.StartsWith("<plist", StringComparison.Ordinal) ||
            (prefix.StartsWith("<?xml", StringComparison.Ordinal) || prefix.StartsWith("<!DOCTYPE plist", StringComparison.Ordinal))
            && prefix.IndexOf("<plist", StringComparison.Ordinal) >= 0;
    }

    private static object? Parse(byte[] bytes, CancellationToken token, out bool cut, bool color = false)
    {
        cut = false;
        token.ThrowIfCancellationRequested();
        if (bytes.Length is 0 or > Limit) return null;
        var budget = new Budget(token, color);
        try
        {
            var value = Binary(bytes) ? new BinaryReader(bytes, budget).Read() : ReadXml(bytes, budget);
            cut = budget.Cut;
            return value;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or ArgumentException or
            FormatException or OverflowException) { return null; }
    }

    // Old Finder data is an array of POSIX path strings. Keep it as inert
    // text, in order, with duplicates. Never resolve, open or stat a path.
    // Parse charges expanded strings, including repeated binary references.
    internal static string? FileListText(byte[] bytes, CancellationToken token = default)
    {
        if (Parse(bytes, token, out bool cut) is not List<object> paths || cut || paths.Count == 0) return null;
        var output = new StringBuilder();
        foreach (var value in paths)
        {
            token.ThrowIfCancellationRequested();
            if (value is not string path || path.Length == 0 || path[0] != '/' ||
                path.IndexOfAny(['\0', '\r', '\n']) >= 0) return null;
            if (output.Length != 0) output.Append("\r\n");
            if (output.Length + path.Length > Limit) return null;
            output.Append(path);
        }
        return output.ToString();
    }

    internal static string? Preview(byte[] bytes, CancellationToken token = default)
    {
        var value = Parse(bytes, token, out bool cut);
        if (value == null) return null;
        var result = new StringBuilder();
        const int limit = FormatPreview.TextLimit;
        void Quote(string text)
        {
            result.Append('"');
            foreach (char c in text)
            {
                if (result.Length > limit && !char.IsLowSurrogate(c)) return;
                switch (c)
                {
                    case '\\': result.Append(@"\\"); break;
                    case '"': result.Append("\\\""); break;
                    case '\r': result.Append(@"\r"); break;
                    case '\n': result.Append(@"\n"); break;
                    case '\t': result.Append(@"\t"); break;
                    default:
                        if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                            result.Append(@"\u").Append(((int)c).ToString("x4", Stable));
                        else result.Append(c);
                        break;
                }
            }
            result.Append('"');
        }

        void Write(object node, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (result.Length > limit) return;
            if (node == End) { result.Append('…'); return; }
            if (node is string text) { Quote(text); return; }
            if (node is Scalar atom) { result.Append(atom.Display); return; }
            int index = 0;
            void Next()
            {
                if (index++ > 0) result.Append(',');
                result.Append("\r\n").Append(' ', depth * 2 + 2);
            }
            bool map = node is SortedDictionary<string, object>;
            result.Append(map ? '{' : '[');
            if (node is SortedDictionary<string, object> fields)
            {
                foreach (var item in fields)
                {
                    if (result.Length > limit) break;
                    Next();
                    Quote(item.Key);
                    result.Append(" = ");
                    Write(item.Value, depth + 1);
                }
            }
            else if (node is List<object> array)
            {
                foreach (var child in array)
                {
                    if (result.Length > limit) break;
                    Next();
                    Write(child, depth + 1);
                }
            }
            if (index > 0) result.Append("\r\n").Append(' ', depth * 2);
            result.Append(map ? '}' : ']');
        }
        Write(value, 0);
        if (result.Length > 0 && char.IsHighSurrogate(result[result.Length - 1])) result.Length--;
        var encoded = Utf8.GetBytes(result.ToString());
        cut |= encoded.Length > limit;
        return FormatPreview.Decode(encoded, 0, Math.Min(limit, encoded.Length), Utf8, cut) +
            (cut ? Words.Truncated : "");
    }
}
