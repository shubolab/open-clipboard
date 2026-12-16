using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

// The portable interchange contract follows ClipboardCore's PasteNowExport and
// PasteNowImport. Never read Swift archives, SQLite or CLR types from a JSON
// file. Apple's Date numbers are seconds since 2001-01-01, not Unix seconds.
internal static partial class PasteNow
{
    internal const int MaxBytes = 32 * 1024 * 1024, MaxItems = 10000, MaxLists = 512;
    private const int MaxPayload = 16 * 1024 * 1024;
    private const string Pins = "📌";
    internal const string HoldingKey = "PasteNow.Imported";
    private const string PlainType = "public.utf8-plain-text";
    private static readonly DateTime Epoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [DataContract]
    private sealed class Document
    {
        [DataMember(IsRequired = true)] public Item[] items = [];
        [DataMember(IsRequired = true)] public Collection[] lists = [];
        [DataMember(IsRequired = true)] public Application[] applications = [];
        [DataMember(IsRequired = true)] public ExclusionData[] excludeRules = [];
        [DataMember] public ExclusionData[]? contentExcludeRules = null;
        internal int InvalidRules;
    }

    [DataContract]
    private sealed class Collection
    {
        [DataMember(IsRequired = true)] public string name = "";
        [DataMember(IsRequired = true)] public short listType = 0;
        [DataMember] public short? sortType = null;
        [DataMember] public short sortWeight = 0;
        [DataMember] public short listStyle = 0;
        [DataMember(EmitDefaultValue = false)] public string? filterRuleData = null;
    }

    [DataContract]
    private sealed class Application
    {
        [DataMember(IsRequired = true)] public string bundleID = "";
        [DataMember(IsRequired = true)] public string name = "";
        [DataMember] public string path = "";
        [DataMember] public string icon = "";
    }

    [DataContract]
    private sealed class Item
    {
        [DataMember(IsRequired = true)] public string checksum = "";
        [DataMember(IsRequired = true)] public string baseUniformType = "";
        [DataMember(IsRequired = true)] public double timestamp = 0;
        [DataMember(IsRequired = true)] public Representation[] pasteItemDataStructArray = [];
        [DataMember(EmitDefaultValue = false)] public string? secondaryUniformType = null;
        [DataMember(EmitDefaultValue = false)] public string? appBundleID = null;
        [DataMember(EmitDefaultValue = false)] public string? title = null;
        [DataMember(EmitDefaultValue = false)] public string? text = null;
        [DataMember(EmitDefaultValue = false)] public string? urlData = null;
        [DataMember(EmitDefaultValue = false)] public string? rtfData = null;
        [DataMember(EmitDefaultValue = false)] public string? listName = null;
        [DataMember(EmitDefaultValue = false)] public long? sortOrder = null;
        [DataMember] public bool? removedFromAll = false;
        [DataMember] public int colorHex = 0;
        [DataMember] public long copyCount = 1;
    }

    [DataContract]
    private sealed class Representation
    {
        [DataMember(IsRequired = true)] public string type = "";
        [DataMember(IsRequired = true)] public string data = "";
    }

    private static string Hash(string text)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(text)), 0, 20).Replace("-", "").ToLowerInvariant();
    }

    private static DateTime Date(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds)) throw Bad();
        return Epoch.AddTicks(checked((long)Math.Round(seconds * TimeSpan.TicksPerSecond)));
    }

    private static string Label(string? input, int limit)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        string value = new string(input!.Take(limit).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        if (value.Length > 0 && char.IsHighSurrogate(value[value.Length - 1])) value = value.Substring(0, value.Length - 1);
        Utf8.GetByteCount(value);
        return value;
    }

    private static InvalidDataException Bad() =>
        new("无法读取 PasteNow JSON。请选择从 Open Clipboard 或 PasteNow 导出的完整历史文件。");

    // Parse each family independently in one bounded pass. History arrays
    // remain strict, optional rule rows are counted and skipped one at a time.
    private static Document Decode(byte[] bytes, CancellationToken token)
    {
        var quotas = new XmlDictionaryReaderQuotas
        {
            MaxDepth = 12, MaxArrayLength = MaxItems, MaxStringContentLength = bytes.Length,
            MaxBytesPerRead = 16384, MaxNameTableCharCount = 32768
        };
        int start = JsonEnvelope.Start(bytes);
        using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, start, bytes.Length - start, Encoding.UTF8, quotas, null);
        T[] ArrayOf<T>()
        {
            if (reader.GetAttribute("type") != "array") throw Bad();
            var serializer = new DataContractJsonSerializer(typeof(T[]), new DataContractJsonSerializerSettings
            {
                MaxItemsInObjectGraph = 600000, IgnoreExtensionDataObject = true
            });
            return serializer.ReadObject(reader, false) as T[] ?? throw Bad();
        }

        if (reader.MoveToContent() != XmlNodeType.Element || reader.GetAttribute("type") != "object") throw Bad();
        reader.ReadStartElement();
        var document = new Document();
        var seen = new HashSet<string>();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            token.ThrowIfCancellationRequested();
            string field = reader.LocalName;
            if (field is not ("items" or "lists" or "applications" or "excludeRules" or "contentExcludeRules"))
            { reader.Skip(); continue; }
            if (!seen.Add(field)) throw Bad();
            switch (field)
            {
                case "items": document.items = ArrayOf<Item>(); break;
                case "lists": document.lists = ArrayOf<Collection>(); break;
                case "applications": document.applications = ArrayOf<Application>(); break;
                case "excludeRules":
                    if (reader.GetAttribute("type") != "array") throw Bad();
                    document.excludeRules = ReadFamily(reader, document, token);
                    break;
                case "contentExcludeRules":
                    if (reader.GetAttribute("type") == "array")
                        document.contentExcludeRules = ReadFamily(reader, document, token);
                    else
                    {
                        if (reader.GetAttribute("type") != "null") document.InvalidRules++;
                        reader.Skip();
                    }
                    break;
            }
        }
        reader.ReadEndElement();
        if (reader.MoveToContent() != XmlNodeType.None || !seen.Contains("items") || !seen.Contains("lists") ||
            !seen.Contains("applications") || !seen.Contains("excludeRules")) throw Bad();
        return document;
    }
}
