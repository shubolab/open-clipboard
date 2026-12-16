using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class MarkupWindow
{
    private static readonly (string Name, string Symbol, MarkTool? Tool)[] ToolsList =
    [
        ("画笔", "Edit", MarkTool.Pen), ("箭头", "Arrow", MarkTool.Arrow), ("矩形", "Frame", MarkTool.Frame),
        ("椭圆", "Ellipse", MarkTool.Ellipse), ("文字", "Text", MarkTool.Label), ("遮挡", "Cover", MarkTool.Cover),
        ("裁剪", "Crop", MarkTool.Crop), ("旋转", "Rotate", null)
    ];

    private void BuildToolbar()
    {
        foreach (var option in ToolsList)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Symbol { Kind = option.Symbol, Width = 17, Height = 17, Margin = new Thickness(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = option.Name });
            var button = new Button
            {
                Style = (Style)FindResource("Flat"), Content = content, Tag = option.Tool,
                Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(1, 0, 1, 0),
                ToolTip = option.Tool == null ? "顺时针旋转 90°  Ctrl+R" : option.Name
            };
            AutomationProperties.SetName(button, option.Name);
            button.Click += (_, _) =>
            {
                if (option.Tool is MarkTool tool) Choose(tool);
                else if (edits != null) { fitting = true; Apply(edits.Page.Rotate()); }
            };
            ToolBar.Children.Add(button);
        }

        foreach (var swatch in new[] { ("红色", "#ED444E"), ("橙色", "#FF962B"), ("黄色", "#FFDB38"),
            ("绿色", "#23B77C"), ("蓝色", "#2685FD"), ("紫色", "#8557E6"), ("白色", "#FFFFFF"), ("黑色", "#161725") })
        {
            var color = (Color)ColorConverter.ConvertFromString(swatch.Item2);
            var ellipse = new Ellipse { Fill = new SolidColorBrush(color), Width = 19, Height = 19, StrokeThickness = 1 };
            ellipse.SetResourceReference(Shape.StrokeProperty, "Line");
            var button = new Button
            {
                Style = (Style)FindResource("Icon"), Width = 29, Height = 29, ToolTip = swatch.Item1, Content = ellipse, Tag = color
            };
            AutomationProperties.SetName(button, swatch.Item1);
            button.Click += (_, _) => { Canvas.Ink = color; Highlight(ColorsBar, color); };
            ColorsBar.Children.Add(button);
        }
        foreach (var stroke in new[] { ("细", 2.0), ("中", 4.0), ("粗", 8.0) })
        {
            var sample = new Ellipse { Width = stroke.Item2 + 2, Height = stroke.Item2 + 2 };
            sample.SetResourceReference(Shape.FillProperty, "Ink");
            var button = new Button
            {
                Style = (Style)FindResource("Icon"), Width = 29, Height = 29, Content = sample, Tag = stroke.Item2, ToolTip = stroke.Item1
            };
            AutomationProperties.SetName(button, stroke.Item1 + "线条");
            button.Click += (_, _) => { weight = stroke.Item2; Highlight(Widths, weight); RenderPage(); };
            Widths.Children.Add(button);
        }
        Highlight(ColorsBar, Canvas.Ink);
        Highlight(Widths, weight);
    }

    private static void Highlight(StackPanel panel, object selected)
    {
        foreach (Button button in panel.Children)
        {
            bool active = selected.Equals(button.Tag);
            if (active) button.SetResourceReference(BackgroundProperty, "AccentSoft");
            else button.ClearValue(BackgroundProperty);
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "已选" : "");
        }
    }

    internal void Choose(MarkTool tool)
    {
        Canvas.Cancel();
        Canvas.Tool = tool;
        Highlight(ToolBar, tool);
        bool fixedTool = tool is MarkTool.Cover or MarkTool.Crop;
        Options.Visibility = fixedTool ? Visibility.Collapsed : Visibility.Visible;
        ToolInfo.Visibility = fixedTool ? Visibility.Visible : Visibility.Collapsed;
        ToolInfo.Text = tool == MarkTool.Crop ? "裁剪框外的区域将在保存时移除" : "使用不透明的黑色覆盖选区";
        TextOption.Visibility = tool == MarkTool.Label ? Visibility.Visible : Visibility.Collapsed;
        Describe();
        if (tool == MarkTool.Label) { LabelText.Focus(); LabelText.SelectAll(); }
    }

    private void LabelChanged(object sender, TextChangedEventArgs e)
    {
        Canvas.Label = LabelText.Text;
        LabelHint.Visibility = string.IsNullOrEmpty(Canvas.Label) ? Visibility.Visible : Visibility.Collapsed;
    }
}
