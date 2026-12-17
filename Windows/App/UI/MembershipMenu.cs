using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Count actual memberships once. The cost of opening the picker is independent
// of the number of irrelevant smart rules and of unselected history rows.
internal sealed class MembershipIndex
{
    private readonly Dictionary<string, int> counts = new();
    internal int Total { get; }

    internal MembershipIndex(Clip[] selected)
    {
        Total = selected.Length;
        foreach (var clip in selected)
        {
            if (clip.Pinned) Increment(Filter.Pinned);
            foreach (string key in clip.Groups) Increment(key);
        }
    }

    private void Increment(string key) => counts[key] = Members(key) + 1;
    internal int Members(string key) => counts.TryGetValue(key, out int count) ? count : 0;
    internal static bool Compact(ClipGroup[] groups) => groups.Count(g => g.Regular) <= 20;

    internal (int Count, string Verb, string Help) Describe(ClipGroup group)
    {
        int n = Members(group.Key);
        bool join = n < Total;
        string verb = group.Key == Filter.Pinned ? join ? Words.Pin : Words.Unpin : join ? Words.JoinGroup : Words.LeaveGroup;
        return (n, verb, string.Format(Words.GroupMembers, group.Label, n, Total, verb));
    }

    internal void Populate(ItemsControl menu, ClipGroup[] groups, Action<string?, bool?> choose,
        Action find, Action? create = null, string shortcut = "")
    {
        void Option(string name, string hint, string help, Action apply, string? key = null)
        {
            var line = new MenuItem
            {
                Header = new TextBlock { Text = name, MaxWidth = 228, TextTrimming = TextTrimming.CharacterEllipsis },
                InputGestureText = hint, ToolTip = help, Tag = key
            };
            AutomationProperties.SetName(line, name);
            AutomationProperties.SetHelpText(line, help);
            line.Click += (_, _) => apply();
            menu.Items.Add(line);
        }

        void Add(ClipGroup group)
        {
            var (n, _, help) = Describe(group);
            bool join = n < Total;
            var hint = n == 0 ? "" : join ? $"−  {n:N0} / {Total:N0}" : "✓";
            Option(group.Label, hint, help, () => choose(group.Key, join), group.Key);
        }

        Option(Words.FindGroupMenu, shortcut, Words.SearchGroupsHelp, find);
        if (create != null) Option(Words.NewGroupMenu, "", Words.AddNewGroupHelp, create);
        menu.Items.Add(new Separator());
        if (groups.FirstOrDefault(g => g.Key == Filter.Pinned) is { } pinned) Add(pinned);
        if (Compact(groups)) foreach (var group in groups.Where(g => g.Regular)) Add(group);
        menu.Items.Add(new Separator());
        Option(Words.None, "", Words.NoGroupHelp, () => choose(null, null), "");
    }
}
