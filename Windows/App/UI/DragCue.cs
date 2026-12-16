using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenClipboard.UI;

internal sealed class DragCue : IDisposable
{
    private readonly Popup popup;
    private readonly Border frame;
    private readonly FrameworkElement target;

    internal DragCue(FrameworkElement owner, Row row, int count, bool plain)
    {
        target = owner;
        var content = new DockPanel();
        content.Children.Add(new Border
        {
            Background = (Brush)owner.FindResource("Action"),
            CornerRadius = new CornerRadius(10), MinWidth = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock
            {
                Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Text = count.ToString("N0"), Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        });
        if (row.Thumbnail != null || row.Swatch != null)
            content.Children.Add(new Border
            {
                Width = 30, Height = 26, Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(4),
                Background = row.Thumbnail is { } image ? new ImageBrush(image) { Stretch = Stretch.UniformToFill } : row.Swatch
            });
        content.Children.Add(new TextBlock
        {
            Text = plain && row.Clip.Editable ? "纯文本  ·  " + row.Caption : row.Caption,
            MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            FontFamily = (FontFamily)owner.FindResource("Interface"), Foreground = (Brush)owner.FindResource("Ink")
        });
        frame = new Border
        {
            CornerRadius = new CornerRadius(10), Background = (Brush)owner.FindResource("Card"), BorderThickness = new Thickness(1),
            BorderBrush = (Brush)owner.FindResource("Focus"), Padding = new Thickness(8, 6, 12, 6), Child = content
        };
        popup = new Popup
        {
            PlacementTarget = target, Placement = PlacementMode.Relative, Child = frame, AllowsTransparency = true,
            StaysOpen = true, IsHitTestVisible = false, Focusable = false
        };
    }

    internal void Position(bool allowed)
    {
        if (!target.IsVisible) return;
        var point = Mouse.GetPosition(target);
        popup.HorizontalOffset = point.X + 16;
        popup.VerticalOffset = point.Y + 18;
        frame.Opacity = allowed ? .97 : .78;
        if (!popup.IsOpen) popup.IsOpen = true;
    }

    public void Dispose() => popup.IsOpen = false;
}
