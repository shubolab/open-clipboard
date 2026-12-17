using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenClipboard.UI;

public partial class TextEditorWindow
{
    private Visibility findBeforePalette, messageBeforePalette;
    private IInputElement? focusBeforePalette;
    private bool Customizing => Palette.Visibility == Visibility.Visible;

    private void InitializeToolbar()
    {
        Strip.Spring = Spring;
        Strip.Gap = FixedGap;
        Palette.Changed += ArrangeTools;
        Palette.Finished += _ => HidePalette();
        var menu = new ContextMenu();
        Option(menu, Words.CustomizeTools, Customize, "Ctrl+Shift+T");
        Toolbar.ContextMenu = Commit.ContextMenu = menu;
        ContextMenuService.SetShowOnDisabled(Commit, true);
    }

    private void ArrangeTools()
    {
        // Keep the real buttons, their bindings and their current state.
        // Only the palette has a list of lightweight, reorderable choices.
        Strip.Children.Clear();
        HeaderBar.Children.Remove(Commit);
        foreach (var item in Palette.Items)
        {
            var control = item.Tool switch
            {
                EditorTool.History => (FrameworkElement)HistoryTools,
                EditorTool.Font => FontTools, EditorTool.Mode => Mode,
                EditorTool.Styles => StyleTools, EditorTool.Color => ColorTools,
                EditorTool.Gap => FixedGap, EditorTool.Spring => Spring,
                EditorTool.Find => FindButton, _ => Commit
            };
            bool richOnly = item.Tool is EditorTool.Styles or EditorTool.Color;
            control.Visibility = item.Shown && (!richOnly || rich) ? Visibility.Visible : Visibility.Collapsed;
            if (book != null && item.Tool == EditorTool.Mode) control.Visibility = Visibility.Collapsed;
            if (item.Tool == EditorTool.Save)
            {
                Commit.IsHitTestVisible = !Customizing;
                Commit.Focusable = !Customizing;
                Commit.Height = item.InTitle ? 34 : 30;
                Commit.Margin = item.InTitle ? new Thickness(8, 0, 14, 0) : new Thickness(0);
                if (item.InTitle)
                {
                    HeaderBar.Children.Insert(1, Commit);
                    continue;
                }
            }
            Strip.Children.Add(control);
        }
        if (Customizing) CustomHint.Text = Commit.Visibility == Visibility.Visible ? Words.ArrangeTools : Words.ToolSaveHint;
    }

    internal void Customize()
    {
        if (ClosedOrBusy || Customizing) return;
        focusBeforePalette = FocusManager.GetFocusedElement(this);
        findBeforePalette = FindBar.Visibility;
        messageBeforePalette = Message.Visibility;
        FindBar.Visibility = Message.Visibility = Visibility.Collapsed;
        EditorHost.Visibility = Visibility.Hidden;
        Sections.Visibility = Visibility.Collapsed;
        StatusBar.Visibility = Visibility.Collapsed;
        CustomHint.Visibility = Palette.Visibility = Visibility.Visible;
        Toolbar.IsHitTestVisible = false;
        ArrangeTools();
        Palette.Begin();
    }

    private void HidePalette()
    {
        CustomHint.Visibility = Palette.Visibility = Visibility.Collapsed;
        FindBar.Visibility = findBeforePalette;
        Message.Visibility = messageBeforePalette;
        StatusBar.Visibility = EditorHost.Visibility = Visibility.Visible;
        if (book != null) Sections.Visibility = Visibility.Visible;
        Toolbar.IsHitTestVisible = true;
        ArrangeTools();
        if (focusBeforePalette is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
        else Editor.Focus();
        focusBeforePalette = null;
    }
}
