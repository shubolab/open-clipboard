using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    private static string Quote(string value)
    {
        using var buffer = new MemoryStream();
        new DataContractJsonSerializer(typeof(string)).WriteObject(buffer, value);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // The tag and field names are constants. All string values go through
    // the JSON serializer, including application names and user-entered text.
    private static byte[]? EncodeRule(ClipGroup group, Dictionary<string, List<string>> sources)
    {
        string Tagged(string tag, string value) => "{\"" + tag + "\":{\"_0\":" + value + "}}";
        string ArrayOf(IEnumerable<string> values) => "[" + string.Join(",", values.Distinct().Select(Quote)) + "]";
        string Source(string name) => PasteNow.Bundle(name);
        var conditions = new List<string>();
        foreach (var rule in group.Rules)
        {
            rule.Validate();
            string value = rule.Value;
            switch (rule.Field)
            {
                case RuleField.Kind:
                    conditions.Add(Tagged("kinds", ArrayOf(value.Split(',').Select(v => MacKinds[Array.IndexOf(SmartRule.Kinds, v)]))));
                    break;
                case RuleField.Source:
                    var apps = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string app in rule.SourceValues)
                    {
                        if (sources.TryGetValue(app, out var found)) foreach (string id in found) apps.Add(Source(id));
                        else apps.Add(Source(app));
                    }
                    if (apps.Count is < 1 or > 128) return null;
                    conditions.Add(Tagged("sourceApps", ArrayOf(apps)));
                    break;
                case RuleField.Extension:
                    var suffixes = value.Split([',','，',';','；','\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Trim().TrimStart('*', '.')).Distinct().ToArray();
                    if (suffixes.Length is < 1 or > 64 || suffixes.Any(s => s.Split('.').Any(part => part.Length == 0) ||
                        Encoding.UTF8.GetByteCount(s) > 1024 ||
                        Encoding.UTF8.GetByteCount(s.ToLowerInvariant().Normalize()) > 1024 ||
                        s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ||
                            "/\\*?".Contains(c)))) return null;
                    conditions.Add(Tagged("fileExtensions", ArrayOf(suffixes)));
                    break;
                case RuleField.PastDays:
                    if (!rule.Days(out int days)) return null;
                    conditions.Add(Tagged("pastDays", days.ToString(CultureInfo.InvariantCulture)));
                    break;
                case RuleField.PortableDate:
                case RuleField.Date:
                    int index = Array.IndexOf(SmartRule.Dates, value);
                    bool dynamicDate = index >= 0;
                    string date;
                    if (dynamicDate) date = Quote(PasteNow.Periods[index]);
                    else
                    {
                        var local = DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal).AddHours(12);
                        date = (local.ToUniversalTime() - PasteNow.Date(0)).TotalSeconds.ToString("R", CultureInfo.InvariantCulture);
                    }
                    conditions.Add(rule.Field == RuleField.Date ?
                        Tagged(dynamicDate ? "calendarPeriod" : "date", date) :
                        Tagged("pasteNowCreationDate", Tagged(dynamicDate ? "dynamicDate" : "staticDate", date)));
                    break;
                default:
                    string? name = rule.Field switch
                    {
                        RuleField.UniformType => "pasteNowUniformType",
                        RuleField.Body => "pasteNowContainsText",
                        RuleField.FileSuffix => "pasteNowFileExtension",
                        RuleField.Contains => "containsText",
                        RuleField.HistorySearch => "historySearch",
                        _ => null
                    };
                    if (name == null) return null;
                    conditions.Add(Tagged(name, Quote(value)));
                    break;
            }
        }
        string json = "{\"matchMode\":\"" + (group.Any ? "any" : "all") + "\",\"conditions\":[" +
            string.Join(",", conditions) + "]}";
        var bytes = Encoding.UTF8.GetBytes(json);
        return bytes.Length > 65536 ? null : bytes;
    }
}
