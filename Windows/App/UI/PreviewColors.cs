using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// The same sRGB luminance and paper rules as the macOS preview. Round
// toward the contrast endpoint so the final 8-bit brush still reaches 4.5.
internal static class PreviewColors
{
    private static readonly double[] Linear = BuildTable();
    private static double[] BuildTable()
    {
        double[] table = new double[256];
        for (int i = 0; i < table.Length; i++)
        {
            double s = i / 255.0;
            table[i] = s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
        }
        return table;
    }

    private static double Light(int rgb) =>
        .2126 * Linear[rgb >> 16 & 255] + .7152 * Linear[rgb >> 8 & 255] + .0722 * Linear[rgb & 255];

    internal static int Readable(int ink, int paper)
    {
        double from = Light(ink), background = Light(paper);
        if (Math.Max(from, background) + .05 >= 4.5 * (Math.Min(from, background) + .05)) return ink;
        bool white = 1.05 / (background + .05) >= (background + .05) / .05;
        double end = white ? 1 : 0;
        double needed = white ? 4.5 * (background + .05) - .05 : (background + .05) / 4.5 - .05;
        double amount = (needed - from) / (end - from);
        int Adjust(int channel)
        {
            double start = Linear[channel & 255];
            double value = start + (end - start) * amount;
            int index = Array.BinarySearch(Linear, value);
            return index >= 0 ? index : Math.Min(255, Math.Max(0, ~index - (white ? 0 : 1)));
        }
        return Adjust(ink >> 16) << 16 | Adjust(ink >> 8) << 8 | Adjust(ink);
    }

    internal static int? DarkPaper(int? paper, int canvas)
    {
        if (paper is not int rgb || Light(rgb) <= .35) return paper;
        int r = rgb >> 16 & 255, g = rgb >> 8 & 255, b = rgb & 255;
        int spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        // Retain the pastel swatches offered by the Windows editor
        // (including silver) while removing neutral browser paper.
        if (spread < 16 || spread < 64 && Light(rgb) > .8) return null;
        int Tint(int source, int shift) => (int)Math.Round(.62 * (canvas >> shift & 255) + .38 * source);
        return Tint(r, 16) << 16 | Tint(g, 8) << 8 | Tint(b, 0);
    }

    // Common browser body text is explicitly near-black. When taking
    // away the white sheet use the normal reading colour for those runs,
    // instead of leaving entire paragraphs at the minimum contrast.
    internal static int DarkInk(int rgb, int behind)
    {
        int r = rgb >> 16 & 255, g = rgb >> 8 & 255, b = rgb & 255;
        int spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        if (spread <= 40 && Light(rgb) < .055 && Light(behind) <= .06) rgb = 0xF3F4FD;
        return Readable(rgb, behind);
    }

