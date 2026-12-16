using System;
using System.Collections.Generic;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    // Old builds already stored CF_HTML. Backfill the small searchable
    // projection incrementally, on the same worker as normal library changes.
    // Never reopen websites or replace the original body, time or digest.
    internal (int Count, int Found, bool More) IndexBookmarks(int limit = 24)
    {
        var changes = new List<(int Index, Clip Value)>();
        int found = 0;
        long bytes = 0;
        bool more = false;
        for (int i = 0; i < items.Count; ++i)
        {
            var item = items[i];
            if (!item.NeedsBookmarkIndex) continue;
            if (changes.Count >= limit || bytes >= 2 * Capacity.MiB) { more = true; break; }
            var data = LoadAttachment(item).Attachment!;
            bytes += data.Length;
            var links = StyledText.ReadBookmarks(item.Text, data);
            if (links.Length > 0 || item.Bookmarks.Length > 0) ++found;
            changes.Add((i, item.With(linkIndex: links)));
        }
        if (changes.Count > 0)
        {
            db.Transaction(() =>
            {
                foreach (var update in changes) WriteAnnotation(update.Value);
            });
            foreach (var update in changes) items[update.Index] = update.Value;
        }
        return (changes.Count, found, more);
    }
}
