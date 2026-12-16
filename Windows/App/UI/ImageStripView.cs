using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Fixed five-cell window shared by quick previews, markup and folder export.
// Never use a group's cover as a placeholder for another page.
internal sealed class ImageStripView(Panel strip)
{
    private CancellationTokenSource? pending;
    internal void Clear()
    {
        pending?.Cancel();
        strip.Children.Clear();
    }

    internal async void Show(MainWindow? panel, int total, int selected, Func<int, (Clip Clip, int Page)> at,
        Action<int>? choose, int width = 70, int height = 50)
    {
        Clear();
        int first = choose == null ? 0 : Math.Max(0, Math.Min(selected - 2, total - 5));
        var missing = new List<(Clip Clip, int Page)>();
        var waiting = new List<Border>();
        for (int i = first; i < Math.Min(first + 5, total); ++i)
        {
            int position = i;
            var (clip, page) = at(i);
            var cell = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(6) };
            cell.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            bool more = choose == null && total > 5 && i == first + 4;
            var number = new TextBlock
            {
                Text = more ? $"+{total - i}" : (i + 1).ToString(), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold
            };
            number.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            cell.Child = number;
            if (!more)
            {
                if (page == 0 && clip.Thumbnail is { } thumbnail) Paint(cell, Pictures.Decode(thumbnail));
                else if (panel != null) { missing.Add((clip, page)); waiting.Add(cell); }
            }
            if (choose == null)
            {
                cell.Margin = new Thickness(3, 0, 3, 0);
                strip.Children.Add(cell);
                continue;
            }
            string label = clip.IsImageGroup ? string.Format(Words.ImageGroupPosition, page + 1, clip.ImageCount) :
                string.Format(Words.Pixels, clip.Width, clip.Height);
            var item = new Button
            {
                Content = cell, Height = height, Width = width, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                IsTabStop = false, Focusable = false, Background = Brushes.Transparent,
                ToolTip = string.Format(Words.NthImage, position + 1, clip.Title.Length > 0 ? clip.Title + " · " + label : label)
            };
            AutomationProperties.SetName(item, (string)item.ToolTip);
            item.Click += (_, _) => choose(position);
            var frame = new Border
            {
                BorderThickness = new Thickness(2), Padding = new Thickness(2), Margin = new Thickness(2, 0, 2, 0),
                CornerRadius = new CornerRadius(10), Child = item
            };
            if (position == selected) frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            strip.Children.Add(frame);
        }
        if (panel == null || missing.Count == 0) return;
        using var request = pending = new CancellationTokenSource();
        try
        {
            var images = await panel.LoadStrip(missing.ToArray(), request.Token);
            if (request.IsCancellationRequested || request != pending) return;
            for (int i = 0; i < waiting.Count; i++) Paint(waiting[i], images[i]);
        }
        catch (Exception) { /* Keep numbered buttons usable if a thumbnail is unavailable. */ }
        finally { if (pending == request) pending = null; }
    }

    private static void Paint(Border cell, ImageSource image)
    {
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        cell.Background = brush;
        cell.Child = null;
    }
}
