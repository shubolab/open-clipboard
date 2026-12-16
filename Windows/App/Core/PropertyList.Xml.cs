using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Xml;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    private static object ReadXml(byte[] bytes, Budget budget)
    {
        var encoding = XmlEncoding(bytes);
        // HGLOBAL allocations may be rounded up or explicitly NUL-terminated.
        int length = bytes.Length;
        if (encoding == Utf8)
        {
            while (length > 0 && bytes[length - 1] == 0) --length;
        }
        else
        {
            if (length % 2 == 1 && bytes[length - 1] == 0) --length;
            while (length > 1 && bytes[length - 1] == 0 && bytes[length - 2] == 0) length -= 2;
        }
        string xml = encoding.GetString(bytes, 0, length).TrimStart('\uFEFF');
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = DtdProcessing.Ignore,
            MaxCharactersInDocument = Limit, MaxCharactersFromEntities = 1,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        });

        bool At(string name) => reader.MoveToContent() == XmlNodeType.Element &&
            reader.Name == name && reader.NamespaceURI.Length == 0;

        object Value(int depth)
        {
            if (!budget.Enter(depth)) return End;
            if (reader.MoveToContent() != XmlNodeType.Element || reader.NamespaceURI.Length != 0) throw Invalid();
            string tag = reader.Name;
            if (tag is "dict" or "array")
            {
                bool empty = reader.IsEmptyElement;
                reader.ReadStartElement();
                object contents;
                if (tag == "dict")
                {
                    var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
                    while (!empty && At("key"))
                    {
                        string key = reader.ReadElementContentAsString();
                        if (!budget.Charge(key.Length)) break;
                        fields.Add(key, Value(depth + 1));
                        if (budget.Cut) break;
                    }
                    contents = fields;
                }
                else
                {
                    var values = new List<object>();
                    while (!empty && reader.MoveToContent() == XmlNodeType.Element)
                    {
                        values.Add(Value(depth + 1));
                        if (budget.Cut) break;
                    }
                    contents = values;
                }
                if (!empty && !budget.Cut) reader.ReadEndElement();
                return contents;
            }

            string text = reader.ReadElementContentAsString();
            if (tag == "string") return budget.Charge(text.Length) ? text : End;
            text = text.Trim();
            switch (tag)
            {
                case "true" when text.Length == 0: return Boolean(true);
                case "false" when text.Length == 0: return Boolean(false);
                case "data":
                    byte[] data = Convert.FromBase64String(text);
                    return budget.Data(data, 0, data.Length);
                case "integer" when text.Length is > 0 and <= 40:
                    var number = BigInteger.Parse(text, NumberStyles.AllowLeadingSign, Stable);
                    if (number < -(BigInteger.One << 127) || number >= (BigInteger.One << 127)) throw Invalid();
                    return new Scalar(number.ToString(Stable), integer: true);
                case "real" when text.Length is > 0 and <= 64:
                    return Real(double.Parse(text, NumberStyles.Float, Stable));
                case "date" when text.EndsWith("Z", StringComparison.Ordinal):
                    return Date(DateTime.ParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", Stable,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));
                default: throw Invalid();
            }
        }

        if (!At("plist") || reader.IsEmptyElement) throw Invalid();
        reader.ReadStartElement();
        var root = Value(0);
        if (!budget.Cut)
        {
            reader.ReadEndElement();
            if (reader.MoveToContent() != XmlNodeType.None) throw Invalid();
        }
        return root;
    }
}
