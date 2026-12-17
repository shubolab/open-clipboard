using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;

namespace OpenClipboard.Core;

internal static partial class PasteNow
{
    private const int MaxFilter = 64 * 1024;
    internal static readonly string[] Periods = ["today", "yesterday", "thisWeek", "thisMonth", "thisYear"];

    // Inspect every predicate, including its keys. Ignoring just the unsupported
    // half of an AND/OR would silently change which clips the list exposes.
    private static ClipGroup? ReadFilter(Collection list, Dictionary<string, string> names)
    {
        if (list.filterRuleData == null || list.filterRuleData.Length > 4 * ((MaxFilter + 2) / 3)) return null;
        try
        {
            var data = Convert.FromBase64String(list.filterRuleData);
            if (data.Length > MaxFilter) return null;
            int start = JsonEnvelope.Start(data);
            var quotas = new XmlDictionaryReaderQuotas
            {
                MaxDepth = 10, MaxArrayLength = 32, MaxStringContentLength = 4096,
                MaxBytesPerRead = 16384, MaxNameTableCharCount = 16384
            };
            // No XML input is accepted. This reader exposes the JSON token
            // tree, keeping unknown predicates visible for strict rejection.
            using var input = JsonReaderWriterFactory.CreateJsonReader(data, start, data.Length - start, Utf8, quotas, null);
            var root = XElement.Load(input, LoadOptions.PreserveWhitespace);
            static string? Type(XElement e) => (string?)e.Attribute("type");
            var mode = root.Element("composeType");
            var predicates = root.Element("predicateTypes");
            if (Type(root) != "object" || root.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1) ||
                root.Element("ruleName") is not XElement label || Type(label) != "string" ||
                mode == null || Type(mode) != "number" || mode.Value is not ("0" or "1") ||
                predicates == null || Type(predicates) != "array" || predicates.Elements().Count() is < 1 or > 32) return null;
            var rules = new List<SmartRule>();
            foreach (var item in predicates.Elements())
            {
                if (Type(item) != "object" || item.Elements().Count() != 1) return null;
                var field = item.Elements().Single();
                string value = field.Value;
                if (field.Name == "appBundleID" && Type(field) == "string")
                {
                    if (value.Length == 0 || Utf8.GetByteCount(value) > 512) return null;
                    if (names.TryGetValue(value, out var mapped) && mapped != "") value = mapped;
                    if (value.IndexOfAny([',', '，', ';', '；', '\n', '\r']) >= 0) return null;
                    rules.Add(new SmartRule(RuleField.Source, value));
                }
                else if (field.Name == "containText" && Type(field) == "string")
                    rules.Add(new SmartRule(RuleField.Body, value));
                else if (field.Name == "fileExtension" && Type(field) == "string")
                    rules.Add(new SmartRule(RuleField.FileSuffix, value));
                else if (field.Name == "uniformType" && Type(field) == "string")
                    rules.Add(new SmartRule(RuleField.UniformType, value));
                else if (field.Name == "creationDate" && Type(field) == "object" && field.Elements().Count() == 1)
                {
                    var date = field.Elements().Single();
                    int index = Array.IndexOf(Periods, date.Value);
                    if (date.Name == "dynamicDate" && Type(date) == "string" && index >= 0)
                        rules.Add(new SmartRule(RuleField.PortableDate, SmartRule.Dates[index]));
                    else if (date.Name == "staticDate" && Type(date) == "number" &&
                        double.TryParse(date.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                        rules.Add(new SmartRule(RuleField.PortableDate, Date(seconds).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                    else return null;
                }
                else return null;
            }
            var group = new ClipGroup(Label(list.name, 40), rules.ToArray(), mode.Value == "0", "pns-" + Hash(list.name));
            group.Validate();
            return group;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidDataException or XmlException or OverflowException)
        {
            return null;
        }
    }

    [DataContract]
    private sealed class RuleData
    {
        [DataMember] internal string ruleName = "";
        [DataMember] internal int composeType;
        [DataMember] internal Predicate[] predicateTypes = [];
    }

    [DataContract]
    private sealed class Predicate
    {
        [DataMember(EmitDefaultValue = false)] internal string? appBundleID;
        [DataMember(EmitDefaultValue = false)] internal string? containText;
        [DataMember(EmitDefaultValue = false)] internal string? fileExtension;
        [DataMember(EmitDefaultValue = false)] internal string? uniformType;
        [DataMember(EmitDefaultValue = false)] internal When? creationDate;
    }

    [DataContract]
    private sealed class When
    {
        [DataMember(EmitDefaultValue = false)] internal string? dynamicDate;
        [DataMember(EmitDefaultValue = false)] internal double? staticDate;
    }

    private static string? WriteFilter(ClipGroup group, string name, Dictionary<string, Application> apps,
        Dictionary<string, List<string>> sources)
    {
        var predicates = new List<Predicate>();
        var referenced = new HashSet<string>();
        bool any = group.Any;
        foreach (var rule in group.Rules)
        {
            if (rule.Field is RuleField.Date or RuleField.PortableDate)
            {
                int index = Array.IndexOf(SmartRule.Dates, rule.Value);
                if (index >= 0)
                    predicates.Add(new Predicate { creationDate = new When { dynamicDate = Periods[index] } });
                else
                {
                    // Local noon avoids a DST change at a midnight boundary.
                    DateTime at = DateTime.ParseExact(rule.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddHours(12);
                    predicates.Add(new Predicate { creationDate = new When { staticDate = (at.ToUniversalTime() - Epoch).TotalSeconds } });
                }
            }
            else if (rule.Field == RuleField.Body) predicates.Add(new Predicate { containText = rule.Value });
            else if (rule.Field == RuleField.FileSuffix) predicates.Add(new Predicate { fileExtension = rule.Value });
            else if (rule.Field == RuleField.UniformType) predicates.Add(new Predicate { uniformType = rule.Value });
            else if (rule.Field == RuleField.Source)
            {
                var values = rule.SourceValues.SelectMany(v => sources.TryGetValue(v, out var matches) ?
                    (IEnumerable<string>)matches : [v]).Distinct().Take(33).ToArray();
                if (values.Length > 1)
                {
                    if (!group.Any && group.Rules.Length > 1) return null;
                    any = true;
                }
                foreach (string value in values)
                {
                    if (value.Length > 256) return null;
                    referenced.Add(value);
                    predicates.Add(new Predicate { appBundleID = Bundle(value) });
                }
            }
            else return null;
            if (predicates.Count > 32) return null;
        }
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(RuleData)).WriteObject(stream, new RuleData
        {
            ruleName = name, composeType = any ? 0 : 1, predicateTypes = predicates.ToArray()
        });
        if (stream.Length > MaxFilter) return null;
        foreach (var source in referenced)
        {
            string bundle = Bundle(source);
            apps[bundle] = new Application { bundleID = bundle, name = source };
        }
        return Convert.ToBase64String(stream.ToArray());
    }
}
