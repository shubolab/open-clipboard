using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Binary property list generated independently with plistlib.UID in
    // Python. NSRGB carries 0.4431372549 0.3921568627 0.9098039216 0.5.
    private static byte[] ColorArchive() => Convert.FromBase64String(
        "YnBsaXN0MDDUAQIDBAUGBwpZJGFyY2hpdmVyWCR2ZXJzaW9uVCR0b3BYJG9iamVjdHNfEA9OU0tleWVkQXJjaGl2ZXISAAGGoNEICVRyb290gAGjCwwTVSRudWxs0w0ODxARElYkY2xhc3NcTlNDb2xvclNwYWNlVU5TUkdCgAIQAU8QKzAuNDQzMTM3MjU0OSAwLjM5MjE1Njg2MjcgMC45MDk4MDM5MjE2IDAuNQDSFBUWF1gkY2xhc3Nlc1okY2xhc3NuYW1lohcYV05TQ29sb3JYTlNPYmplY3QIERskKTJESUxRU1ddZGt4foCCsLW+yczUAAAAAAAAAQEAAAAAAAAAGQAAAAAAAAAAAAAAAAAAAN0=");

    private static byte[] ColorXml(int space, string components, string type = "NSColor", int root = 1)
    {
        string key = space is 1 or 2 ? "NSRGB" : "NSWhite";
        string data = Convert.ToBase64String(Encoding.ASCII.GetBytes(components));
        return Encoding.UTF8.GetBytes($$"""
        <plist version="1.0"><dict>
        <key>$archiver</key><string>NSKeyedArchiver</string><key>$version</key><integer>100000</integer>
        <key>$top</key><dict><key>root</key><dict><key>CF$UID</key><integer>{{root}}</integer></dict></dict>
        <key>$objects</key><array>
        <string>$null</string>
        <dict><key>$class</key><dict><key>CF$UID</key><integer>2</integer></dict>
        <key>NSColorSpace</key><integer>{{space}}</integer><key>{{key}}</key><data>{{data}}</data></dict>
        <dict><key>$classes</key><array><string>{{type}}</string><string>NSObject</string></array>
        <key>$classname</key><string>{{type}}</string></dict>
        </array></dict></plist>
        """);
    }

    private static void CheckColorData()
    {
        byte[] rgb = ColorArchive();
        Check(PropertyList.ReadColor(rgb)?.Hex == "#7164E880" &&
            PropertyList.ReadColor(rgb.Concat(new byte[15]).ToArray())?.Hex == "#7164E880", "binary RGB alpha and aligned allocation");
        Check(PropertyList.ReadColor(ColorXml(1, "0 0 0"))?.Hex == "#000000" &&
            PropertyList.ReadColor(ColorXml(2, "1 .5 -0.1 1\0"))?.Hex == "#FF8000", "black, null-terminated and bounded RGB");
        Check(PropertyList.ReadColor(ColorXml(3, "0.5 0.25"))?.Hex == "#80808040" &&
            PropertyList.ReadColor(ColorXml(4, "1"))?.Hex == "#FFFFFF", "explicit and implicit grayscale alpha");
        Check(NativeColor.Read(NativeColor.Gtk, [0, 0, 0xff, 0xff, 0, 128, 128, 128])?.Hex == "#00FF8080" &&
            NativeColor.Read(NativeColor.Gtk, new byte[7]) == null &&
            NativeColor.Read("CF_PALETTE", new byte[8]) == null, "packed 16-bit components require an exact representation");
        Check(!new ClipFormat(9, NativeColor.Apple).Memory && !new ClipFormat(9, NativeColor.Apple).Color,
            "Win32 palette handles are not registered color data");
        foreach (var bad in new[] { Array.Empty<byte>(), new byte[NativeColor.Limit + 1], new byte[19],
            ColorXml(1, "0 1"), ColorXml(1, "NaN 1 1"), ColorXml(2, "1 -Infinity 1"), ColorXml(2, "0 0 0 .5 1"),
            ColorXml(3, "1 1 0"), ColorXml(4, "1\0 0"), ColorXml(5, "0"), ColorXml(1, "1 1 1", "NotColor"),
            ColorXml(1, "1 1 1", root: 9), ColorXml(3, new string(' ', 256) + "1"), ColorXml(1, "0,5 0 0") })
            Check(PropertyList.ReadColor(bad) == null, "unsupported, ambiguous and malformed color payloads");
        for (int i = 0; i < rgb.Length; ++i)
            Check(PropertyList.ReadColor(rgb.Take(i).ToArray()) == null, "no prefix of a binary color is accepted");
        Fails<OperationCanceledException>(() => PropertyList.ReadColor(rgb, new CancellationToken(true)), "native color cancellation");
        string header = Convert.ToBase64String(rgb);
        string json = $$"""
        {"lists":[],"applications":[],"excludeRules":[],"contentExcludeRules":[],"items":[
          {"checksum":"1","baseUniformType":"public.color","timestamp":12,"colorHex":0,"pasteItemDataStructArray":[
            {"type":"{{NativeColor.Apple}}","data":"{{header}}"}]},
          {"checksum":"2","baseUniformType":"public.color","timestamp":11,"colorHex":0,"pasteItemDataStructArray":[
            {"type":"{{NativeColor.Apple}}","data":"AA=="}]},
          {"checksum":"3","baseUniformType":"public.color","timestamp":10,"colorHex":11259375,"pasteItemDataStructArray":[]},
          {"checksum":"4","baseUniformType":"public.text","timestamp":8,"pasteItemDataStructArray":[
            {"type":"{{NativeColor.Apple}}","data":"{{header}}"},
            {"type":"public.utf8-plain-text","data":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(" #abcd "))}}"}]}]}
        """;
        var incoming = PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Check(incoming.Entries.Length == 2 && incoming.TextFallbacks == 1 && incoming.Skipped == 2 &&
            incoming.Entries.Any(e => e.Item.Text == "#7164E880") && incoming.Entries.Any(e => e.Item.Text == " #abcd "),
            "native color fallback, no default black or guessed field, preserve explicit text");
        var probe = new ClipFormat(0xc456, NativeColor.Apple);
        Check(FormatPreview.Create(probe, rgb, (ulong)rgb.Length + 1).HexOnly, "no preview from a truncated color");
    }

    private static void CheckClipboardColors(IntPtr owner)
    {
        var clip = Clip.FromText(" #7164e880 ", "paint").WithColors(HexRecognition.WithHash);
        var entry = new Entry(clip);
        var colorId = SystemClipboard.RegisterClipboardFormat(NativeColor.Gtk);
        Check(!SystemClipboard.NativeFormats(entry).ContainsKey(colorId),
            "the original stored representation has no synthetic color bytes");
        SystemClipboard.Write(owner, entry, SystemClipboard.Sequence);
        // An earlier OLE QueryGetData can cache FORMATETC.cfFormat as a
        // signed short in WPF. Clipboard.ContainsData then misses registered
        // IDs above 0x7fff. Check the native ID, actual OLE offer and bytes.
        bool HasColor() => SystemClipboard.Inspect(new()).Formats.Any(f => f.Id == colorId && f.Color);
        Check(Clipboard.GetText() == clip.Text && HasColor() &&
            Clipboard.GetDataObject().GetDataPresent(NativeColor.Gtk, false),
            "native paste offers both original spelling and application/x-color");
        using (var stream = (MemoryStream)Clipboard.GetData(NativeColor.Gtk))
            Check(stream.ToArray().SequenceEqual(new byte[] { 113, 113, 100, 100, 232, 232, 128, 128 }),
                "16-bit color channels maintain the original order and alpha");
        SystemClipboard.Write(owner, entry, SystemClipboard.Sequence, asText: true);
        Check(Clipboard.GetText() == clip.Text && !HasColor() &&
            !Clipboard.GetDataObject().GetDataPresent(NativeColor.Gtk, false) && Clipboard.GetData(NativeColor.Gtk) == null,
            "plain paste offers only text");
        Check(SystemClipboard.TransferColor(clip.WithColors(HexRecognition.Off)) == null &&
            SystemClipboard.TransferColor(Clip.FromText("123456", "calc").WithColors(HexRecognition.IncludeBare)) == null &&
            SystemClipboard.TransferColor(Entry.FromText("#7164e8", "design", FormattedHtml("#7164e8"), null).Item) == null,
            "no conversion for disabled recognition, ambiguous numbers or rich data");
        using var drag = DragData.FromSnapshot([clip], false, () => true, (_, _, _) => throw new InvalidOperationException());
        var outgoing = SystemClipboard.InspectDrop(drag);
        Check(outgoing.Read(outgoing.Formats.Single(f => f.Color)).Text == "#7164E880" &&
            outgoing.Read(outgoing.Formats.Single(f => f.Id == 13)).Text == clip.Text, "drag out with alpha and original text");
        using var asText = DragData.FromSnapshot([clip], true, () => true, (_, _, _) => throw new InvalidOperationException());
        Check(!SystemClipboard.InspectDrop(asText).Formats.Any(f => f.Color), "drag out as text");
        foreach ((string format, byte[] bytes, string hex) in new (string, byte[], string)[]
        {
            (NativeColor.Apple, ColorArchive(), "#7164E880"),
            (NativeColor.Apple, ColorXml(3, "0.25"), "#404040"),
            (NativeColor.Gtk, [0, 0, 0xff, 0xff, 0, 128, 128, 128], "#00FF8080")
        })
        {
            uint id = SystemClipboard.RegisterClipboardFormat(format);
            uint Put(params (uint Type, byte[] Bytes)[] values) =>
                SystemClipboard.WriteFormats(owner, values.ToDictionary(f => f.Type, f => f.Bytes), SystemClipboard.Sequence);
            CaptureResult Read(params Exclusion[] rules) => SystemClipboard.Read(SystemClipboard.Sequence,
                new Preferences { Rules = rules }, IntPtr.Zero);
            var stamp = Put((id, bytes));
            var result = Read();
            Check(result.Entries.SingleOrDefault()?.Item.Text == hex &&
                result.Formats.Contains(format) && stamp == SystemClipboard.Sequence, "Win32 native color " + format + " " + result.Reason);
            var text = new Exclusion(ExclusionField.Text, Comparison.Exact, hex);
            var marker = new Exclusion(ExclusionField.Format, Comparison.Exact, format);
            Check(Read(text).Match == text.Id && Read(marker).Match == marker.Id, "apply format and derived text exclusions to " + format);
            var offer = new DataObject();
            offer.SetData(format, new MemoryStream(bytes), false);
            var drop = SystemClipboard.ImportDrop((ComData)offer, "design", new());
            Check(drop.Size >= bytes.Length && drop.Filter(new()).Entries.SingleOrDefault()?.Item.Text == hex, "OLE color " + format);
            var inspect = SystemClipboard.InspectDrop((ComData)offer);
            Check(inspect.Read(inspect.Formats.Single(f => f.Color)).Text == hex, "inspector color " + format);
            Put((id, bytes), (13, Encoding.Unicode.GetBytes(" #abc9 \0")));
            Check(Read().Entries.Single().Item.Text == " #abc9 ", "Unicode text has priority");
            Put((id, bytes), (SystemClipboard.RegisterClipboardFormat("CanIncludeInClipboardHistory"), new byte[4]));
            Check(Read().Entries.Length == 0, "ignore a protected color");
        }
    }
}
