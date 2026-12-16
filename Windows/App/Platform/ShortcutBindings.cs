using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Acquire replacements before releasing any working shortcut. When a user
// changes a binding and the OS rejects it, nothing else changes.
internal sealed class ShortcutBindings(Func<int, uint, uint, bool> acquire, Action<int> release) : IDisposable
{
    private sealed class Binding(int id, string name, uint modifiers, uint key)
    {
        internal int Id { get; } = id;
        internal string Name { get; } = name;
        internal uint Message { get; } = (key << 16) | modifiers;
    }

    private int serial;
    private Dictionary<GlobalAction, Binding> active = new();
    internal string this[GlobalAction action] => active.TryGetValue(action, out var value) ? value.Name : "";

    internal bool NeedsRetry(Preferences preferences) => HotKeys.Actions.Any(action =>
    {
        string key = HotKeys.Get(preferences, action);
        return key != "" && this[action] != key && !HotKeys.Reserved(preferences, key);
    });

    internal bool Apply(Preferences desired, Preferences? previous = null)
    {
        var next = new Dictionary<GlobalAction, Binding>();
        var added = new List<Binding>();
        bool Bind(GlobalAction action, string name)
        {
            if (name == "" || HotKeys.Reserved(desired, name) || next.Values.Any(b => b.Name == name)) return false;
            var existing = active.Values.FirstOrDefault(b => b.Name == name);
            if (existing != null) { next.Add(action, existing); return true; }
            if (!HotKeys.TryParse(name, out var mods, out var key)) return false;
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            // WM_HOTKEY may still be in the queue after a previous key was
            // released. Avoid reusing the id for the next registration.
            do { if (++serial > 0xbfff) serial = 1; } while (active.Values.Concat(added).Any(b => b.Id == serial));
            if (vk == 0 || !acquire(serial, (uint)mods | 0x4000u, vk)) return false;
            var binding = new Binding(serial, name, (uint)mods, vk);
            added.Add(binding);
            next.Add(action, binding);
            return true;
        }

        foreach (var action in HotKeys.Actions)
        {
            string key = HotKeys.Get(desired, action);
            if (key == "" || Bind(action, key)) continue;
            if (previous == null || key == HotKeys.Get(previous, action)) continue;
            foreach (var binding in added) release(binding.Id);
            return false;
        }
        if (!next.ContainsKey(GlobalAction.History))
            foreach (string fallback in HotKeys.Options)
                if (PanelKeys.Owner(desired, fallback) == null && Bind(GlobalAction.History, fallback)) break;

        foreach (var old in active.Values)
            if (!next.ContainsValue(old)) release(old.Id);
        active = next;
        return true;
    }

    internal GlobalAction? Resolve(int id, uint message)
    {
        foreach (var pair in active)
            if (pair.Value.Id == id && pair.Value.Message == message) return pair.Key;
        return null;
    }

    public void Dispose()
    {
        foreach (var binding in active.Values) release(binding.Id);
        active.Clear();
    }
}