    internal static int? UniformPaper(StyledText source)
    {
        int? paper = null;
        bool mono = true;
        foreach (var (part, style) in source.Pieces)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            if (style.Paper == null || paper != null && paper != style.Paper) return null;
            paper = style.Paper;
            mono &= style.Face == TypefaceKind.Mono;
        }
        return paper is int rgb && (Light(rgb) <= .35 || mono) ? paper : null;
    }

    // One dynamic resource per visible preview. No global event subscriptions,
    // no reconstruction of a document while it has a selection or a scroll offset.
    private const string ModeKey = "RichPreviewMode";
    internal enum Mode { Light, Dark, OriginalDark }
    private static bool adapt = true;
    private static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(Mode), typeof(PreviewColors), new PropertyMetadata(Mode.Light, Changed));
    private static readonly DependencyProperty ContentProperty = DependencyProperty.RegisterAttached(
        "Content", typeof(Preview), typeof(PreviewColors));

    internal static void Configure(bool? enabled = null)
    {
        adapt = enabled ?? adapt;
        if (Application.Current == null) return;
        var resources = Application.Current.Resources;
        Mode mode = !RichFlow.Dark ? Mode.Light : adapt ? Mode.Dark : Mode.OriginalDark;
        if (!mode.Equals(resources[ModeKey])) resources[ModeKey] = mode;
        EditorColors.Configure(mode);
    }

    private sealed class Preview(List<(Run, LetterStyle)> runs, int? uniform)
    {
        internal void Paint(FrameworkElement element, Mode mode)
        {
            bool adjust = mode == Mode.Dark;
            int? canvas = adjust && uniform is int color && Light(color) > .35 ? null : uniform;
            if (element is CaptionBlock caption)
                caption.Paper = canvas is int fill ? RichFlow.BrushFor(fill) : null;
            int ink = mode == Mode.Light ? 0x202236 : 0xF3F4FD;
            // Also allow for the slightly lighter selected-row background.
            int surface = element is CaptionBlock ? 0x34314D : 0x232530;
            foreach (var (run, style) in runs)
            {
                if (uniform == null && style.Ink == null && style.Paper == null) continue;
                int? paper = canvas != null ? null : adjust ? DarkPaper(style.Paper, 0x232530) : style.Paper;
                int behind = canvas ?? paper ?? surface;
                int foreground = style.Ink ?? (canvas == null ? ink : Light(behind) > .179 ? 0 : 0xFFFFFF);
                if (adjust) foreground = DarkInk(foreground, behind);
                else if (canvas != null || style.Ink == null && paper != null)
                    foreground = Readable(foreground, behind);
                run.Foreground = RichFlow.BrushFor(style.Ink ?? ink, automatic: style.Ink == null, display: foreground);
                run.Background = style.Paper is int source
                    ? RichFlow.BrushFor(source, display: paper, transparent: paper == null)
                    : null;
            }
        }
    }

    private static void Changed(DependencyObject obj, DependencyPropertyChangedEventArgs args) =>
        (obj.GetValue(ContentProperty) as Preview)?.Paint((FrameworkElement)obj, (Mode)args.NewValue);

    internal static void Highlight(Run run)
    {
        run.SetResourceReference(TextElement.ForegroundProperty, "HighlightInk");
        run.SetResourceReference(TextElement.BackgroundProperty, "Highlight");
    }

    internal static void Bind(FrameworkElement element, InlineCollection inlines, StyledText value,
        string[]? terms = null, InlinePreview? pictures = null)
    {
        Clear(element);
        var runs = new List<(Run, LetterStyle)>(value.Pieces.Count);
        void Append(StyledText segment, bool match)
        {
            foreach (var (part, style) in segment.Pieces)
            {
                var run = RichFlow.Create(part, style, compact: element is TextBlock, preview: true);
                if (match) Highlight(run);
                else runs.Add((run, style));
                inlines.Add(run);
            }
        }
        int next = 0;
        if (terms is { Length: > 0 })
        {
            foreach (var (start, length) in CaptionLayout.Marks(value.Text, terms))
            {
                if (start > next) Append(value.Slice(next, start - next), false);
                Append(value.Slice(start, length), true);
                next = start + length;
            }
        }
        if (pictures is { Document.Count: > 0 }) pictures.Render(inlines, Append);
        else if (next == 0) Append(value, false);
        else if (next < value.Text.Length) Append(value.Slice(next, value.Text.Length - next), false);
        var preview = new Preview(runs, element is CaptionBlock { HistoryCard: true } ? UniformPaper(value) : null);
        element.SetResourceReference(ModeProperty, ModeKey);
        var initial = (Mode)element.GetValue(ModeProperty);
        element.SetValue(ContentProperty, preview);
        preview.Paint(element, initial);
    }

    internal static void Clear(FrameworkElement element)
    {
        if (element.GetValue(ContentProperty) == null) return;
        element.ClearValue(ContentProperty);
        element.ClearValue(ModeProperty);
        if (element is CaptionBlock caption) caption.Paper = null;
    }
}
