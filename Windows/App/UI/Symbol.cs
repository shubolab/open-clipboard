using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

// Draw at 24 units so the toolbar and the clip cards share the same strokes
// on Windows 10 and 11, without relying on optional symbol fonts.
public sealed class Symbol : Control
{
    private static readonly Dictionary<string, Geometry> Icons = new()
    {
        ["Grip"] = Icon("M8 5 H8.1 M16 5 H16.1 M8 12 H8.1 M16 12 H16.1 M8 19 H8.1 M16 19 H16.1"),
        ["Inspect"] = Icon("M8 5 H6 Q4 5 4 7 V19 Q4 21 6 21 H12 M16 5 H18 Q20 5 20 7 V10 M9 3 H15 Q16 3 16 4 V6 H8 V4 Q8 3 9 3 M8 10 H13 M19 16 A4 4 0 1 0 11 16 A4 4 0 1 0 19 16 M18 19 L21 22"),
        ["Refresh"] = Icon("M20 4 V10 H14 M4 20 V14 H10 M20 10 A8.2 8.2 0 0 0 5.1 7 M4 14 A8.2 8.2 0 0 0 18.9 17"),
        ["Search"] = Icon("M17 10 A7 7 0 1 1 3 10 A7 7 0 1 1 17 10 M15 15 L21 21"),
        ["Locate"] = Icon("M9 4 H6 Q4 4 4 6 V9 M15 4 H18 Q20 4 20 6 V9 M20 15 V18 Q20 20 18 20 H15 M9 20 H6 Q4 20 4 18 V15 M15 12 A3 3 0 1 1 9 12 A3 3 0 1 1 15 12"),
        ["Database"] = Icon("M3 6 C3 1.5 21 1.5 21 6 C21 10.5 3 10.5 3 6 V18 C3 22.5 21 22.5 21 18 V6 M3 12 C3 16.5 21 16.5 21 12"),
        ["Minimize"] = Icon("M4 12 H20"),
        ["Maximize"] = Icon("M5 4 H19 Q20 4 20 5 V19 Q20 20 19 20 H5 Q4 20 4 19 V5 Q4 4 5 4 Z"),
        ["Restore"] = Icon("M8 8 V4 Q8 3 9 3 H20 Q21 3 21 4 V15 Q21 16 20 16 H16 M4 8 H15 Q16 8 16 9 V20 Q16 21 15 21 H4 Q3 21 3 20 V9 Q3 8 4 8 Z"),
        ["Expand"] = Icon("M3 10 V5 Q3 3 5 3 H10 M14 3 H19 Q21 3 21 5 V10 M21 14 V19 Q21 21 19 21 H14 M10 21 H5 Q3 21 3 19 V14"),
        ["Detach"] = Icon("M10 4 H5 Q3 4 3 6 V19 Q3 21 5 21 H18 Q20 21 20 19 V14 M14 3 H21 V10 M21 3 L10 14"),
        ["Collapse"] = Icon("M9 3 V9 H3 M15 3 V9 H21 M21 15 H15 V21 M3 15 H9 V21"),
        ["Sidebar"] = Icon("M5 4 H19 Q22 4 22 7 V17 Q22 20 19 20 H5 Q2 20 2 17 V7 Q2 4 5 4 Z M9 4 V20"),
        ["Clock"] = Icon("M22 12 A10 10 0 1 0 2 12 A10 10 0 1 0 22 12 M12 6 V12 L16 14"),
        ["Calendar"] = Icon("M5 5 H19 Q21 5 21 7 V19 Q21 21 19 21 H5 Q3 21 3 19 V7 Q3 5 5 5 Z M7 3 V7 M17 3 V7 M3 10 H21 M7 15 H10"),
        ["Close"] = Icon("M5 5 L19 19 M19 5 L5 19"),
        ["Add"] = Icon("M12 4 V20 M4 12 H20"),
        ["Share"] = Icon("M4 9 V18 Q4 21 7 21 H17 Q20 21 20 18 V9 M12 15 V3 M7 8 L12 3 L17 8"),
        ["Save"] = Icon("M12 3 V16 M6 10 L12 16 L18 10 M4 15 V19 Q4 21 6 21 H18 Q20 21 20 19 V15"),
        ["Smart"] = Icon("M4 4 H20 L14 12 V18 L10 21 V12 Z"),
        ["Back"] = Icon("M11 5 L4 12 L11 19 M4 12 H21"),
        ["Down"] = Icon("M5 9 L12 16 L19 9"),
        ["Right"] = Icon("M9 5 L16 12 L9 19"),
        ["Left"] = Icon("M15 5 L8 12 L15 19"),
        ["First"] = Icon("M18 5 L11 12 L18 19 M5 5 V19"),
        ["Last"] = Icon("M6 5 L13 12 L6 19 M19 5 V19"),
        ["Up"] = Icon("M5 15 L12 8 L19 15"),
        ["Pin"] = Icon("M12 3 L21 12 M13.5 4.5 L8.5 10 L4 11 L13 20 L14 15.5 L19.5 10.5 M8.5 15.5 L3 21"),
        ["WindowPin"] = Icon("M6 3 H18 M8 3 L7.5 11 L5 13 V15 H19 V13 L16.5 11 L16 3 M12 15 V21"),
        ["PinOn"] = Icon("M6 3 H18 M8 3 H16 L16.5 11 L19 13 V15 H5 V13 L7.5 11 Z M12 15 V21"),
        ["Settings"] = Icon("M10 2 H14 L15 4.6 L17 5.7 L19.8 5.3 L21.8 8.7 L20 11 V13 L21.8 15.3 L19.8 18.7 L17 18.3 L15 19.4 L14 22 H10 L9 19.4 L7 18.3 L4.2 18.7 L2.2 15.3 L4 13 V11 L2.2 8.7 L4.2 5.3 L7 5.7 L9 4.6 Z M15.5 12 A3.5 3.5 0 1 0 8.5 12 A3.5 3.5 0 1 0 15.5 12 Z"),
        ["Text"] = Icon("M4 5 V3.8 H20 V5 M12 4 V20 M8 20 H16"),
        ["Link"] = Icon("M9.5 14.5 L14.5 9.5 M11.5 6.5 L14 4 A4.25 4.25 0 0 1 20 10 L16 14 A4.25 4.25 0 0 1 11.5 15 M12.5 17.5 L10 20 A4.25 4.25 0 0 1 4 14 L8 10 A4.25 4.25 0 0 1 12.5 9"),
        ["Image"] = Icon("M6 3 H18 Q21 3 21 6 V18 Q21 21 18 21 H6 Q3 21 3 18 V6 Q3 3 6 3 Z M3 17 L8 12 L12 16 L16 12 L21 17 M16 8 A1.5 1.5 0 1 1 13 8 A1.5 1.5 0 1 1 16 8"),
        ["Files"] = Icon("M5 7 V5 Q5 3 7 3 H11 L13 6 H19 Q21 6 21 8 V18 Q21 20 19 20 H5 Q3 20 3 18 V9 Q3 7 5 7 H11"),
        ["Pdf"] = Icon("M13 2.5 H6 Q4 2.5 4 4.5 V19.5 Q4 21.5 6 21.5 H18 Q20 21.5 20 19.5 V9 L13 2.5 V8 Q13 9 14 9 H20 M8 13 H16 M8 17 H13"),
        ["Color"] = Icon("M12 2 Q4 11 4 14 A8 8 0 0 0 20 14 Q20 11 12 2 Z"),
        ["Copy"] = Icon("M9 8 H18 Q21 8 21 11 V18 Q21 21 18 21 H11 Q8 21 8 18 V11 Q8 8 11 8 Z M15 5 Q15 3 13 3 H6 Q3 3 3 6 V13 Q3 15 5 15"),
        ["Edit"] = Icon("M4 16 L16 4 Q17.5 2.5 19 4 L20 5 Q21.5 6.5 20 8 L8 20 L3 21 Z M14 6 L18 10"),
        ["Undo"] = Icon("M9 4 L3 10 L9 16 M4 10 H14 A7 7 0 0 1 21 17 V19"),
        ["Redo"] = Icon("M15 4 L21 10 L15 16 M20 10 H10 A7 7 0 0 0 3 17 V19"),
        ["Arrow"] = Icon("M4 20 L20 4 M10 4 H20 V14"),
        ["Ellipse"] = Icon("M22 12 A10 8 0 1 1 2 12 A10 8 0 1 1 22 12"),
        ["Frame"] = Icon("M4 5 H20 Q22 5 22 7 V17 Q22 19 20 19 H4 Q2 19 2 17 V7 Q2 5 4 5 Z"),
        ["Cover"] = Icon("M3 6 H21 V18 H3 Z M7 6 L3 12 M13 6 L5 18 M19 6 L11 18 M21 12 L17 18"),
        ["Rotate"] = Icon("M20 3 V9 H14 M20 9 A8.5 8.5 0 1 0 19.5 17"),
        ["Crop"] = Icon("M6 2 V16 Q6 18 8 18 H22 M2 6 H16 Q18 6 18 8 V22"),
        ["Trash"] = Icon("M3 6 H21 M9 6 V3 H15 V6 M5 6 L6 19 Q6 21 8 21 H16 Q18 21 18 19 L19 6 M10 10 V17 M14 10 V17"),
        ["Return"] = Icon("M20 5 V14 H4 L9 9 M4 14 L9 19"),
        ["Check"] = Icon("M4 12 L9.5 17.5 L20 6.5"),
        ["More"] = Icon("M5 12 H5.1 M12 12 H12.1 M19 12 H19.1"),
        ["Rich"] = Icon("M3 4 H8 V9 H3 Z M12 5 H21 M12 8 H18 M3 15 H8 V20 H3 Z M12 16 H21 M12 19 H18"),
        ["Compact"] = Icon("M3 5 H21 M3 12 H21 M3 19 H21"),
        ["Grid"] = Icon("M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z"),
        ["Exit"] = Icon("M12 3 V12 M6 6 A9 9 0 1 0 18 6"),
        ["Shield"] = Icon("M12 2 L20 5 V11 Q20 18 12 22 Q4 18 4 11 V5 Z M8 12 L11 15 L16 9"),
        ["Preview"] = Icon("M2 12 Q12 -3 22 12 Q12 27 2 12 Z M15.5 12 A3.5 3.5 0 1 0 8.5 12 A3.5 3.5 0 1 0 15.5 12"),
        ["Sun"] = Icon("M17 12 A5 5 0 1 1 7 12 A5 5 0 1 1 17 12 M12 2 V4 M12 20 V22 M2 12 H4 M20 12 H22 M5 5 L6.5 6.5 M17.5 17.5 L19 19 M5 19 L6.5 17.5 M17.5 6.5 L19 5"),
        ["Help"] = Icon("M22 12 A10 10 0 1 0 2 12 A10 10 0 1 0 22 12 M9 9 A3 3 0 1 1 13 11.8 Q12 12 12 14 M12 17 V17.2"),
        ["Pause"] = Icon("M8 5 V19 M16 5 V19"),
        ["Muted"] = Icon("M3 9 H7 L12 5 V19 L7 15 H3 Z M16 9 L22 15 M22 9 L16 15"),
        ["Sound"] = Icon("M3 9 H7 L12 5 V19 L7 15 H3 Z M16 9 Q19 12 16 15 M19 6 Q25 12 19 18"),
        ["Play"] = Icon("M6 4 V20 L20 12 Z")
    };

    private static Geometry Icon(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(Symbol), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public Symbol()
    {
        Width = Height = 18;
        Focusable = false;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext context)
    {
        if (Kind == null || !Icons.TryGetValue(Kind, out var shape)) return;
        var pen = new Pen(Foreground, Kind is "More" or "Grip" ? 3.5 : 1.85)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        context.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
        context.DrawGeometry(Kind == "PinOn" ? Foreground : null, pen, shape);
        context.Pop();
    }
}
