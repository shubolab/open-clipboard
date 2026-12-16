using System;
using System.Collections.Generic;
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
    // Independently encoded with Python's plistlib, including aliases for
    // identical strings, a negative integer and a 2001-epoch UTC timestamp.
    private static byte[] BinaryList() => Convert.FromBase64String(
        "YnBsaXN0MDDWAQIDBAUGBwgJDA0SVXRpdGxlVnBpbm5lZFR0YWdzVWJ5dGVzVWl0ZW1zVHRpbWVlZh9RSQAg2DzfHwmjCgsKVHdvcmtYcGVyc29uYWxCAQKkDg8QERD4E//////////3I0AKAAAAAAAACDNByGn3E4AAAAgVGyInLTM4Q0RITVZZXmBpcnMAAAAAAAABAQAAAAAAAAATAAAAAAAAAAAAAAAAAAAAfA==");
    private const string PlistName = "com.apple.property-list";
    private const string PropertyXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
          <dict>
            <key>title</key><string>星光 🌟</string>
            <key>pinned</key><true/>
            <key>tags</key><array><string>work</string><string>personal</string><string>work</string></array>
            <key>bytes</key><data>AQI=</data>
            <key>items</key><array><integer>248</integer><integer>-9</integer><real>3.25</real><false/></array>
            <key>time</key><date>2026-12-17T10:17:11Z</date>
          </dict>
        </plist>
        """;

    private static void CheckNativePropertyList(IntPtr owner)
    {
        var prefs = new Preferences { Paused = true };
        var type = SystemClipboard.RegisterClipboardFormat(PlistName);
        var opaque = SystemClipboard.RegisterClipboardFormat("OC Property Collection");
        void Put(uint id, byte[] data) => SystemClipboard.WriteFormats(owner,
            new Dictionary<uint, byte[]> { [id] = data }, SystemClipboard.Sequence);
        FormatPreview Read(uint id, params Exclusion[] policy)
        {
            var index = SystemClipboard.Inspect(prefs);
            var rules = new Preferences { Paused = true, Rules = policy };
            var result = SystemClipboard.InspectFormat(rules, index, index.Formats.First(f => f.Id == id));
            Check(index.Sequence == SystemClipboard.Sequence, "property list read leaves system clipboard unchanged");
            return result;
        }
        Put(type, BinaryList());
        Check(Read(type) is { Structured: true, Text: { } s } && s.Contains("星光 🌟"), "binary plist through Win32");
        Fails<InvalidOperationException>(() => Read(type, new Exclusion(ExclusionField.Text, Comparison.Contains, "星光")),
            "property-list rendered text exclusion");
        Fails<InvalidOperationException>(() => Read(type, new Exclusion(ExclusionField.Format, Comparison.Exact, PlistName)),
            "property-list type exclusion");
        Put(opaque, Encoding.UTF8.GetBytes(PropertyXml.Replace("AQI=", Convert.ToBase64String(new byte[65536]))));
        Check(Read(opaque).Text!.Contains("<65,536 字节>"), "sniffed property list beyond regular raw limit");
        Put(13, Encoding.Unicode.GetBytes(PropertyXml + "\0"));
        Check(Read(13) is { Structured: true, FilePaths.Length: 0, WebAddress: null }, "XML text property list presentation");
        foreach (string keyword in new[] { "<key>items", "2 字节" })
            Fails<InvalidOperationException>(() => Read(13, new Exclusion(ExclusionField.Text, Comparison.Contains, keyword)),
                "XML raw and structured forms both subject to rules " + keyword);
        Put(type, [.. BinaryList(), .. new byte[PropertyList.Limit]]);
        var oversized = Read(type);
        Check(oversized.HexOnly && oversized.Hex.Split('\n').Length == 256 && oversized.Note!.Contains("256 KiB"),
            "large property list only copies raw prefix");
    }

    private static void CheckPropertyLists()
    {
        var sample = BinaryList();
        var native = new ClipFormat(0xc200, PlistName);
        var opaque = new ClipFormat(0xc201, "Vendor collection");
        var display = FormatPreview.Create(native, sample);
        Check(native.Plist && native.Category == "属性列表" && native.Limit == PropertyList.Limit &&
            opaque.Limit == FormatPreview.HexLimit && !new ClipFormat(9, PlistName).Plist, "only named registered property lists");
        Check(display.Text is { } text && text.Contains("星光 🌟") && text.Contains("true") &&
            text.Contains("\"bytes\" = <2 字节>") && text.Contains("false") && text.Contains("3.25") &&
            text.Contains("248,") && text.Contains("-9,") && text.Contains("2026-12-17T10:17:11Z") &&
            text.Split(["\"work\""], StringSplitOptions.None).Length == 3 &&
            display.Hex.StartsWith("0000  62 70 6C 69 73 74 30 30") && !display.Paged &&
            display.WebAddress == null && display.FilePaths.Length == 0, "full binary list and inert values");
        var xml = Encoding.UTF8.GetBytes(PropertyXml);
        Check(FormatPreview.Create(opaque, xml).Text == display.Text &&
            FormatPreview.Create(opaque, sample).Text == display.Text, "sniffed XML and binary render the same sorted dictionary");
        foreach (var codec in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            byte[] data = [.. codec.GetPreamble(), .. codec.GetBytes(PropertyXml), 0, 0];
            Check(FormatPreview.Create(opaque, data).Text == display.Text, "XML encoding and allocation padding " + codec.WebName);
        }
        Check(FormatPreview.Create(new ClipFormat(13, "CF_UNICODETEXT"), Encoding.Unicode.GetBytes(PropertyXml + "\0")).Text == display.Text,
            "unmarked UTF-16 clipboard XML");
        Check(FormatPreview.Create(native, [.. sample, 0, 0, 0, 0, 0]).Text == display.Text, "binary allocation alignment");
        Check(FormatPreview.Create(native, sample, PropertyList.Limit + 1UL).HexOnly &&
            FormatPreview.Create(native, sample, (ulong)sample.Length + 1).HexOnly, "too large or incomplete stays raw");
        Check(FormatPreview.Create(native, Encoding.ASCII.GetBytes("bplist00")).HexOnly &&
            FormatPreview.Create(opaque, [.. sample, 1]).HexOnly, "bad header or trailing garbage stays raw");
        Check(PropertyList.Preview(Convert.FromBase64String("YnBsaXN0MDAUAAAAAAAAAAD//////////wgAAAAAAAABAQAAAAAAAAABAAAAAAAAAAAAAAAAAAAAGQ==")) ==
            ulong.MaxValue.ToString(), "16-byte integer encodes an unsigned value");
        Check(PropertyList.Preview(Convert.FromBase64String("YnBsaXN0MDCiAQJVVGl0bGWADQgLEQAAAAAAAAEBAAAAAAAAAAMAAAAAAAAAAAAAAAAAAAAT"))!.Contains("UID(13)"),
            "never resolve archived class references");
        var repeated = Convert.FromBase64String("YnBsaXN0MDCjAQEBUXgIDAAAAAAAAAEBAAAAAAAAAAIAAAAAAAAAAAAAAAAAAAAO");
        foreach (var (index, value) in new[] { (9, 0), (9, 2), (8, 0xa4), (8, 0xdf), (8, 0x5f), (14, 0), (14, 12), (23, 9), (39, 2), (47, 16) })
        {
            var broken = (byte[])repeated.Clone();
            broken[index] = (byte)value;
            Check(PropertyList.Preview(broken) == null, "malformed reference, marker, width or boundary " + index);
        }
        var many = new List<byte>(Encoding.ASCII.GetBytes("bplist00")) { 0xaf, 0x11, 0x0b, 0xb8 };
        many.AddRange(Enumerable.Repeat((byte)1, 3000));
        many.AddRange([0x51, 0x78, 0, 8, 0x0b, 0xc4]);
        byte[] trailer = new byte[32];
        trailer[6] = 2; trailer[7] = 1; trailer[15] = 2; trailer[30] = 0x0b; trailer[31] = 0xc6;
        many.AddRange(trailer);
        Check(PropertyList.Preview(many.ToArray())?.EndsWith("[预览已截断]") == true, "bound repeated binary references");

        string? Xml(string markup) => PropertyList.Preview(Encoding.UTF8.GetBytes("<plist>" + markup + "</plist>"));
        Check(Xml("<string>  &quot;line&#10;&amp;  </string>") == "\"  \\\"line\\n&  \"" &&
            Xml("<array><dict/><array/></array>") == "[\r\n  {},\r\n  []\r\n]", "whitespace, escapes and empty containers");
        foreach (string invalid in new[] { "", "<key>oops</key>", "<integer>999x</integer>", "<array></dict>", "<real>NaN</real>",
            "<dict><key>k</key></dict>", "<true>0</true>", "<data>!</data>", "<date>local</date>", "<string/><string/>",
            "<dict><key>a</key><false/><key>a</key><true/></dict>", "<string><array/></string>", "<string>&unknown;</string>" })
            Check(Xml(invalid) == null, "invalid XML structure stays raw " + invalid);
        Check(PropertyList.Preview(Encoding.UTF8.GetBytes("<!DOCTYPE plist [<!ENTITY test 'secret'>]><plist><string>&test;</string></plist>")) == null,
            "no DTD expansion");
        var deep = string.Concat(Enumerable.Repeat("<array>", 7000)) + "<true/>" + string.Concat(Enumerable.Repeat("</array>", 7000));
        Check(Xml(deep)?.EndsWith("[预览已截断]") == true, "bounded recursive XML traversal");
        string longResult = Xml("<string>" + string.Concat(Enumerable.Repeat("🍀", 17000)) + "</string>")!;
        Check(longResult.EndsWith("[预览已截断]") && !longResult.Contains("\uFFFD") &&
            Encoding.UTF8.GetByteCount(longResult) < FormatPreview.TextLimit + 40, "UTF-8 byte budget at a scalar boundary");
        Fails<OperationCanceledException>(() => PropertyList.Preview(sample, new CancellationToken(true)), "cancel on selection change");
        var source = new DataObject();
        source.SetData(PlistName, new MemoryStream(sample), false);
        var drop = SystemClipboard.InspectDrop((ComData)source);
        Check(drop.Read(drop.Formats.Single(f => f.Plist)).Text == display.Text, "OLE property list only");
        Check(!SystemClipboard.CanImportDrop((ComData)source), "unsupported native metadata not recorded automatically");
    }
}
