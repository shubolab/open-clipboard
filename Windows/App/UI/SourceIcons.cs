using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace OpenClipboard.UI;

internal sealed class SourceBadge : INotifyPropertyChanged
{
    internal static readonly SourceBadge Empty = new();
    public BitmapSource? Image { get; private set; }
    public bool Available => Image != null;
    internal uint FailedPid { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Show(BitmapSource image)
    {
        Image = image;
        PropertyChanged?.Invoke(this, new(nameof(Image)));
        PropertyChanged?.Invoke(this, new(nameof(Available)));
    }
}

// Per-panel, per-session cache. Rows share a badge, so an asynchronous result
// updates existing cards without changing their selection or scroll position.
internal sealed class SourceIcons
{
    internal const int Limit = 64;
    private readonly Dictionary<string, SourceBadge> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> order = new();
    private readonly Func<string, uint, BitmapSource?> load;
    private int busy;

    internal SourceIcons(Func<string, uint, BitmapSource?>? load = null) => this.load = load ?? Platform.SourceIcon.Read;

    // A picker may include manually entered names. Only reuse the badge that
    // was observed during capture. Never search for or launch applications.
    internal SourceBadge Lookup(string process) => cache.TryGetValue(process, out var badge) ? badge : SourceBadge.Empty;

    internal void Attach(Row[] rows)
    {
        if (cache.Count == 0) return;
        foreach (var row in rows)
            if (!row.Clip.Sample && cache.TryGetValue(row.Clip.Source, out var badge)) row.Icon = badge;
    }

    internal void Clear()
    {
        cache.Clear();
        order.Clear();
    }

    internal async Task Observe(string name, uint pid)
    {
        if (pid == 0 || busy >= 4 || !Core.ProcessNames.Valid(name)) return;
        if (cache.TryGetValue(name, out var badge))
        {
            // A short-lived process may be gone by the time its icon is read.
            // Retry the next instance, never on every copy by the same process.
            if (badge.Available || badge.FailedPid == 0 || badge.FailedPid == pid) return;
            badge.FailedPid = 0;
        }
        else
        {
            if (order.Count >= Limit) cache.Remove(order.Dequeue());
            badge = cache[name] = new SourceBadge();
            order.Enqueue(name);
        }
        ++busy;
        try
        {
            var image = await Task.Run(() => load(name, pid));
            if (image is { IsFrozen: true } && cache.TryGetValue(name, out var current) && current == badge)
                badge.Show(image);
        }
        catch (Exception) { /* Decorative resource. Never interrupt recording. */ }
        finally
        {
            if (!badge.Available) badge.FailedPid = pid;
            --busy;
        }
    }
}
