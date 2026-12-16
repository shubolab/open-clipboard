using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class TextEditorWindow
{
    private static readonly (TypefaceKind Kind, string Name)[] Families =
    [
        (TypefaceKind.Default, "默认字体"), (TypefaceKind.YaHei, "微软雅黑"),
        (TypefaceKind.Song, "宋体"), (TypefaceKind.Kai, "楷体"),
        (TypefaceKind.Arial, "Arial"), (TypefaceKind.Serif, "Georgia"),
        (TypefaceKind.Times, "Times New Roman"), (TypefaceKind.Mono, "Consolas")
    ];

    private T Current<T>(DependencyProperty property, T fallback) =>
        Editor.Selection.GetPropertyValue(property) is T value ? value : fallback;
    private double Points => Current(TextElement.FontSizeProperty, Editor.FontSize) * .75;
    private bool Strong => Current(TextElement.FontWeightProperty, FontWeights.Normal).ToOpenTypeWeight() >= 600;
    private bool Slant => Current(TextElement.FontStyleProperty, FontStyles.Normal) != FontStyles.Normal;

    private bool Marked(TextDecorationLocation location) =>
        Current(Inline.TextDecorationsProperty, new TextDecorationCollection()).Any(d => d.Location == location);

    private void UpdateTools()
    {
        Undo.IsEnabled = Editor.CanUndo;
        Redo.IsEnabled = Editor.CanRedo;
        if (!rich) return;
        static void Mark(Button button, bool selected)
        {
            if (selected)
            {
                button.SetResourceReference(BackgroundProperty, "AccentSoft");
                button.SetResourceReference(ForegroundProperty, "Accent");
            }
            else { button.ClearValue(BackgroundProperty); button.ClearValue(ForegroundProperty); }
        }
        Mark(Bold, Strong);
        Mark(Italic, Slant);
        Mark(Underline, Marked(TextDecorationLocation.Underline));
        Mark(Strike, Marked(TextDecorationLocation.Strikethrough));
        PointSize.Content = Points.ToString("0.#") + " pt";
        var font = Current(TextElement.FontFamilyProperty, Editor.FontFamily);
        FontName.Text = Families.First(f => f.Kind == LetterStyle.DisplayFace(font.Source)).Name;
        Family.ToolTip = "字体  ·  " + FontName.Text;
        Swatch.Background = Current(TextElement.ForegroundProperty, Editor.Foreground);
        Marker.Background = Current(TextElement.BackgroundProperty, (Brush)FindResource("Highlight"));
    }

    internal void Toggle(string name)
    {
        if (!rich) return;
        Editor.Focus();
        switch (name)
        {
            case "bold": Apply(TextElement.FontWeightProperty, Strong ? FontWeights.Normal : FontWeights.Bold); break;
            case "italic": Apply(TextElement.FontStyleProperty, Slant ? FontStyles.Normal : FontStyles.Italic); break;
            case "under": case "strike":
                bool under = Marked(TextDecorationLocation.Underline) ^ name == "under";
                bool strike = Marked(TextDecorationLocation.Strikethrough) ^ name == "strike";
                Apply(Inline.TextDecorationsProperty, RichFlow.Decorations(under, strike));
                break;
        }
    }

    private void StyleClicked(object sender, RoutedEventArgs e) => Toggle((string)((Button)sender).Tag);

    internal void Apply(DependencyProperty property, object value)
    {
        Editor.Focus();
        Editor.Selection.ApplyPropertyValue(property, value);
        UpdateTools();
    }

    private ContextMenu Menu(Button target) => new() { PlacementTarget = target, Placement = PlacementMode.Bottom };

    private static void Option(ContextMenu menu, string label, Action command, string keys = "", object? icon = null)
    {
        var option = new MenuItem { Header = label, InputGestureText = keys, Icon = icon };
        option.Click += (_, _) => command();
        menu.Items.Add(option);
    }

    private void ChooseFamily(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Family);
        foreach (var (kind, label) in Families)
        {
            var font = kind == TypefaceKind.Default ? Editor.FontFamily : new FontFamily(LetterStyle.DisplayFont(kind));
            Option(menu, label, () => Apply(TextElement.FontFamilyProperty, font), FontName.Text == label ? "✓" : "");
        }
        menu.IsOpen = true;
    }

    private void ChooseSize(object sender, RoutedEventArgs e)
    {
        var menu = Menu(PointSize);
        foreach (int n in new[] { 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 64, 72, 96 })
            Option(menu, n + " pt", () => SetSize(n), Math.Abs(Points - n) < .01 ? "✓" : "");
        menu.IsOpen = true;
    }

    private void Smaller(object sender, RoutedEventArgs e) => ChangeSize(-1);
    private void Larger(object sender, RoutedEventArgs e) => ChangeSize(1);
    internal void ChangeSize(int by) => SetSize((rich ? Points : plainSize) + by);

    private void SetSize(double size)
    {
        size = Math.Max(8, Math.Min(96, size));
        if (rich) Apply(TextElement.FontSizeProperty, size * 4 / 3);
        else
        {
            plainSize = (int)size;
            Editor.FontSize = plainSize * 4.0 / 3;
            // FlowDocument in a RichTextBox has its own default font size.
            Editor.Document.FontSize = Editor.FontSize;
            Status.Text = "纯文本   ·   显示字号 " + plainSize + " pt";
            Editor.Focus();
        }
    }

    private void ChooseColor(object sender, RoutedEventArgs e)
    {
        bool paper = sender == Paper;
        var menu = Menu((Button)sender);
        Option(menu, paper ? "取消高亮" : "自动颜色", () =>
            Apply(paper ? TextElement.BackgroundProperty : TextElement.ForegroundProperty, paper ? Brushes.Transparent : Editor.Foreground));
        menu.Items.Add(new Separator());
        (string Name, int Value)[] colors = paper
            ? [("杏黄", 0xFFE698), ("浅橙", 0xFFD8AF), ("樱粉", 0xFFC9D7), ("淡紫", 0xD7CDFF),
               ("水蓝", 0xB9DDFF), ("薄荷", 0xAAEBD6), ("青柠", 0xDAF3A1), ("银灰", 0xCCD3DF)]
            : [("石墨", 0x232336), ("灰色", 0x717789), ("紫色", 0x5946CD), ("蓝色", 0x2366CE),
               ("青色", 0x007C80), ("绿色", 0x147A49), ("橙色", 0xBC5517), ("红色", 0xC72F48), ("粉色", 0xC13481)];
        foreach (var (name, rgb) in colors)
        {
            var chip = new Border
            {
                Background = RichFlow.BrushFor(rgb), CornerRadius = new CornerRadius(4),
                Width = 20, Height = 16, Margin = new Thickness(12, 0, 0, 0)
            };
            // The menu template reserves the right column for key labels.
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(chip);
            var option = new MenuItem { Header = label, ToolTip = "#" + rgb.ToString("X6") };
            option.Click += (_, _) =>
            {
                if (!paper) Apply(TextElement.ForegroundProperty, RichFlow.BrushFor(rgb, RichFlow.Dark ? 0x232530 : 0xFFFFFF));
                else
                {
                    using (Editor.DeclareChangeBlock())
                    {
                        if (Current(TextElement.ForegroundProperty, Editor.Foreground) == Editor.Foreground)
                            Apply(TextElement.ForegroundProperty, RichFlow.BrushFor(0x202236, rgb, automatic: true));
                        Apply(TextElement.BackgroundProperty, RichFlow.BrushFor(rgb));
                    }
                }
            };
            menu.Items.Add(option);
        }
        menu.IsOpen = true;
    }

    private void ShowMore(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Extra);
        Option(menu, "查找与替换", () => OpenFind(true), "Ctrl+H");
        Option(menu, "从历史插入", () => { Editor.Focus(); panel.Open(true); }, panel.ActiveKey);
        if (rich)
        {
            Option(menu, "清除选区样式", () =>
            {
                Editor.Focus();
                if (!Editor.Selection.IsEmpty) Editor.Selection.ClearAllProperties();
                UpdateTools();
            });
        }
        Option(menu, "恢复显示比例", () => ResetZoom(sender, e), "Ctrl+0");
        if (source != null) Option(menu, "另存为新记录", () => _ = Save(true), "Ctrl+Shift+S");
        Option(menu, "新建文本", () => panel.EditText(null, this));
        menu.IsOpen = true;
    }
}
