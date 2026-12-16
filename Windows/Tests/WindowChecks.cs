using System;
using System.IO;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckWindowLayout(string path)
    {
        var layout = new WindowLayout();
        const string first = "device-201-primary", other = "device-470-secondary";
        Check(layout.Desired(first, true, 1000) == (806, 800) &&
            layout.Desired(other, false, 1100) == (436, 840), "default widths and screen height cap");
        Check(layout.Resized(first, true, double.NaN, 444) == layout &&
            layout.Resized(first, true, 684, 380) == layout &&
            layout.Resized(other, false, 18000, 700) == layout, "do not save invalid or minimized sizes");
        var sized = layout.Resized(first, true, 720, 679).Resized(first, false, 426, 603)
            .Resized(other, true, 968.5, 739).Resized(first, true, 769, 542).With("Image", true);
        Check(layout.Desired(first, true, 1000).Width == 806 && !layout.HideSidebar, "immutable layout snapshots");
        using (var history = new History(path))
        {
            history.SaveLayout(sized);
            history.Add(new Entry(Clip.FromText("preserve this note", "local")));
            history.MoveGroup("Text", 0);
        }
        string file = Path.Combine(path, "history.sqlite");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(first), "monitor identifiers stay encrypted");
        using (var history = new History(path))
        {
            var restored = history.Layout;
            Check(restored.Desired(first, true, 980) == (769, 542) && restored.Desired(first, false, 980) == (426, 603) &&
                restored.Desired(other, true, 980) == (968.5, 739) && restored.HideSidebar, "separate monitor and panel sizes");
            string Start(ResumeMode mode, bool copied) => restored.InitialGroup(history.Groups, mode, copied);
            Check(Start(ResumeMode.UnlessCopied, false) == "Image" && Start(ResumeMode.UnlessCopied, true) == "Text",
                "cold start reopens last collection unless a new clip arrived");
            Check(Start(ResumeMode.Always, true) == "Image" && Start(ResumeMode.Reset, false) == "Text",
                "reset uses first reordered collection");
            history.DeleteGroup("Image");
            Check(Start(ResumeMode.Always, false) == "Text", "fall back after deletion");
        }
        using (var database = new Database(file))
            database.Execute("UPDATE window_layout SET data=?", new byte[] { 0, 1, 2 });
        using var reopened = new History(path);
        Check(!reopened.Layout.HideSidebar && reopened.Items.Length == 1, "corrupt sizes cannot lock out history");
    }
}
