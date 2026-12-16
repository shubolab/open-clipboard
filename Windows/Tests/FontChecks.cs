using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckDisplayFonts(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        const string text = "清单 · 湖畔春日 🪷";
        var formatted = new StyledText.Builder();
        formatted.Add("旅行手记 🪷", new LetterStyle { Face = TypefaceKind.Serif, Bold = true });
        var note = formatted.Build();
        using var store = History.Demo([Text(text), note.Encode("chrome")]);
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21500, Top = -21500,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 528
        };
        panel.Show();
        panel.Search.Text = "🪷";
        WaitFor(() => panel.List.Items.Count == 2, "emoji query matches plain and styled text");
        var box = new RichTextBox { FontFamily = panel.FontFamily };
        RichFlow.Show(box, note);
        var styled = new RichFlow.Layout(box).Value;
        Check(styled.Text == note.Text && styled.Pieces.Single().Style.Face == TypefaceKind.Serif,
            "editor keeps primary family and exact text");
        var formats = TextFormats.Unpack(styled.Encode("writer").Attachment!);
        Check(!Encoding.UTF8.GetString(formats.Html!).Contains("Segoe UI Emoji") &&
            !Encoding.ASCII.GetString(formats.Rtf!).Contains("Segoe UI Emoji"), "display fonts do not leak to clipboard");
        foreach (TypefaceKind face in Enum.GetValues(typeof(TypefaceKind)))
            Check(LetterStyle.DisplayFace(LetterStyle.DisplayFont(face)) == face, "primary font " + face);

        // Older Windows installations may lack this character. When the
        // local font has it, verify actual drawn glyphs, not just UTF-16.
        bool installed = new Typeface("Segoe UI Emoji").TryGetGlyphTypeface(out var emoji) &&
            emoji.CharacterToGlyphMap.ContainsKey(0x1FAB7);
        IEnumerable<GlyphRun> Glyphs(Drawing? drawing)
        {
            if (drawing is GlyphRunDrawing glyph) yield return glyph.GlyphRun;
            if (drawing is DrawingGroup group)
                foreach (Drawing child in group.Children)
                    foreach (var run in Glyphs(child)) yield return run;
        }
        foreach (var view in new[] { ViewMode.Rich, ViewMode.Compact, ViewMode.Grid })
        {
            panel.SwitchView(view);
            Pump();
            WaitFor(() => panel.List.Items.Cast<Row>().Any(row => row.Clip.HasFormatting &&
                panel.List.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item &&
                item.Template.FindName("Caption", item) is CaptionBlock caption &&
                caption.Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeights.Bold)), "rich caption " + view);
            RenderExample(panel, "emoji-" + view, screenshots);
            foreach (var item in panel.List.Items.Cast<Row>())
            {
                var cell = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(item);
                var label = (CaptionBlock)cell.Template.FindName("Caption", cell);
                Check(label.Text.Contains("🪷") && CaptionFits(label), "emoji remains in measured caption " + view);
                if (!installed) continue;
                var runs = Glyphs(VisualTreeHelper.GetDrawing(label)).Where(g =>
                    g.Characters != null && new string(g.Characters.ToArray()).Contains("🪷")).ToArray();
                Check(runs.Length > 0 && runs.All(r => !r.GlyphIndices.Contains((ushort)0)),
                    "non-missing glyph for lotus in " + view + " " + item.Clip.KindName);
            }
        }
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
