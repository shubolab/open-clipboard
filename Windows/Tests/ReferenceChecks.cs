using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private const string MacFileUrl = "file:///Users/test/%E6%B9%96%20%E7%95%94%2B%25.txt";
    private const string MacFileName = "/Users/test/湖 畔+%.txt";
    private const string FinderGroup = "/tmp/First.txt\r\n/tmp/Last.key\r\n/tmp/First.txt";
    private static byte[] FinderNames => Encoding.UTF8.GetBytes(
        "<plist version=\"1.0\"><array><string>/tmp/First.txt</string><string>/tmp/Last.key</string>" +
        "<string>/tmp/First.txt</string></array></plist>");

    private static void CheckReferenceDecoding()
    {
        static string? PathValue(string url) =>
            new PasteboardReference(PasteboardReference.File, Encoding.UTF8.GetBytes(url), null).Resolve()?.Text;

        Check(PathValue(MacFileUrl) == MacFileName && PathValue("file://localhost/a%2520b") == "/a%20b",
            "decode file URL once without a filesystem lookup");
        foreach (string url in new[] { "file://server/share", "file://user@localhost/private", "file:relative",
            "file:////server/share", "file:///%2Fserver/file", "file:///x%0D%0Ay", "file:///x%5cfoo",
            "file:///bad%", "file:///bad%0G", "file:///a%C0%80", "file:///%FF", "file:///a?op=run", "file:///a#b",
            Album, @"C:\Users\Public\a.txt", "file:///a\0b" })
            Check(PathValue(url) == null, "invalid or remote file URL");
        foreach (string url in new[] { MacFileUrl, "https://user@host.test/a", "text", "openclipboard://open/2",
            Album + "\0" + Album, Album + "\n" + Album, Album + "\u202e" })
            Check(new PasteboardReference(PasteboardReference.Link, Encoding.UTF8.GetBytes(url), null).Resolve() == null,
                "invalid URL cannot be a web selection");
        Check(new PasteboardReference(PasteboardReference.Link, Encoding.UTF8.GetBytes(Album),
            Encoding.UTF8.GetBytes("https://other.example")).Resolve() is { Text: Album, Html: null },
            "a second URL cannot impersonate a title");
        var files = new PasteboardReference(PropertyList.FileNames, FinderNames, null);
        var filter = new CaptureInput("Bridge", [PropertyList.FileNames]) { Reference = files };
        Check(filter.Size == FinderNames.Length && filter.Filter(new() { Files = false }).Entries.Length == 0,
            "recheck disabled file capture after drop");
        Check(FormatPreview.Create(new(0xc002, PasteboardReference.File), Encoding.UTF8.GetBytes(Album)).WebAddress == null,
            "a file reference never enables web navigation");
    }

    private static void CheckReferences(IntPtr owner)
    {
        static uint Id(string name) => SystemClipboard.RegisterClipboardFormat(name);
        static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
        static DataObject Offer(string name, byte[] data)
        {
            var item = new DataObject();
            item.SetData(DataFormats.GetDataFormat((int)Id(name)).Name, new MemoryStream(data), false);
            return item;
        }
        uint Put(params (uint Type, byte[] Bytes)[] formats) =>
            SystemClipboard.WriteFormats(owner, formats.ToDictionary(f => f.Type, f => f.Bytes), SystemClipboard.Sequence);
        CaptureResult Read(params Exclusion[] rules) =>
            SystemClipboard.Read(SystemClipboard.Sequence, new Preferences { Rules = rules }, IntPtr.Zero);

        const string address = PasteboardReference.Link, file = PasteboardReference.File;
        const string label = "湖畔 🌱";
        foreach (byte[] title in new[] { Bytes(label), Encoding.Unicode.GetBytes("\uFEFF" + label),
            Encoding.BigEndianUnicode.GetBytes("\uFEFF" + label) })
        {
            uint stamp = Put((Id(address), Bytes(Album)), (Id(BrowserLinks.Title), title));
            var clip = Read().Entries.Single().Item;
            Check(clip.Kind == Kind.Link && clip.Text == Album && clip.Bookmarks.Single().Title == label &&
                clip.SuggestedFormats.Length == 0 && SystemClipboard.ReadDraft(stamp, false).Text == Album,
                "standalone URL, searchable title and editor paste");
            foreach (var rule in new[] { PortableRule("pasteboardType", address),
                new Exclusion(ExclusionField.Text, Comparison.Contains, "湖畔") })
                Check(Read(rule).Match == rule.Id, "URL and title privacy checks");
            var selection = SystemClipboard.Inspect(new());
            var url = selection.Formats.Single(f => f.Id == Id(address));
            var name = selection.Formats.Single(f => f.Id == Id(BrowserLinks.Title));
            Check(SystemClipboard.InspectFormat(new(), selection, url).WebAddress == Album &&
                SystemClipboard.InspectFormat(new(), selection, name).Text == label, "separate title and URL previews");
            var offer = Offer(address, Bytes(Album));
            offer.SetData(BrowserLinks.Title, new MemoryStream(title), false);
            var drop = SystemClipboard.ImportDrop((ComData)offer, "bridge", new());
            Check(drop.Size == title.Length + Bytes(Album).Length &&
                drop.Filter(new()).Entries.Single().Item.Bookmarks.Single().Title == label, "OLE URL title");
        }
        Put((Id(address), Bytes(Album)));
        Check(Read().Entries.Single().Item.Text == Album, "standalone URL without title");
        Put((Id(address), Bytes(Album)), (13, Encoding.Unicode.GetBytes("original\0")));
        Check(Read().Entries.Single().Item.Text == "original", "native text wins over an unrelated URL");
        Put((Id(address), Bytes("https://user@host.test/")), (Id("public.html"), Bytes("<b>other</b>")));
        Check(Read().Entries.Length == 0, "no unrelated HTML for invalid URL");

        foreach (var (name, bytes, expected) in new[]
        {
            (file, Bytes(MacFileUrl), MacFileName), (PropertyList.FileNames, FinderNames, FinderGroup)
        })
        {
            uint stamp = Put((Id(name), bytes));
            var entry = Read().Entries.Single();
            Check(entry.Item.Kind == Kind.Text && entry.Item.Text == expected && entry.Item.Paths.Length == 0 &&
                entry.Item.SuggestedFormats.Length == 0 && SystemClipboard.ReadDraft(stamp, true).Text == expected,
                "the Mac path remains inert in history and editor " + name);
            Check(SystemClipboard.Read(stamp, new() { Files = false }, IntPtr.Zero).Entries.Length == 0,
                "file recording disabled " + name);
            var offer = (ComData)Offer(name, bytes);
            var drop = SystemClipboard.ImportDrop(offer, "Finder", new());
            Check(drop.Filter(new()).Entries.Single().Item.Text == expected &&
                SystemClipboard.InspectDrop(offer).Formats.Count(f => f.Name == name) == 1, "OLE and inspector " + name);
            Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop(offer, "Finder", new() { Files = false }),
                "no file reference on a disabled drop");
            foreach (var rule in new[] { PortableRule("pasteboardType", file), PortableRule("pasteboardType", address),
                new Exclusion(ExclusionField.FileName, Comparison.Exact, name == file ? "湖 畔+%.txt" : "Last.key"),
                new Exclusion(ExclusionField.Path, Comparison.StartsWith, name == file ? "/Users/" : "/tmp/Last") })
                Check(Read(rule).Match == rule.Id && drop.Filter(new() { Rules = [rule] }).Match == rule.Id,
                    "whole selection respects name, path and UTI rules " + name);
            SystemClipboard.Write(owner, entry, stamp);
            Check(!Clipboard.ContainsFileDropList() && Clipboard.GetText() == expected, "text-only clipboard output " + name);
        }
        Put((Id(PropertyList.FileNames), FinderNames), (Id(file), Bytes(MacFileUrl)));
        Check(Read().Entries.Single().Item.Text == FinderGroup, "list before first-file alternative");
        Put((Id(PropertyList.FileNames), Bytes("<broken>")), (Id(file), Bytes(MacFileUrl)));
        Check(Read().Entries.Length == 0, "no partial list fallback");
    }
}
