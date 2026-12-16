using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OpenClipboard.UI;

// Fixed-height rows let the grid jump to any item, with only the viewport
// and a single overscan row on each side owning WPF controls or thumbnails.
public sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    internal const int RowHeight = 152;
    internal static int ColumnsFor(double width) => Math.Max(2, Math.Min(6, (int)((width + 8) / 174)));
    private int columns = 2;
    private double offset;
    private Size viewport, extent;
    private int first;
    private ItemsControl Owner => ItemsControl.GetItemsOwner(this);

    private int VisibleSelection()
    {
        bool Visible(int index)
        {
            double y = index / columns * RowHeight - offset;
            return index >= 0 && y < viewport.Height && y + RowHeight > 0;
        }
        if (Owner is not ListBox list || list.SelectedItems.Count == 0 || viewport.Height <= 0) return -1;
        if (list is HistoryListBox history && Visible(history.SelectionLead)) return history.SelectionLead;
        if (Visible(list.SelectedIndex)) return list.SelectedIndex;
        // Both ends of a large or disjoint selection may be offscreen.
        // Inspect just the realized cells, never all 10,000 selected rows.
        for (int i = 0; i < InternalChildren.Count; i++)
            if (InternalChildren[i] is ListBoxItem { IsSelected: true } && Visible(first + i)) return first + i;
        return -1;
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 400 : Math.Max(0, available.Width);
        double height = double.IsInfinity(available.Height) ? 600 : Math.Max(0, available.Height);
        int count = Owner?.Items.Count ?? 0;
        int next = ColumnsFor(width);
        if (columns != next || height < viewport.Height)
        {
            int selected = VisibleSelection();
            int anchor = selected >= 0 ? selected : (int)(offset / RowHeight) * columns;
            double y = anchor / columns * RowHeight - offset;
            if (selected >= 0 && height < viewport.Height)
                y = Math.Min(y, Math.Max(0, height - RowHeight));
            offset = anchor / next * RowHeight - y;
            columns = next;
        }
        var oldExtent = extent;
        var oldViewport = viewport;
        double original = offset;
        viewport = new Size(width, height);
        extent = new Size(width, ((count + columns - 1) / columns) * RowHeight);
        offset = Clamp(offset);
        if (oldExtent != extent || oldViewport != viewport || original != offset) ScrollOwner?.InvalidateScrollInfo();

        first = Math.Max(0, (int)(offset / RowHeight) - 1) * columns;
        int last = Math.Min(count - 1, ((int)((offset + height) / RowHeight) + 2) * columns - 1);
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(pos);
            if (index >= first && index <= last) continue;
            generator.Remove(pos, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (last < first) return viewport;
        var position = generator.GeneratorPositionFromIndex(first);
        int childIndex = position.Offset == 0 ? position.Index : position.Index + 1;
        using (generator.StartAt(position, GeneratorDirection.Forward, true))
        {
            for (int index = first; index <= last; index++, childIndex++)
            {
                var item = (UIElement)generator.GenerateNext(out bool created);
                if (created)
                {
                    if (childIndex >= children.Count) AddInternalChild(item);
                    else InsertInternalChild(childIndex, item);
                    generator.PrepareItemContainer(item);
                }
                item.Measure(new Size(Math.Max(0, (width + 8) / columns - 8), RowHeight));
            }
        }
        return viewport;
    }

    protected override Size ArrangeOverride(Size size)
    {
        double pitch = (size.Width + 8) / columns;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = first + i;
            InternalChildren[i].Arrange(new Rect(index % columns * pitch, (index / columns) * RowHeight - offset,
                Math.Max(0, pitch - 8), RowHeight));
        }
        return size;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
    {
        base.OnItemsChanged(sender, e);
        if (e.ItemUICount > 0 && e.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Move
            or System.Collections.Specialized.NotifyCollectionChangedAction.Remove
            or System.Collections.Specialized.NotifyCollectionChangedAction.Replace)
        {
            var pos = e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move ? e.OldPosition : e.Position;
            RemoveInternalChildRange(pos.Index, e.ItemUICount);
        }
        InvalidateMeasure();
    }

    // A new query can replace the list before the first measure of its
    // larger extent. In that case WPF must wait for container generation.
    internal bool CanReveal(int index) => viewport.Height > 0 && index / columns * RowHeight < extent.Height;

    protected override void BringIndexIntoView(int index)
    {
        if (index < 0 || index >= Owner.Items.Count) return;
        double row = (index / columns) * RowHeight;
        if (row < offset) SetVerticalOffset(row);
        else if (row + RowHeight > offset + viewport.Height) SetVerticalOffset(row + RowHeight - viewport.Height);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual == null || visual == this || !IsAncestorOf(visual)) return Rect.Empty;
        var child = ItemsControl.ContainerFromElement(Owner, visual);
        if (child != null) BringIndexIntoView(Owner.ItemContainerGenerator.IndexFromContainer(child));
        return rectangle;
    }

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentHeight => extent.Height;
    public double ExtentWidth => extent.Width;
    public double ViewportHeight => viewport.Height;
    public double ViewportWidth => viewport.Width;
    public double VerticalOffset => offset;
    public double HorizontalOffset => 0;
    public ScrollViewer? ScrollOwner { get; set; }
    private double Clamp(double y) => Math.Max(0, Math.Min(y, extent.Height - viewport.Height));
    public void SetVerticalOffset(double y)
    {
        if (double.IsNaN(y)) return;
        y = Clamp(y);
        if (Math.Abs(y - offset) < .01) return;
        offset = y;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }
    public void LineUp() => SetVerticalOffset(offset - RowHeight);
    public void LineDown() => SetVerticalOffset(offset + RowHeight);
    public void MouseWheelUp() => SetVerticalOffset(offset - RowHeight);
    public void MouseWheelDown() => SetVerticalOffset(offset + RowHeight);
    public void PageUp() => SetVerticalOffset(offset - viewport.Height);
    public void PageDown() => SetVerticalOffset(offset + viewport.Height);
    public void SetHorizontalOffset(double x) { }
    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }
}
