using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OpenClipboard.UI;

internal sealed class DragCue : IDisposable
{
    private readonly Popup popup;
    internal DragCard Card { get; }
    private readonly Row origin;
    private readonly FrameworkElement target;

    internal DragCue(FrameworkElement owner, Row row, int count, bool plain)
    {
        target = owner;
        origin = row;
        Card = new DragCard(row, count, plain);
        popup = new Popup
        {
            PlacementTarget = target, Placement = PlacementMode.Relative, Child = Card, AllowsTransparency = true,
            StaysOpen = true, IsHitTestVisible = false, Focusable = false
        };
    }

    internal void Position(bool allowed)
    {
        if (!target.IsVisible) return;
        var point = Mouse.GetPosition(target);
        popup.HorizontalOffset = point.X + 16;
        popup.VerticalOffset = point.Y + 18;
        Card.Opacity = allowed ? .98 : .8;
        if (!popup.IsOpen)
        {
            popup.IsOpen = true;
            origin.Moving = true;
        }
    }

    public void Dispose()
    {
        origin.Moving = false;
        popup.IsOpen = false;
    }
}
