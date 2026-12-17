using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

internal partial class DragCard : UserControl
{
    internal DragCard(Row row, int count, bool plain)
    {
        InitializeComponent();
        DataContext = row;
        Amount.Text = string.Format(Words.ClipCount, count);
        Pill.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        string name = Row.DisplaySource(row.Clip.Source);
        Info.Text = plain && row.Clip.Editable ?
            (name.Length > 0 ? name + Words.PlainSuffix : Words.PlainTextLabel) : row.CardInfo;

        if (row.PreviewTile)
        {
            Glyph.Visibility = Origin.Visibility = Visibility.Collapsed;
            if (row.Icon.Available) SmallOrigin.Visibility = Visibility.Visible;
            if (row.FileThumbnail is { } cover)
            {
                Tile.Width = 64;
                Tile.Height = 48;
                Tile.Background = new ImageBrush(cover) { Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(Tile.Background, BitmapScalingMode.HighQuality);
            }
            else if (row.Thumbnail is { } image)
            {
                Tile.Width = 64;
                Tile.Height = 48;
                Tile.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
            else Tile.Background = row.Swatch;
        }
        else if (row.Icon.Available) Glyph.Visibility = Visibility.Collapsed;
        else Origin.Visibility = Visibility.Collapsed;
    }
}
