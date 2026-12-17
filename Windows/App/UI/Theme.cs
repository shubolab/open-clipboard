using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace OpenClipboard.UI;

internal static class Theme
{
    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("Surface", "#F5F6FB", "#181923"), ("Card", "#FFFFFF", "#232530"),
        ("Ink", "#202236", "#F3F4FD"), ("Secondary", "#5C6279", "#C0C4D9"),
        ("Muted", "#737990", "#A6ACC4"), ("Line", "#E5E7F0", "#343643"),
        ("Edge", "#D6D9E8", "#45485A"), ("Accent", "#554BD9", "#AFA7FF"),
        ("AccentSoft", "#E8E7FE", "#383459"), ("Action", "#6056E5", "#675BE7"),
        ("Selection", "#F2F1FF", "#34314D"), ("Focus", "#7A70F0", "#A79EFF"),
        ("Mouse", "#EAEAF5", "#343645"), ("Overlay", "#F1F2FA", "#2C2E3D"),
        ("Success", "#13AB7C", "#4DDBAB"), ("Amber", "#E99A2D", "#F3B859"),
        ("WarningText", "#8F4A08", "#F3B859"),
        ("Danger", "#C2394F", "#FF97A5"), ("DangerBg", "#FFECEF", "#522E3C"),
        ("Header", "#ECEBFE", "#292742"), ("Highlight", "#FFE8A0", "#85641C"),
        ("HighlightInk", "#54360A", "#FFF9EA"), ("MatchTint", "#4AFFBD21", "#22FFCD67"),
        ("TextIcon", "#635AE2", "#B6AFFF"), ("TextTile", "#EEECFF", "#403A64"),
        ("LinkIcon", "#087887", "#66DED3"), ("LinkTile", "#E1F6F5", "#20464C"),
        ("FilesIcon", "#C68019", "#FED481"), ("FilesTile", "#FFF2DA", "#524129"),
        ("PdfIcon", "#BA414C", "#FFA9AE"), ("PdfTile", "#FFE9EA", "#55343E"),
        ("ImageIcon", "#3074D7", "#88C1FF"), ("ImageTile", "#E7F1FF", "#283E60")
    ];

    public static void Apply(string name)
    {
        bool dark = name == "Dark" || (name == "System" && IsDark());
        var resources = Application.Current.Resources;
        foreach (var color in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? color.Dark : color.Light));
            brush.Freeze();
            resources[color.Key] = brush;
        }
        var wash = new LinearGradientBrush(((SolidColorBrush)resources["Header"]).Color, ((SolidColorBrush)resources["Surface"]).Color, 90);
        wash.Freeze();
        resources["Wash"] = wash;
        PreviewColors.Configure();
    }

    private static bool IsDark()
    {
        try
        {
            return (int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) == 0;
        }
        catch (Exception) { return false; }
    }
}
