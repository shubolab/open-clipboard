using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// The editor holds just the current range. Keep the original plain text,
// including line endings and trailing space, everywhere outside that range.
// Leaving the page coalesces its native undo units into one bounded splice.
internal sealed class LongDraft
{
    private sealed class Splice(int at, string removed, string inserted, int focus)
    {
        internal readonly int At = at, Focus = focus;
        internal readonly string Removed = removed, Inserted = inserted;
        internal int Cost => Removed.Length + Inserted.Length;
    }

    private readonly string original;
    private TextSections parts;
    private readonly List<Splice> changes = [];
    private int cursor, cost;
    internal int Page { get; private set; }
    internal int Count => parts.Count;
    internal int Start => parts.Start(Page);
    internal string Visible { get; private set; } = "";
    internal string Text => parts.Text;
    internal bool CanUndo => cursor > 0;
    internal bool CanRedo => cursor < changes.Count;

    internal LongDraft(string text)
    {
        original = text;
        parts = new TextSections(text, true);
        Locate(0);
    }

    internal int Length(string visible) => Text.Length - Visible.Length + visible.Length;
    internal bool Dirty(string visible) => visible != Visible || Text != original;

    internal string Read(string visible)
    {
        if (visible == Visible) return Text;
        if (Length(visible) > Clip.MaxCapturedText) throw new InvalidDataException(Words.TextTooLong);
        return Patch(Start, Visible.Length, visible);
    }

    private string Patch(int at, int length, string insert)
    {
        if (length == Text.Length) return insert;
        return new StringBuilder(Text.Length - length + insert.Length).Append(Text, 0, at).Append(insert)
            .Append(Text, at + length, Text.Length - at - length).ToString();
    }

    internal void DiscardRedo()
    {
        for (int i = cursor; i < changes.Count; ++i) cost -= changes[i].Cost;
        if (CanRedo) changes.RemoveRange(cursor, changes.Count - cursor);
    }

    private void Record(Splice change, string next)
    {
        DiscardRedo();
        cost += change.Cost;
        changes.Add(change);
        while (cost > 2 * Clip.MaxCapturedText || changes.Count > 100)
        {
            cost -= changes[0].Cost;
            changes.RemoveAt(0);
        }
        cursor = changes.Count;
        parts = new TextSections(next, true);
    }

    private void Commit(string visible)
    {
        if (visible == Visible) return;
        string next = Read(visible);
        int first = 0;
        while (first < visible.Length && first < Visible.Length && visible[first] == Visible[first]) ++first;
        int mark = Start + first;
        Record(new Splice(Start, Visible, visible, mark), next);
    }

    internal void Locate(int at, int length = 0)
    {
        Page = parts.SectionAt(at);
        Visible = parts.Slice(Page, at + length);
    }

    internal void Move(string visible, int target)
    {
        Commit(visible);
        Locate(parts.Start(Math.Max(0, Math.Min(target, Count - 1))));
    }

    internal void Reveal(string visible, int at, int length)
    {
        Commit(visible);
        Locate(at, length);
    }

    internal void Replace(string visible, string next, int first, int length)
    {
        if (next.Length > Clip.MaxCapturedText) throw new InvalidDataException(Words.TextTooLong);
        Commit(visible);
        if (Text != next) Record(new Splice(0, Text, next, first), next);
        Locate(first, length);
    }

    internal int Replay(bool redo)
    {
        var step = changes[redo ? cursor++ : --cursor];
        string removed = redo ? step.Removed : step.Inserted;
        string inserted = redo ? step.Inserted : step.Removed;
        parts = new TextSections(Patch(step.At, removed.Length, inserted), true);
        int at = Math.Min(step.Focus, Text.Length);
        if (at > 0 && at < Text.Length && (char.IsLowSurrogate(Text[at]) || Text[at - 1] == '\r' && Text[at] == '\n')) --at;
        Locate(at);
        return at;
    }
}
