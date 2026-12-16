using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

internal static partial class PasteNow
{
    // Keep the original JSON primitive types. Missing or malformed flags
    // must never become an implicitly enabled filter.
    [DataContract]
    private sealed class ExclusionData
    {
        [DataMember(EmitDefaultValue = false)] public string? appBundleID;
        [DataMember(EmitDefaultValue = false)] public bool? enabled;
        [DataMember(EmitDefaultValue = false)] public string? id;
        [DataMember(EmitDefaultValue = false)] public string? kind;
        [DataMember(EmitDefaultValue = false)] public string? pattern;
        [DataMember(EmitDefaultValue = false)] public string? name;
        [DataMember(EmitDefaultValue = false)] public bool? isCaseSensitive;
        [DataMember(EmitDefaultValue = false)] public string? presetID;
    }

    private static ExclusionData[] ReadFamily(XmlDictionaryReader reader, Document source, CancellationToken token)
    {
        var result = new List<ExclusionData>();
        int seen = 0;
        reader.ReadStartElement();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            token.ThrowIfCancellationRequested();
            if (++seen > 512 || reader.GetAttribute("type") != "object")
            {
                source.InvalidRules++;
                reader.Skip();
                continue;
            }
            var fields = new HashSet<string>();
            var rule = new ExclusionData();
            bool valid = true;
            reader.ReadStartElement();
            while (reader.MoveToContent() == XmlNodeType.Element)
            {
                string key = reader.LocalName;
                if (key is not ("appBundleID" or "enabled" or "id" or "kind" or "pattern" or "name" or "isCaseSensitive" or "presetID"))
                { reader.Skip(); continue; }
                if (!fields.Add(key)) valid = false;
                string? type = reader.GetAttribute("type");
                if (type == "null") { reader.Skip(); continue; }
                if (key is "enabled" or "isCaseSensitive")
                {
                    if (type != "boolean") { valid = false; reader.Skip(); continue; }
                    bool flag = reader.ReadElementContentAsBoolean();
                    if (key == "enabled") rule.enabled = flag;
                    else rule.isCaseSensitive = flag;
                    continue;
                }
                if (type != "string") { valid = false; reader.Skip(); continue; }
                string value = reader.ReadElementContentAsString();
                if (value.Length > 1024) { valid = false; continue; }
                switch (key)
                {
                    case "appBundleID": rule.appBundleID = value; break;
                    case "id": rule.id = value; break;
                    case "kind": rule.kind = value; break;
                    case "pattern": rule.pattern = value; break;
                    case "name": rule.name = value; break;
                    case "presetID": rule.presetID = value; break;
                }
            }
            reader.ReadEndElement();
            if (valid) result.Add(rule);
            else source.InvalidRules++;
        }
        reader.ReadEndElement();
        return result.ToArray();
    }

    // Match exact identifiers, never a display name or a path supplied in
    // applications[]. Other platforms' identifiers are reported as skipped.
    private static readonly (string Bundle, string Process)[] AppMap =
    [
        ("com.google.Chrome", "chrome"),
        ("com.microsoft.edgemac", "msedge"),
        ("org.mozilla.firefox", "firefox"),
        ("com.microsoft.Excel", "EXCEL"),
        ("com.microsoft.Word", "WINWORD"),
        ("com.microsoft.Powerpoint", "POWERPNT")
    ];

    private static string? IdentifierFor(string process) =>
        Array.Find(AppMap, a => a.Process.Equals(ProcessNames.Stem(process), StringComparison.OrdinalIgnoreCase)).Bundle;

    private static Exclusion? ApplicationRule(ExclusionData? data)
    {
        if (data?.enabled is not bool enabled || data.appBundleID is not string key) return null;
        var process = Array.Find(AppMap, a => a.Bundle == key).Process;
        return process == null ? null : new Exclusion(ExclusionField.Application, Comparison.Exact, process, enabled: enabled);
    }

    private static Exclusion? ContentRule(ExclusionData? data)
    {
        if (data?.enabled is not bool enabled || data.isCaseSensitive is not bool sensitive ||
            data.kind is not string kind || PasteNowCondition.From(kind) is not { } pair ||
            data.pattern is not string pattern || Utf8.GetByteCount(pattern) > Exclusion.PatternLimit)
            return null;
        if (data.name is string label && Utf8.GetByteCount(label) > 1024) return null;
        string? identity = null;
        if (data.id is string value)
        {
            if (!Guid.TryParseExact(value, "D", out var id)) return null;
            identity = id.ToString("N");
        }
        var result = new Exclusion(pair.Field, pair.Op, pattern, Label(data.name, 48),
            sensitive, enabled, identity, kind, data.presetID);
        try { result.Validate(); return result; }
        catch (InvalidDataException) { return null; }
    }

    private static Exclusion[] ReadRules(Document data, CancellationToken token)
    {
        var valid = new List<Exclusion>();
        foreach (var entry in data.excludeRules)
        {
            token.ThrowIfCancellationRequested();
            if (ApplicationRule(entry) is { } rule) valid.Add(rule);
        }
        foreach (var entry in data.contentExcludeRules ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (ContentRule(entry) is { } rule) valid.Add(rule);
        }
        return valid.ToArray();
    }

    internal sealed class RuleReview(Preferences settings, Exclusion[] included, int skipped, int duplicates, int overflow,
        Incoming? batch = null)
    {
        internal Incoming? Batch { get; } = batch;
        private readonly Exclusion[] original = settings.Rules.ToArray();
        private readonly string blocked = settings.Exclusions;
        internal Exclusion[] Included { get; } = included;
        internal int Skipped { get; } = skipped;
        internal int Duplicates { get; } = duplicates;
        internal int Overflow { get; } = overflow;
        internal int Total => Included.Length + Skipped + Duplicates + Overflow;

        internal void CheckCurrent(Preferences current)
        {
            if (current.Exclusions != blocked || !original.SequenceEqual(current.Rules))
                throw new InvalidOperationException("排除规则已变化，请重新选择文件并核对。");
        }
    }

    internal static RuleReview ReviewImport(Incoming batch, Preferences settings)
    {
        var accepted = new List<Exclusion>();
        var all = settings.Rules.ToList();
        int duplicates = 0, overflow = 0;
        foreach (var candidate in batch.PortableRules)
        {
            bool app = candidate.Field == ExclusionField.Application;
            if (app && settings.IsExcluded(candidate.Pattern) || all.Any(r => r.SameAs(candidate) ||
                app && r.Field == ExclusionField.Application && r.Comparison == Comparison.Exact && !r.CaseSensitive &&
                ProcessNames.Stem(r.Pattern).Equals(candidate.Pattern, StringComparison.OrdinalIgnoreCase)))
            {
                duplicates++;
                continue;
            }
            if (all.Count >= Exclusion.Limit) { overflow++; continue; }
            var next = all.Any(r => r.Id == candidate.Id) ? candidate.NewId() : candidate;
            all.Add(next);
            accepted.Add(next);
        }
        return new RuleReview(settings, accepted.ToArray(), batch.Exclusions - batch.PortableRules.Length, duplicates, overflow, batch);
    }

    internal static RuleReview ReviewExport(Preferences settings)
    {
        int skipped = 0, duplicates = 0;
        var apps = new Dictionary<string, Exclusion>(StringComparer.Ordinal);
        var content = new List<Exclusion>();
        void App(Exclusion rule)
        {
            if (IdentifierFor(rule.Pattern) is not string id) { skipped++; return; }
            if (apps.TryGetValue(id, out var existing))
            {
                duplicates++;
                if (existing.Enabled) return;
            }
            apps[id] = rule;
        }
        foreach (var name in ProcessNames.Read(settings.Exclusions))
            App(new Exclusion(ExclusionField.Application, Comparison.Exact, name));
        foreach (var rule in settings.Rules)
        {
            if (rule is { Field: ExclusionField.Application, Comparison: Comparison.Exact, CaseSensitive: false }) App(rule);
            else if (rule.PasteNowKind != null)
            {
                int index = content.FindIndex(r => r.SameAs(rule));
                if (index < 0) content.Add(rule);
                else
                {
                    duplicates++;
                    if (rule.Enabled) content[index] = rule;
                }
            }
            else skipped++;
        }
        return new RuleReview(settings, apps.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Value)
            .Concat(content).ToArray(), skipped, duplicates, 0);
    }

    private static void IncludeRules(Document data, RuleReview review)
    {
        data.excludeRules = review.Included.Where(r => r.Field == ExclusionField.Application)
            .Select(r => new ExclusionData { appBundleID = IdentifierFor(r.Pattern), enabled = r.Enabled }).ToArray();
        data.contentExcludeRules = review.Included.Where(r => r.PasteNowKind != null)
            .Select(r => new ExclusionData
            {
                id = Guid.Parse(r.Id).ToString("D"), kind = r.PasteNowKind, pattern = r.Pattern,
                name = r.Name.Length == 0 ? null : r.Name, isCaseSensitive = r.CaseSensitive,
                enabled = r.Enabled, presetID = r.PresetId
            }).ToArray();
    }
}
