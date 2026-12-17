using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal static class Examples
{
    public static List<Entry> Demo(DateTime now)
    {
        var examples = Create(now);
        string notes = string.Join("\r\n\r\n", Enumerable.Range(1, 420).Select(i =>
            string.Format(Words.Stop, i, (i % 3 == 0 ? Words.Lakeside : i % 3 == 1 ? Words.Mountain : Words.City)) +
            Words.MorningNote +
            (i % 200 == 1 ? Words.DrawNote : "")));
        examples.Add(new Entry(Clip.FromText(notes, Words.TravelNotes).With(time: now.ToUniversalTime().AddHours(-2), sample: true)));
        return examples;
    }

    public static ImageSource Art(string name) => (ImageSource)Application.LoadComponent(
        new Uri("/OpenClipboard;component/Art/" + name + ".xaml", UriKind.Relative));

    public static List<Entry> Create(DateTime now)
    {
        var image = new DrawingVisual();
        using (var draw = image.RenderOpen()) draw.DrawImage(Art("Lake"), new Rect(0, 0, 1280, 800));
        var surface = new RenderTargetBitmap(1280, 800, 96, 96, PixelFormats.Pbgra32);
        surface.Render(image);
        var png = Pictures.AsPng(surface);
        var list = new List<Entry>();
        void Add(Clip clip, int minutes, bool pin = false, byte[]? content = null) =>
            list.Add(new Entry(clip.With(time: now.ToUniversalTime().AddMinutes(-minutes), sample: true, pinned: pin), content));

        Add(Clip.FromText(Words.Friday, "notepad"), 1, true);
        Add(Clip.FromText("https://github.com/vibecodingworks/open-clipboard", "msedge"), 4);
        Add(Clip.FromImage(png, "SnippingTool"), 11, content: png);
        Add(Clip.FromText("#7164E8", "Figma"), 16);
        Add(Clip.FromText(Words.Favorite, "WeChat"), 25);
        Add(Clip.FromText("dotnet build -c Release", "Code"), 38);
        Add(Clip.FromText(Words.IsChinese ? "https://learn.microsoft.com/zh-cn/windows/" :
            "https://learn.microsoft.com/en-us/windows/", "Chrome"), 51);
        var checklist = new StyledText.Builder();
        checklist.Add(Words.Checklist, new LetterStyle { Ink = 0x5748CC, Paper = 0xF2F1FF, Bold = true, HalfPoints = 32 });
        checklist.Add(Words.Items);
        checklist.Add(Words.Sketchbook, new LetterStyle { Ink = 0x0A6565, Paper = 0xFFEBAC, Underline = true });
        checklist.Add(Words.IsChinese ? "。" : ".");
        var note = checklist.Build().Encode("OneNote");
        Add(note.Item, 72, content: note.Attachment);
        return list;
    }
}
