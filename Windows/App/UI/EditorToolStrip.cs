using System;
using System.Windows;
using System.Windows.Controls;

namespace OpenClipboard.UI;

// Keep related tools together at narrow widths. Flexible space absorbs
// only the unused width of its own row, and disappears at a wrap.
public sealed class EditorToolStrip : Panel
{
    internal UIElement? Spring { get; set; }
    internal UIElement? Gap { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement item in InternalChildren)
            item.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Layout(availableSize.Width, false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, true);
        return finalSize;
    }

    private Size Layout(double width, bool arrange)
    {
        const double gutter = 10;
        double y = 0, x = 0, widest = 0;
        int first = 0, count = InternalChildren.Count;
        bool separated = true;
        void Finish(int end)
        {
            widest = Math.Max(widest, x);
            if (arrange)
            {
                double left = 0;
                bool space = true;
                for (int i = first; i < end; ++i)
                {
                    var child = InternalChildren[i];
                    if (child.Visibility == Visibility.Collapsed) continue;
                    bool gap = child == Spring || child == Gap;
                    if (!space && !gap) left += gutter;
                    double size = child == Spring ? Math.Max(0, width - x) : child.DesiredSize.Width;
                    child.Arrange(new Rect(left, y, size, 32));
                    left += size;
                    space = gap;
                }
            }
            first = end;
            y += 32;
            x = 0;
            separated = true;
        }

        for (int i = 0; i < count; ++i)
        {
            var child = InternalChildren[i];
            if (child.Visibility == Visibility.Collapsed) continue;
            bool gap = child == Spring || child == Gap;
            double spacing = separated || gap ? 0 : gutter;
            if (x > 0 && x + spacing + child.DesiredSize.Width > width)
            {
                Finish(i);
                spacing = 0;
            }
            x += spacing + child.DesiredSize.Width;
            separated = gap;
        }
        if (first < count) Finish(count);
        return new Size(widest, y);
    }
}
