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
            $"第 {i} 站    {(i % 3 == 0 ? "湖畔" : i % 3 == 1 ? "山间" : "城里")}的清晨\r\n" +
            "沿着石板路向前，转过一排梧桐。晨光穿过树叶，在白墙上留下浅浅的影子。" +
            (i % 200 == 1 ? "停下来画一幅速写。" : "")));
        examples.Add(new Entry(Clip.FromText(notes, "旅行手记").With(time: now.ToUniversalTime().AddHours(-2), sample: true)));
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

        Add(Clip.FromText("周五下午三点在湖畔咖啡馆见，记得带上新做的设计稿。", "notepad"), 1, true);
        Add(Clip.FromText("https://github.com/shubolab/open-clipboard", "msedge"), 4);
        Add(Clip.FromImage(png, "SnippingTool"), 11, content: png);
        Add(Clip.FromText("#7164E8", "Figma"), 16);
        Add(Clip.FromText("把喜欢的文字、图片和链接收藏起来。", "WeChat"), 25);
        Add(Clip.FromText("dotnet build -c Release", "Code"), 38);
        Add(Clip.FromText("https://learn.microsoft.com/zh-cn/windows/", "Chrome"), 51);
        var checklist = new StyledText.Builder();
        checklist.Add("旅行清单", new LetterStyle { Ink = 0x5748CC, Paper = 0xF2F1FF, Bold = true, HalfPoints = 32 });
        checklist.Add("\r\n相机、充电线、移动电源、耳机、");
        checklist.Add("速写本", new LetterStyle { Ink = 0x0A6565, Paper = 0xFFEBAC, Underline = true });
        checklist.Add("。");
        var note = checklist.Build().Encode("OneNote");
        Add(note.Item, 72, content: note.Attachment);
        return list;
    }
}
