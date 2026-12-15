using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal static class Examples
{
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

        Add(Clip.FromText("周五下午三点在湖畔咖啡馆见，记得带上新做的设计稿。", "记事本"), 1, true);
        Add(Clip.FromText("https://github.com/shubolab/open-clipboard", "msedge"), 4);
        Add(Clip.FromImage(png, "截图工具"), 11, content: png);
        Add(Clip.FromText("#7164E8", "Figma"), 16);
        Add(Clip.FromText("把喜欢的文字、图片和链接收藏起来。", "微信"), 25);
        Add(Clip.FromText("dotnet build -c Release", "Code"), 38);
        Add(Clip.FromText("https://learn.microsoft.com/zh-cn/windows/", "Chrome"), 51);
        Add(Clip.FromText("旅行清单\r\n相机、充电线、移动电源、耳机、速写本。", "OneNote"), 72);
        return list;
    }
}
