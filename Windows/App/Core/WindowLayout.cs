using System;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;

namespace OpenClipboard.Core;

// Encrypted independently from settings. Moving or resizing a window must
// never trigger history retention or persist a partially edited preference.
[DataContract]
internal sealed class WindowLayout
{
    [DataContract]
    private sealed class Size(string device, bool standalone, double width, double height)
    {
        [DataMember] public string Device { get; private set; } = device;
        [DataMember] public bool Standalone { get; private set; } = standalone;
        [DataMember] public double Width { get; private set; } = width;
        [DataMember] public double Height { get; private set; } = height;
    }

    [DataMember] private Size[] sizes = [];
    [DataMember] public string LastGroup { get; private set; } = "";
    [DataMember] public bool HideSidebar { get; private set; }
    [DataMember] private double previewWidth;
    [DataMember] private double previewHeight;

    public WindowLayout With(string? group = null, bool? hideSidebar = null) => new()
    {
        LastGroup = group ?? LastGroup, HideSidebar = hideSidebar ?? HideSidebar, sizes = sizes ?? [],
        previewWidth = previewWidth, previewHeight = previewHeight
    };

    public (double Width, double Height) PreviewSize =>
        previewWidth is >= 366 and <= 16384 && previewHeight is >= 350 and <= 16384
            ? (previewWidth, previewHeight) : (490, 496);

    public WindowLayout WithPreview(double width, double height)
    {
        if (width is not (>= 366 and <= 16384) || height is not (>= 350 and <= 16384) ||
            (width, height) == PreviewSize) return this;
        var next = With();
        (next.previewWidth, next.previewHeight) = (width, height);
        return next;
    }

    public WindowLayout Resized(string device, bool standalone, double width, double height)
    {
        if (string.IsNullOrEmpty(device) || width is not (>= 366 and <= 16384) || height is not (>= 418 and <= 16384))
            return this;
        var next = With();
        next.sizes = [new Size(device, standalone, width, height),
            .. next.sizes.Where(s => s.Device != device || s.Standalone != standalone).Take(23)];
        return next;
    }

    public (double Width, double Height) Desired(string device, bool standalone, double workHeight)
    {
        var size = sizes?.FirstOrDefault(s => s != null && s.Device == device && s.Standalone == standalone);
        if (size is { Width: >= 366 and <= 16384, Height: >= 418 and <= 16384 }) return (size.Width, size.Height);
        return (standalone ? 806 : 436, Math.Round(Math.Min(standalone ? 904 : 840, Math.Max(418, workHeight * .8))));
    }

    public string InitialGroup(ClipGroup[] groups, ResumeMode mode, bool copied) =>
        mode != ResumeMode.Reset && (!copied || mode == ResumeMode.Always) && groups.Any(g => g.Key == LastGroup)
            ? LastGroup : groups[0].Key;
}

internal sealed partial class History
{
    public WindowLayout Layout { get; private set; } = new();

    private void PrepareLayout()
    {
        db.Execute("CREATE TABLE IF NOT EXISTS window_layout (id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        using var query = db.Prepare("SELECT data FROM window_layout WHERE id=1");
        if (!query.Read()) return;
        try { Layout = Decode<WindowLayout>(query.Bytes(0)) ?? new(); }
        catch (Exception e) when (e is SerializationException or CryptographicException)
        {
            // An unusable frame must not block access to the history.
            Layout = new();
        }
    }

    public void SaveLayout(WindowLayout next)
    {
        db.Execute("INSERT OR REPLACE INTO window_layout(id,data) VALUES(1,?)", Encode(next));
        Layout = next;
    }
}
