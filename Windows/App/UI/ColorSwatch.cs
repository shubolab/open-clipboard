using System.Windows;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal static class ColorSwatch
{
    internal static Brush Paint(ColorValue color, double square = 5)
    {
        var ink = new SolidColorBrush(Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue));
        ink.Freeze();
        if (color.Alpha == 255) return ink;

        // Keep the checker size independent of the host and the alpha in
        // the source. A transparent swatch should be visible in either theme.
        var area = new Rect(0, 0, 2 * square, 2 * square);
        var board = new DrawingGroup();
        using (var draw = board.Open())
        {
            var shade = new SolidColorBrush(Color.FromRgb(204, 208, 218));
            draw.DrawRectangle(Brushes.White, null, area);
            draw.DrawRectangle(shade, null, new Rect(0, 0, square, square));
            draw.DrawRectangle(shade, null, new Rect(square, square, square, square));
            draw.DrawRectangle(ink, null, area);
        }
        var tile = new DrawingBrush(board)
        {
            Viewbox = area, ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = area, ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        tile.Freeze();
        return tile;
    }
}
