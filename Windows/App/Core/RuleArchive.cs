using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace OpenClipboard.Core;

// Mirrors ClipboardExclusionArchive v1 on macOS. Application identifiers and
// native clipboard format names are platform-specific and are never guessed.
internal static class RuleArchive
{
    private const int ByteLimit = 1024 * 1024;
    private const string Identity = "dev.openclipboard.content-exclusions";
    private static readonly string[] Fields = ["text", "filename", "path", "pasteboardType", "sourceApp"];
    private static readonly string[] Operations = ["contains", "isExactly", "startsWith", "endsWith", "filenameGlob", "regularExpression"];

    [DataContract]
    private sealed class Envelope
    {
        [DataMember(IsRequired = true)] public string format = Identity;
        [DataMember(IsRequired = true)] public int version = 1;
        [DataMember(IsRequired = true)] public Item[] rules = [];
    }

    [DataContract]
    private sealed class Item
    {
        [DataMember(IsRequired = true)] public string id = "";
        [DataMember(IsRequired = true)] public bool isEnabled;
        [DataMember(IsRequired = true)] public string field = "";
        [DataMember(IsRequired = true)] public string operation = "";
        [DataMember(IsRequired = true)] public string pattern = "";
        [DataMember(IsRequired = true)] public bool caseSensitive;
        [DataMember(EmitDefaultValue = false)] public string? name;
        [DataMember(EmitDefaultValue = false)] public string? pasteNowKind;
        [DataMember(EmitDefaultValue = false)] public string? presetID;

        public Item(Exclusion rule)
        {
            id = Guid.Parse(rule.Id).ToString("D");
            field = Fields[(int)rule.Field];
            operation = Operations[(int)rule.Comparison];
            isEnabled = rule.Enabled;
            caseSensitive = rule.CaseSensitive;
            pattern = rule.Pattern;
            name = rule.Name == "" ? null : rule.Name;
            pasteNowKind = rule.PasteNowKind;
            presetID = rule.PresetId;
        }

        internal Exclusion ToRule()
        {
            if (!Guid.TryParseExact(id, "D", out Guid uuid)) throw new InvalidDataException("规则标识无效。");
            return new Exclusion((ExclusionField)Array.IndexOf(Fields, field),
                (Comparison)Array.IndexOf(Operations, operation), pattern, name ?? "", caseSensitive, isEnabled,
                uuid.ToString("N"), pasteNowKind, pasteNowKind == null ? null : presetID);
        }
    }

    internal static void Write(Stream file, Exclusion[] rules)
    {
        Exclusion.CheckAll(rules);
        using var data = new MemoryStream();
        new DataContractJsonSerializer(typeof(Envelope)).WriteObject(data,
            new Envelope { rules = rules.Select(r => new Item(r)).ToArray() });
        if (data.Length > ByteLimit) throw new InvalidDataException("排除规则文件超过 1 MiB。");
        data.Position = 0;
        data.CopyTo(file);
    }

    internal static Exclusion[] Read(Stream file)
    {
        if (!file.CanSeek || file.Length > ByteLimit) throw new InvalidDataException("请选择不超过 1 MiB 的 JSON 规则文件。");
        var limits = new XmlDictionaryReaderQuotas
        {
            MaxDepth = 12, MaxArrayLength = 256, MaxStringContentLength = 4096,
            MaxBytesPerRead = 8192, MaxNameTableCharCount = 16384
        };
        try
        {
            using var input = new BinaryReader(file, System.Text.Encoding.UTF8, true);
            var bytes = input.ReadBytes((int)file.Length);
            int start = JsonEnvelope.Start(bytes);
            using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, start, bytes.Length - start,
                System.Text.Encoding.UTF8, limits, null);
            var serializer = new DataContractJsonSerializer(typeof(Envelope));
            if (serializer.ReadObject(reader) is not Envelope data || data.format != Identity || data.version != 1 ||
                data.rules == null || data.rules.Any(item => item == null) || reader.Read())
                throw new InvalidDataException("请选择 Open Clipboard 的第 1 版内容排除规则文件。");
            if (data.rules.Length > Exclusion.Limit) throw new InvalidDataException("排除规则数量超过 128 条。");
            var result = data.rules.Select(item => item.ToRule()).ToArray();
            Exclusion.CheckAll(result);
            return result;
        }
        catch (Exception error) when (error is SerializationException or XmlException or ArgumentException or FormatException)
        {
            throw new InvalidDataException("无法读取规则，请检查文件格式。");
        }
    }

    internal static Exclusion[] Merge(Exclusion[] existing, Exclusion[] incoming)
    {
        var merged = existing.ToList();
        foreach (var rule in incoming)
        {
            if (merged.Any(r => r.SameAs(rule))) continue;
            merged.Add(merged.Any(r => r.Id == rule.Id) ? rule.NewId() : rule);
        }
        Exclusion.CheckAll(merged.ToArray());
        return merged.ToArray();
    }
}
