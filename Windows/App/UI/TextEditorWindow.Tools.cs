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
        (TypefaceKind.Default, Words.DefaultFont), (TypefaceKind.YaHei, Words.YaHei),
        (TypefaceKind.Song, Words.SimSun), (TypefaceKind.Kai, Words.KaiTi),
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
        Undo.IsEnabled = Editor.CanUndo || book?.CanUndo == true;
        Redo.IsEnabled = Editor.CanRedo || book?.CanRedo == true;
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
        Family.ToolTip = Words.FontPrefix + FontName.Text;
        var ink = Current(TextElement.ForegroundProperty, Editor.Foreground);
        var paper = Current(TextElement.BackgroundProperty, Editor.Background);
        int? source = RichFlow.ColorOf(ink, Editor.Foreground);
        if (source == null) Swatch.SetResourceReference(BackgroundProperty, "Ink");
        else Swatch.Background = ink;
        Ink.ToolTip = Words.TextColor + " · " + (source is int value ? $"#{value:X6}" : Words.AutoColor);
        int? mark = RichFlow.ColorOf(paper, Editor.Background);
        Paper.ToolTip = Words.HighlightColor + " · " + (mark is int fill ? $"#{fill:X6}" : Words.ClearHighlight);
        if (mark is int color)
        {
            if (!Equals(Marker.Tag, color))
            {
                Marker.Tag = color;
                Marker.Background = RichFlow.BrushFor(color);
                MarkerIcon.Foreground = RichFlow.BrushFor(PreviewColors.Readable(0x202236, color));
            }
        }
        else
        {
            Marker.Tag = null;
            Marker.SetResourceReference(BackgroundProperty, "Highlight");
            MarkerIcon.SetResourceReference(ForegroundProperty, "HighlightInk");
        }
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
            Status.Text = Words.FontDisplay + plainSize + " pt";
            Editor.Focus();
        }
    }

    private void ChooseColor(object sender, RoutedEventArgs e)
    {
        bool paper = sender == Paper;
        var menu = Menu((Button)sender);
        Option(menu, paper ? Words.ClearHighlight : Words.AutoColor, () => ChangeColor(paper, null));
        menu.Items.Add(new Separator());
        (string Name, int Value)[] colors = paper
            ? [(Words.Apricot, 0xFFE698), (Words.Peach, 0xFFD8AF), (Words.Blossom, 0xFFC9D7), (Words.Lavender, 0xD7CDFF),
               (Words.Sky, 0xB9DDFF), (Words.Mint, 0xAAEBD6), (Words.Lime, 0xDAF3A1), (Words.Silver, 0xCCD3DF)]
            : [(Words.Graphite, 0x232336), (Words.Gray, 0x717789), (Words.Purple, 0x5946CD), (Words.Blue, 0x2366CE),
               (Words.Cyan, 0x007C80), (Words.Green, 0x147A49), (Words.Orange, 0xBC5517), (Words.Red, 0xC72F48), (Words.Pink, 0xC13481)];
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
            option.Click += (_, _) => ChangeColor(paper, rgb);
            menu.Items.Add(option);
        }
        menu.IsOpen = true;
    }

    // When changing a highlight across differently coloured text, preserve
    // each run's source ink and recompute its display colour against the
    // new paper. One change block covers the whole selection.
    internal void ChangeColor(bool background, int? color)
    {
        if (!rich || ClosedOrBusy) return;
        Editor.Focus();
        void Paint(TextRange range, int? ink, int? paper)
        {
            if (background)
            {
                paper = color;
                range.ApplyPropertyValue(TextElement.BackgroundProperty,
                    paper is int rgb ? EditorColors.Paper(rgb) : Brushes.Transparent);
            }
            else ink = color;
            range.ApplyPropertyValue(TextElement.ForegroundProperty, EditorColors.Ink(ink, paper));
        }
        using (Editor.DeclareChangeBlock())
        {
            if (Editor.Selection.IsEmpty)
            {
                var ink = RichFlow.ColorOf(Current(TextElement.ForegroundProperty, Editor.Foreground), Editor.Foreground);
                var paper = RichFlow.ColorOf(Current(TextElement.BackgroundProperty, Editor.Background), Editor.Background);
                Paint(Editor.Selection, ink, paper);
            }
            else
            {
                var map = Layout;
                var (offset, length) = map.Selection(Editor);
                var spans = map.Value.Slice(offset, length).Pieces.Select(piece =>
                {
                    var range = map.Range(offset, piece.Text.Length);
                    offset += piece.Text.Length;
                    return (range, piece.Style);
                }).ToArray();
                foreach (var (range, style) in spans) Paint(range, style.Ink, style.Paper);
            }
        }
        UpdateTools();
    }

    private void ShowMore(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Extra);
        Option(menu, Words.FindReplace, () => OpenFind(true), "Ctrl+H");
        Option(menu, Words.InsertHistory, () => { Editor.Focus(); panel.Open(true); }, panel.ActiveKey);
        if (rich)
        {
            Option(menu, Words.ClearStyle, () =>
            {
                Editor.Focus();
                if (!Editor.Selection.IsEmpty) Editor.Selection.ClearAllProperties();
                UpdateTools();
            });
        }
        if (book == null && Mode.Visibility != Visibility.Visible)
            Option(menu, rich ? Words.UsePlain : Words.UseStyled, () => ChangeMode(sender, e));
        if (Commit.Visibility != Visibility.Visible) Option(menu, Words.Save, () => _ = Save(), "Ctrl+S");
        Option(menu, Words.ResetScale, () => ResetZoom(sender, e), "Ctrl+0");
        if (source != null) Option(menu, Words.SaveAsNew, () => _ = Save(true), "Ctrl+Shift+S");
        Option(menu, Words.NewText, () => panel.EditText(null, this));
        menu.Items.Add(new Separator());
        Option(menu, Words.CustomizeTools, Customize, "Ctrl+Shift+T");
        menu.IsOpen = true;
    }
}
