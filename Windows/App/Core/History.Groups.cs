using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    public ClipGroup[] Groups { get; private set; } = ClipGroup.Defaults();

    [DataContract]
    private sealed class Annotation
    {
        [DataMember] public string Title { get; set; } = "";
        [DataMember] public string[] Groups { get; set; } = [];
        [DataMember(EmitDefaultValue = false)] public bool Hidden { get; set; }
        [DataMember(EmitDefaultValue = false)] public string[]? SuggestedFormats { get; set; }
        [DataMember(EmitDefaultValue = false)] public Bookmark[]? LinkIndex { get; set; }
    }

    private static byte[] Encode<T>(T value)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
        return Protect(stream.ToArray());
    }

    private static T Decode<T>(byte[] bytes)
    {
        using var stream = new MemoryStream(Unprotect(bytes));
        return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
    }

    // Old installations need no row migration. Keep the entire group plan
    // encrypted, including rule values, order and names.
    private void PrepareGroups()
    {
        db.Execute("PRAGMA foreign_keys=ON");
        db.Execute("CREATE TABLE IF NOT EXISTS library (id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        db.Execute("CREATE TABLE IF NOT EXISTS annotations (id INTEGER PRIMARY KEY REFERENCES history(id) ON DELETE CASCADE, data BLOB NOT NULL)");
        using var query = db.Prepare("SELECT data FROM library WHERE id=1");
        if (!query.Read()) return;
        var groups = Decode<ClipGroup[]>(query.Bytes(0));
        ValidateGroups(groups);
        Groups = groups;
    }

    private void ReadAnnotations()
    {
        var indices = items.Select((c, i) => (c.Id, Index: i)).ToDictionary(v => v.Id, v => v.Index);
        using var query = db.Prepare("SELECT id, data FROM annotations");
        while (query.Read())
        {
            if (!indices.TryGetValue(query.Number(0), out int index)) continue;
            var note = Decode<Annotation>(query.Bytes(1));
            items[index] = items[index].With(title: note.Title, groups: ActiveGroups(note.Groups), hidden: note.Hidden,
                suggestedFormats: FormatHints.Validate(note.SuggestedFormats ?? []),
                linkIndex: note.LinkIndex != null && items[index].HasFormatting ? Bookmark.Validated(note.LinkIndex) : null);
        }
    }

    private string[] ActiveGroups(string[] keys) =>
        Groups.Where(g => g.Regular && keys.Contains(g.Key)).Select(g => g.Key).ToArray();

    private void WriteAnnotation(Clip clip)
    {
        if (!clip.Annotated)
            db.Execute("DELETE FROM annotations WHERE id=?", clip.Id);
        else db.Execute("INSERT OR REPLACE INTO annotations(id,data) VALUES(?,?)", clip.Id,
            Encode(new Annotation
            {
                Title = clip.Title, Groups = clip.Groups, Hidden = clip.Hidden, LinkIndex = clip.LinkIndex,
                SuggestedFormats = clip.SuggestedFormats.Length == 0 ? null : clip.SuggestedFormats
            }));
    }

    internal static void ValidateGroups(ClipGroup[] groups)
    {
        if (!groups.Any(g => g.Key == "All") || !groups.Any(g => g.Key == "Pinned") ||
            groups.Select(g => g.Key).Distinct().Count() != groups.Length)
            throw new InvalidDataException("分组信息不完整。");
        foreach (var group in groups) group.Validate();
        if (groups.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != groups.Length)
            throw new InvalidOperationException("已有同名分组，请换一个名称。");
    }

    private void SaveGroups(ClipGroup[] next, Action<List<Clip>>? update = null)
    {
        ValidateGroups(next);
        var blob = Encode(next);
        Change(list =>
        {
            update?.Invoke(list);
            db.Execute("INSERT OR REPLACE INTO library (id, data) VALUES (1, ?)", blob);
        });
        Groups = next;
    }

    private ClipGroup RequireGroup(string key) => Groups.FirstOrDefault(g => g.Key == key)
        ?? throw new InvalidOperationException("分组已被移除。");

    public void SaveGroup(ClipGroup group, long[]? add = null)
    {
        var old = Groups.FirstOrDefault(g => g.Key == group.Key);
        if (old != null && old.Smart != group.Smart)
            throw new InvalidOperationException("不能将普通分组与智能分组互换。");
        var members = add == null ? [] : Positions(add);
        if (add != null && !group.Regular) throw new InvalidOperationException("请选择普通分组。");
        SaveGroups(old == null ? [.. Groups, group] : Groups.Select(g => g == old ? group : g).ToArray(), list =>
        {
            foreach (int index in members) Replace(list, list[index], Membership(list[index], group, true), index);
        });
    }

    public void DeleteGroup(string key)
    {
        if (RequireGroup(key).SystemGroup) throw new InvalidOperationException("不能删除此分组。");
        SaveGroups(Groups.Where(g => g.Key != key).ToArray(), list =>
        {
            for (int i = 0; i < list.Count; ++i)
            {
                var clip = list[i];
                if (clip.Groups.Contains(key))
                    Replace(list, clip, clip.With(groups: clip.Groups.Where(k => k != key).ToArray()), i);
            }
        });
    }

    public void RestoreDefaults()
    {
        var next = Groups.ToList();
        foreach (var group in ClipGroup.Defaults())
        {
            if (next.Any(g => g.Key == group.Key)) continue;
            string name = group.Name;
            int serial = 2;
            while (next.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
                name = group.Name + " " + serial++;
            next.Add(new ClipGroup(name, group.Rules, group.Any, group.Key));
        }
        SaveGroups(next.ToArray());
    }

    public void MoveGroup(string key, int index)
    {
        var group = RequireGroup(key);
        var next = Groups.Where(g => g != group).ToList();
        next.Insert(Math.Max(0, Math.Min(index, next.Count)), group);
        SaveGroups(next.ToArray());
    }

    public void SetOrder(string key, long[] ids)
    {
        var group = RequireGroup(key);
        if (!group.CanAdd || ids.Length != 0 && (ids.Length != ids.Distinct().Count() ||
            !new HashSet<long>(items.Where(c => group.Matches(c, DateTime.Now)).Select(c => c.Id)).SetEquals(ids)))
            throw new InvalidOperationException("分组内容已变化，请重新排序。");
        SaveGroup(new ClipGroup(group.Name, key: key, order: ids));
    }

    public void Rename(long id, string title)
    {
        title = title.Trim();
        if (title.Length > 120 || title.Any(char.IsControl)) throw new InvalidDataException("标题最多 120 个字符，不能换行。");
        Change(list =>
        {
            var item = Find(list, id);
            if (item.Title != title) Replace(list, item, item.With(title: title, sample: false));
        });
    }

    private static Clip Membership(Clip item, ClipGroup group, bool add)
    {
        if (group.Key == "Pinned") return item.With(pinned: add, sample: false);
        var keys = item.Groups.Where(k => k != group.Key);
        return item.With(groups: add ? [.. keys, group.Key] : keys.ToArray(), sample: false);
    }

    private Clip[] Resolve(long[] ids) => Positions(ids).Select(i => items[i]).ToArray();

    // The transaction starts from an exact copy of items. A batch can reuse
    // its indices until the final sort, including a fully reversed selection.
    private int[] Positions(long[] ids)
    {
        if (ids.Length == 0 || ids.Length > 1 && new HashSet<long>(ids).Count != ids.Length)
            throw new InvalidOperationException("选区已变化，请重新选择。");
        Dictionary<long, int>? byId = null;
        if (ids.Length > 8)
        {
            byId = new Dictionary<long, int>(items.Count);
            for (int i = 0; i < items.Count; ++i) byId.Add(items[i].Id, i);
        }
        var result = new int[ids.Length];
        for (int i = 0; i < ids.Length; ++i)
        {
            long id = ids[i];
            int index = byId == null ? items.FindIndex(c => c.Id == id) :
                byId.TryGetValue(id, out int position) ? position : -1;
            if (index < 0) throw new InvalidOperationException("选中的记录已移除，请重新选择。");
            result[i] = index;
        }
        return result;
    }

    // Mixed selections fill missing memberships. A null key explicitly
    // detaches all memberships. Neither operation deletes any record.
    public bool SetMembership(long[] ids, string? key, bool? include = null)
    {
        var group = key == null ? null : RequireGroup(key);
        if (group != null && !group.CanAdd) throw new InvalidOperationException("智能分组按规则自动筛选。");
        var selected = Positions(ids);
        var now = DateTime.Now;
        bool add = group != null && (include ?? !selected.All(index => group.Matches(items[index], now)));
        Change(list =>
        {
            foreach (int index in selected)
            {
                var item = list[index];
                if (group == null && !item.Protected || group != null && group.Matches(item, now) == add) continue;
                var next = group == null ? item.With(pinned: false, groups: [], sample: false) : Membership(item, group, add);
                Replace(list, item, next, index);
            }
        });
        return add;
    }
}
