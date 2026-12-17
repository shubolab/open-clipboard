using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    private static readonly string[] MacKinds = ["text", "richText", "image", "link", "file", "color"];

    // Main still writes this compact shape whenever the modern condition
    // array is representable in the old editor. Normalize into the same
    // checked nodes before mapping; never ignore an unknown property.
    private static XElement ExpandSimple(XElement root)
    {
        if ((string?)root.Attribute("type") != "object" ||
            root.Elements().GroupBy(node => node.Name).Any(set => set.Count() != 1) ||
            root.Elements().Any(node => node.Name.NamespaceName.Length != 0 || node.Name.LocalName is not
                ("search" or "kinds" or "sourceBundleIDs" or "maxAgeDays" or "fileExtensions"))) throw Bad();
        static XElement Element(string name, string type, object value) =>
            new(name, new XAttribute("type", type), value);
        var array = Element("conditions", "array", "");
        void Add(string from, string name, string type, bool optional = false)
        {
            var node = root.Element(from);
            if (optional && (node == null || (string?)node.Attribute("type") == "null")) return;
            if (node == null || (string?)node.Attribute("type") != type) throw Bad();
            if (type == "string" && node.Value.Length == 0 || type == "array" && !node.HasElements) return;
            var value = new XElement(node) { Name = "_0" };
            array.Add(Element("item", "object", Element(name, "object", value)));
        }
        Add("search", "historySearch", "string");
        Add("kinds", "kinds", "array");
        Add("sourceBundleIDs", "sourceApps", "array");
        Add("maxAgeDays", "pastDays", "number", true);
        Add("fileExtensions", "fileExtensions", "array", true);
        return Element("root", "object", new[] { Element("matchMode", "string", "all"), array });
    }

    // Read Swift Codable's associated-value objects. If any condition has
    // no equivalent, skip the entire group, never weaken an AND or an OR.
    private static ClipGroup? Filter(string name, byte[] data, Dictionary<string, string> names)
    {
        try
        {
            int start = JsonEnvelope.Start(data);
            var quotas = new XmlDictionaryReaderQuotas
            {
                MaxDepth = 11, MaxStringContentLength = 4096, MaxArrayLength = 1024,
                MaxBytesPerRead = 16384, MaxNameTableCharCount = 16384
            };
            using var input = JsonReaderWriterFactory.CreateJsonReader(data, start, data.Length - start,
                Encoding.UTF8, quotas, null);
            var root = XElement.Load(input, LoadOptions.PreserveWhitespace);
            if (root.Element("conditions") == null && root.Element("matchMode") == null) root = ExpandSimple(root);
            static XElement Need(XElement? node, string type) =>
                node != null && (string?)node.Attribute("type") == type ? node : throw Bad();
            static XElement Only(XElement node) => Need(node, "object").Elements().Count() == 1
                ? node.Elements().First() : throw Bad();
            static XElement Argument(XElement node) => Only(node).Name == "_0" ? node.Element("_0")! : throw Bad();
            static string Word(XElement node) => Need(node, "string").Value;
            static string List(XElement node, Func<string,string> map)
            {
                var values = Need(node, "array").Elements().Select(x => map(Word(x))).ToArray();
                if (values.Length is < 1 or > 128 ||
                    values.Any(v => string.IsNullOrWhiteSpace(v) || v.IndexOfAny([',','，',';','；','\n','\r','\0']) >= 0))
                    throw Bad();
                return string.Join(",", values.Distinct());
            }
            static string Mapped(string[] keys, string[] labels, string key)
            {
                int index = Array.IndexOf(keys, key);
                return index < 0 ? throw Bad() : labels[index];
            }
            static string Period(XElement value) => Mapped(PasteNow.Periods, SmartRule.Dates, Word(value));
            static string Day(XElement value)
            {
                double seconds = double.Parse(Need(value, "number").Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                return PasteNow.Date(seconds).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            static string Portable(XElement node)
            {
                var kind = Only(node);
                return kind.Name.LocalName switch
                {
                    "dynamicDate" => Period(Argument(kind)), "staticDate" => Day(Argument(kind)), _ => throw Bad()
                };
            }
            if (Need(root, "object").Elements().Count() != 2) return null;
            string mode = Need(root.Element("matchMode"), "string").Value;
            var conditions = Need(root.Element("conditions"), "array").Elements().ToArray();
            if (mode is not ("all" or "any") || conditions.Length is < 1 or > 32) return null;
            var rules = new List<SmartRule>();
            foreach (var condition in conditions)
            {
                var type = Only(condition);
                var value = Argument(type);
                SmartRule rule = type.Name.LocalName switch
                {
                    "historySearch" => new(RuleField.HistorySearch, Word(value)),
                    "containsText" => new(RuleField.Contains, Word(value)),
                    "kinds" => new(RuleField.Kind, List(value, v => Mapped(MacKinds, SmartRule.Kinds, v))),
                    "sourceApps" => new(RuleField.Source, List(value, id => names.TryGetValue(id, out var app) ? app : id)),
                    "pastDays" => new(RuleField.PastDays, Need(value, "number").Value),
                    "calendarPeriod" => new(RuleField.Date, Period(value)),
                    "date" => new(RuleField.Date, Day(value)),
                    "pasteNowCreationDate" => new(RuleField.PortableDate, Portable(value)),
                    "pasteNowContainsText" => new(RuleField.Body, Word(value)),
                    "pasteNowUniformType" => new(RuleField.UniformType, Word(value)),
                    "pasteNowFileExtension" => new(RuleField.FileSuffix, Word(value)),
                    "fileExtensions" => new(RuleField.Extension, List(value, v => v)),
                    _ => throw Bad()
                };
                rule.Validate();
                rules.Add(rule);
            }
            string fingerprint = mode + string.Concat(rules.Select(rule => $"{(int)rule.Field}:{rule.Value.Length}:{rule.Value}"));
            var group = new ClipGroup(PasteNow.Label(name, 40), rules.ToArray(), mode == "any",
                "macs-" + PasteNow.Hash(name + "\0" + fingerprint));
            group.Validate();
            return group;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or XmlException or OverflowException or FormatException)
        {
            return null;
        }
    }
}
