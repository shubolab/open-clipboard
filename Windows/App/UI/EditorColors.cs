using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Mode = OpenClipboard.UI.PreviewColors.Mode;

namespace OpenClipboard.UI;

// Bind the colour of a brush, never replace a Run when the desktop changes
// appearance. WPF would treat that as a document edit and clear redo.
// The original colour travels with the brush through splits and undo.
internal static class EditorColors
{
    private static readonly DependencyObject Palette = new();
    private static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(Mode), typeof(EditorColors), new PropertyMetadata(Mode.Light));

    internal static void Configure(Mode mode) => Palette.SetValue(ModeProperty, mode);
    internal static Brush Ink(int? ink, int? paper) => Paint(ink, new Shade(ink, paper, false));
    internal static Brush Paper(int paper) => Paint(paper, new Shade(null, paper, true));

    private static Brush Paint(int? source, Shade shade)
    {
        // WPF coalesces solid brushes by visible ARGB. Adapted colours
        // can look identical while carrying distinct source formatting
        // (white page vs clear highlight, black ink vs automatic).
        // A single gradient stop paints a uniform fill with its own identity.
        var brush = RichFlow.Tagged(new LinearGradientBrush(), source);
        var stop = new GradientStop();
        brush.GradientStops.Add(stop);
        BindingOperations.SetBinding(stop, GradientStop.ColorProperty, new Binding
        {
            Path = new PropertyPath(ModeProperty), Source = Palette, Converter = shade, Mode = BindingMode.OneWay
        });
        return brush;
    }

    private sealed class Shade(int? ink, int? paper, bool background) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            Mode mode = (Mode)value;
            int canvas = mode == Mode.Light ? 0xFFFFFF : 0x232530;
            int? fill = mode == Mode.Dark ? PreviewColors.DarkPaper(paper, canvas) : paper;
            if (background) return fill is int rgb ? RichFlow.From(rgb) : Colors.Transparent;
            int foreground = ink ?? (mode == Mode.Light ? 0x202236 : 0xF3F4FD);
            if (mode == Mode.Dark) foreground = PreviewColors.DarkInk(foreground, fill ?? canvas);
            else if (ink == null && fill is int surface) foreground = PreviewColors.Readable(foreground, surface);
            return RichFlow.From(foreground);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
