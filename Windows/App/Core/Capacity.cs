using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenClipboard.Core;

// The regular clipboard body and the optional local file image cache have
// separate lifetimes. The latter must never push a clipboard record out.
internal readonly struct Capacity
{
    internal const int MiB = 1024 * 1024;
    internal const int MaxMiB = (int)((History.TextBudget + History.ImageBudget) / MiB);
    internal readonly long Text, Images, Protected, ProtectedText, Snapshots;
    internal long Total => Text + Images;
    internal readonly int Ordinary;

    internal Capacity(IReadOnlyList<Clip> items)
    {
        for (int i = 0; i < items.Count; ++i)
        {
            var item = items[i];
            if (item.Binary) Images += item.HistoryBytes;
            else Text += item.HistoryBytes;
            if (item.Protected)
            {
                Protected += item.HistoryBytes;
                if (!item.Binary) ProtectedText += item.HistoryBytes;
            }
            else ++Ordinary;
            Snapshots += item.SnapshotBytes;
        }
    }

    internal bool Excess(Preferences settings) => Text > History.TextBudget || Images > History.ImageBudget ||
        Total > settings.HistoryBytes || Snapshots > History.SnapshotBudget;

    // Plan without changing either SQLite or the in-memory list. Confirmation
    // and execution must pick exactly the same rows, including timestamp ties.
    internal Clip[] Evictions(IReadOnlyList<Clip> items, Preferences settings, long keep = 0)
    {
        if (ProtectedText > History.TextBudget || Protected - ProtectedText > History.ImageBudget)
            throw new InvalidOperationException("置顶和分组记录已超过该类型的容量上限，未保存本次内容。");
        if (Protected > settings.HistoryBytes)
            throw new InvalidOperationException($"置顶和分组记录已超出上限。历史容量至少需要 {(Protected + MiB - 1) / MiB} MiB。");
        if (Ordinary <= settings.Limit && !Excess(settings)) return [];
        long allRoom = settings.HistoryBytes - Protected, textRoom = History.TextBudget - ProtectedText;
        long imageRoom = History.ImageBudget - (Protected - ProtectedText);
        long total = 0, images = 0, text = 0;
        int count = 0;
        int limit = settings.Limit;
        bool Fits(Clip clip)
        {
            bool image = clip.Binary;
            long room = image ? imageRoom : textRoom;
            // Ignore an individually impossible item before charging either
            // the count or bytes. Other items keep their chronological order.
            if (clip.HistoryBytes > allRoom || clip.HistoryBytes > room) return false;
            if (image) images += clip.HistoryBytes;
            else text += clip.HistoryBytes;
            if ((image ? images : text) > room) return false;
            total += clip.HistoryBytes;
            return total <= allRoom && ++count <= limit;
        }

        var evictions = new List<Clip>();
        foreach (var clip in items.Where(c => !c.Protected).OrderByDescending(c => c.Id == keep)
            .ThenByDescending(c => c.CopiedUtc).ThenByDescending(c => c.Id))
        {
            if (Fits(clip)) continue;
            if (clip.Id == keep)
                throw new InvalidOperationException("历史容量不足，未保存本次内容。请调高容量或清理置顶和分组记录。");
            evictions.Add(clip);
        }
        return evictions.ToArray();
    }
}
