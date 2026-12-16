using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenClipboard.UI;

// Search paint lives above the read-only viewport, outside the FlowDocument.
// No RTF mutation, fragmented runs, selection changes or undo entries.
public sealed class PreviewMatches : FrameworkElement
{
    private TextBoxBase? target;
    private bool rechecking;
    private RichFlow.Layout? layout;
    private string text = "";
    private string[] terms = [];
    private (int Start, int Length) selected;
    private readonly List<(int Start, int Length)> hits = [];
    private static readonly DependencyProperty TintProperty = DependencyProperty.Register(
        "Tint", typeof(Brush), typeof(PreviewMatches), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly Pen outline = new(new SolidColorBrush(Color.FromArgb(240, 248, 145, 34)), 1.3);
    private readonly Pen underline = new(new SolidColorBrush(Color.FromArgb(205, 255, 187, 48)), 1.4);

    internal int Count => hits.Count;
    internal int Drawn { get; private set; }

    internal void Release()
    {
        target = null;
        layout = null;
        text = "";
        terms = [];
        hits.Clear();
        hits.TrimExcess();
    }

    internal void Observe(params TextBoxBase[] controls)
    {
        SetResourceReference(TintProperty, "MatchTint");
        foreach (var control in controls)
        {
            control.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
            {
                if (control == target && hits.Count > 0) InvalidateVisual();
            }));
            control.IsVisibleChanged += (_, _) => InvalidateVisual();
        }
    }

    internal string Set(TextBoxBase view, string value, string[] query,
        (int Start, int Length) selection, RichFlow.Layout? map)
    {
        target = view;
        layout = map;
        selected = selection;
        if (text != value || !terms.SequenceEqual(query))
        {
            hits.Clear();
            text = value;
            terms = query;
            if (query.Length > 0 && value.Length > 0)
            {
                // Only the displayed page is indexed. Merge overlapping terms
                // and never rescan the entire document on F3 or on scroll.
                int[] lengths = new int[value.Length];
                foreach (string word in query.Take(16))
                {
                    if (word.Length == 0) continue;
                    for (int start = 0; start < value.Length; )
                    {
                        int index = Results.Index(value, word, start);
                        if (index < start || index >= value.Length) break;
                        int end = Math.Min(value.Length, index + word.Length);
                        if (end < value.Length && char.IsLowSurrogate(value[end])) end++;
                        lengths[index] = Math.Max(lengths[index], end - index);
                        start = end;
                    }
                }
                for (int i = 0; i < lengths.Length;)
                {
                    if (lengths[i] == 0) { i++; continue; }
                    hits.Add((i, lengths[i]));
                    i += lengths[i];
                }
            }
        }
        InvalidateVisual();
        if (hits.Count == 0 || selection.Length == 0) return "";
        int active = hits.BinarySearch(selection);
        return active < 0 ? "" : $"{active + 1}/{hits.Count}";
    }

    private int TopIndex()
    {
        var point = new Point(1, 1);
        if (target is TextBox plain) return plain.GetCharacterIndexFromPoint(point, true);
        if (target is RichTextBox rich && rich.GetPositionFromPoint(point, true) is TextPointer first)
            return new TextRange(rich.Document.ContentStart, first).Text.Length;
        return 0;
    }

    private (Rect Left, Rect Right) Bounds(int start, int length)
    {
        if (target is TextBox plain)
            return (plain.GetRectFromCharacterIndex(start), plain.GetRectFromCharacterIndex(start + length - 1, true));
        var range = layout!.Range(start, length);
        return (range.Start.GetCharacterRect(LogicalDirection.Forward), range.End.GetCharacterRect(LogicalDirection.Backward));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        Drawn = 0;
        if (target is not { IsVisible: true } || hits.Count == 0 || !target.IsArrangeValid) return;
        // ScrollToHome can synchronously render between assigning a new page
        // and indexing that page. Never apply offsets from the previous page.
        if (target is TextBox plain && plain.Text != text) return;
        Point origin = target.TranslatePoint(new Point(), this);
        var clip = new Rect(origin.X + 2, origin.Y + 2, Math.Max(0, target.ActualWidth - 4), Math.Max(0, target.ActualHeight - 4));
        if (target.Template?.FindName("PART_ContentHost", target) is ScrollViewer scroller &&
            scroller.Template?.FindName("PART_ScrollContentPresenter", scroller) is FrameworkElement viewport)
            clip.Intersect(new Rect(viewport.TranslatePoint(new Point(), this), viewport.RenderSize));
        if (clip.IsEmpty) return;
        drawing.PushClip(new RectangleGeometry(clip));
        try
        {
            if (target is RichTextBox rich && !rich.Document.ContentStart.HasValidLayout)
            {
                AfterReflow();
                return;
            }
            int first = hits.BinarySearch((Math.Max(0, TopIndex()), 0));
            first = Math.Max(0, (first < 0 ? ~first : first) - 1);
            // Bound paint work even for pathological one-character matches.
            for (int i = first; i < Math.Min(hits.Count, first + 512); ++i)
            {
                var hit = hits[i];
                var (left, right) = Bounds(hit.Start, hit.Length);
                if (left.IsEmpty || right.IsEmpty) continue;
                if (left.Top + origin.Y > clip.Bottom) break;
                if (right.Bottom + origin.Y < clip.Top) continue;
                bool active = hit == selected;
                int end = hit.Start + hit.Length;
                // Split a wrapped hit only where its visual line changes.
                int at = hit.Start;
                while (at < end && Drawn < 512)
                {
                    int last = end;
                    if (right.Top >= left.Bottom - .5)
                    {
                        int min = at + 1, max = end;
                        while (min < max)
                        {
                            int middle = (min + max + 1) / 2;
                            var rect = Bounds(at, middle - at).Right;
                            if (!rect.IsEmpty && rect.Top < left.Bottom - .5) min = middle;
                            else max = middle - 1;
                        }
                        last = min;
                        right = Bounds(at, last - at).Right;
                    }
                    if (!right.IsEmpty)
                    {
                        double width = Math.Abs(right.X - left.X);
                        if (width > .1)
                        {
                            var bounds = new Rect(origin.X + Math.Min(left.X, right.X) - .5, origin.Y + left.Y,
                                width + 1, Math.Max(1, left.Height));
                            drawing.DrawRoundedRectangle(active ? null : (Brush?)GetValue(TintProperty), active ? outline : null, bounds, 2, 2);
                            if (!active)
                                drawing.DrawLine(underline, new Point(bounds.Left + 1, bounds.Bottom - 1),
                                    new Point(bounds.Right - 1, bounds.Bottom - 1));
                            Drawn++;
                        }
                    }
                    at = last;
                    if (at == end) break;
                    (left, right) = Bounds(at, end - at);
                    if (left.IsEmpty || right.IsEmpty || left.Top + origin.Y > clip.Bottom) break;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // A FlowDocument can still be paginating while the parent
            // control has valid bounds. Retry after this layout pass.
            AfterReflow();
        }
        finally { drawing.Pop(); }
    }

    private void AfterReflow()
    {
        if (rechecking) return;
        rechecking = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsVisible) InvalidateVisual();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => rechecking = false));
        }));
    }
}
