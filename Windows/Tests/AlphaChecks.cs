using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Automation;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckAlphaCodes(string path)
    {
        CheckColorData();
        const string token = "  #71A8  ";
        var before = Clip.FromText(token, "paint");
        var display = before.WithColors(HexRecognition.WithHash);
        Check(before.ArchiveKind == Kind.Text && display.Kind == Kind.Color && display.Digest == before.Digest &&
            display.WithColors(HexRecognition.Off).Kind == Kind.Text,
            "a legacy four-digit text row can display as color without changing identity");
        Check(TextOutput.Hex(token) == "#7711AA88" && TextOutput.Hex("#ffee9900") == "#FFEE9900" &&
            TextOutput.Hex("#123F") == "#112233FF" && TextOutput.Rgb("#abc0") == "rgba(170, 187, 204, 0)",
            "CSS alpha follows blue, including fully opaque and fully transparent colors");
        foreach (string bad in new[] { "#1", "1234", "abcd1234", "##ABCD", "ZFF0", "#abcde", " #1234\n#ffff ", "#12é4", "#12Ｂ4" })
        {
            Check(Clip.FromText(bad, "test").WithColors(HexRecognition.IncludeBare).Kind != Kind.Color, "skip invalid token " + bad);
            Fails<InvalidDataException>(() => TextOutput.Rgb(bad), "reject invalid color " + bad);
        }
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Check(TextOutput.Rgb("#7164e880") == "rgba(113, 100, 232, 0.502)", "decimal separator is stable");
            Check(Enumerable.Range(0, 256).All(a =>
            {
                string rgb = TextOutput.Rgb("#abcdef" + a.ToString("x2"));
                string alpha = rgb.Substring(rgb.LastIndexOf(' ') + 1).TrimEnd(')');
                return Math.Round(255 * double.Parse(alpha, CultureInfo.InvariantCulture)) == a;
            }), "all 256 opacity steps round-trip through the decimal form");
        }
        finally { CultureInfo.CurrentCulture = prior; }

        using var archive = new MemoryStream();
        using (var store = new History(path))
        {
            var first = store.Add(new Entry(before));
            store.Rename(first.Id, "蓝紫");
            store.SetMembership([first.Id], "Pinned");
            Check(store.GetSelection([first.Id]).Item.Text == token && store.GetSelection([first.Id], true).Item.Text == token,
                "ordinary copy and plain copy preserve source spelling");
            store.WriteArchive(archive);
            using var output = new MemoryStream();
            PasteNow.Export(store.Groups, store.Items, null, c => store.Get(c.Id)).Write(output);
            string json = Encoding.UTF8.GetString(output.ToArray());
            output.Position = 0;
            Check(json.Contains("\"colorHex\":" + 0x7711aa) && PasteNow.Read(output).Entries.Single().Item.Text == token,
                "PasteNow keeps the source and exports only RGB in its 24-bit field");
        }
        archive.Position = 0;
        var record = ArchiveFile.Read(archive).Entries.Single().Item;
        Check(record.ArchiveKind == Kind.Text && record.WithColors(HexRecognition.IncludeBare).Kind == Kind.Color &&
            record.Text == token && record.Pinned, "local archive stays compatible with the plain fallback");
        using var reopened = new History(path);
        var restored = reopened.Add(Text(token));
        Check(reopened.Items.Length == 1 && restored.Title == "蓝紫" && restored.Kind == Kind.Color && restored.Pinned,
            "reopen and recapture an existing alpha code without losing annotations");
    }

    private static void CheckAlphaPreview(MainWindow panel, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        var clip = Clip.FromText("#7164e880", "figma").WithColors(HexRecognition.WithHash);
        panel.Detail(new Row(clip, [], DateTime.Now), false);
        RenderExample(panel, "color-alpha", screenshots);
        var page = (DetailPage)panel.Page.Content;
        Check(page.RgbCode.Text == "rgba(113, 100, 232, 0.502)" && page.HexCode.Text == "#7164E880" &&
            page.AlphaBadge.IsVisible && page.OpaqueHue.Fill is SolidColorBrush { Color.R: 113, Color.G: 100, Color.B: 232 } &&
            page.Swatch.Background is DrawingBrush { IsFrozen: true, TileMode: TileMode.Tile },
            "checkerboard and opaque hue have the correct channel order");
        Check(AutomationProperties.GetName(page.Rgb).Contains(page.RgbCode.Text) &&
            AutomationProperties.GetName(page.Hex).Contains(page.HexCode.Text), "color controls announce their output");
        double width = panel.Width, height = panel.Height;
        panel.Width = 366;
        panel.Height = 418;
        panel.Detail(new Row(Clip.FromText("#FFABCDEF", "figma").WithColors(HexRecognition.WithHash), [], DateTime.Now), false);
        RenderExample(panel, "color-alpha-small", screenshots);
        page = (DetailPage)panel.Page.Content;
        Check(page.Swatch.ActualHeight >= 50 && page.Rgb.IsVisible &&
            page.RgbCode.Text == "rgba(255, 171, 205, 0.937)", "narrow color details keep both copy actions");
        panel.Width = width;
        panel.Height = height;
    }
}
