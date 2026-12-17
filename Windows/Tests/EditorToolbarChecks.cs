using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckToolBounds(TextEditorWindow editor)
    {
        editor.UpdateLayout();
        var positions = new List<Rect>();
        foreach (FrameworkElement tool in editor.Strip.Children)
        {
            if (!tool.IsVisible || tool == editor.Spring) continue;
            var bounds = new Rect(tool.TranslatePoint(new Point(), editor.Strip), tool.RenderSize);
            Check(bounds.Left >= -1 && bounds.Right <= editor.Strip.ActualWidth + 1 &&
                bounds.Top >= -1 && bounds.Bottom <= editor.Strip.ActualHeight + 1 &&
                (tool == editor.FixedGap || bounds.Height >= 28) && bounds.Width >= 15 &&
                positions.All(r => Rect.Intersect(r, bounds) is var hit &&
                    (hit.IsEmpty || hit.Width <= 1 || hit.Height <= 1)), "toolbar group fits without overlap " + tool.Name);
            positions.Add(bounds);
        }
    }

    private static void CheckEditorToolbar(Func<Clip?, StyledText, bool, TextEditorWindow> show,
        Action<TextEditorWindow, string> render)
    {
        var content = StyledText.Plain("沿着湖岸散步，带上一本书。");
        var a = show(null, content, true);
        var b = show(null, content, true);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        a.Layout.Select(a.Editor, 2, 2);
        a.Toggle("bold");
        a.Editor.Undo();
        a.Layout.Select(a.Editor, 2, 2);
        a.OpenFind(true);
        var menu = (MenuItem)a.Toolbar.ContextMenu.Items[0];
        Check(Equals(menu.Header, Words.CustomizeTools) && menu.InputGestureText == "Ctrl+Shift+T" &&
            a.Commit.ContextMenu == a.Toolbar.ContextMenu, "customization from title save button and toolbar");
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
        var palette = a.Palette;
        int Index(EditorTool key) => palette.Items.ToList().FindIndex(t => t.Tool == key);
        void Switch(EditorTool key)
        {
            int index = Index(key);
            var row = (ListBoxItem)palette.Order.ItemContainerGenerator.ContainerFromIndex(index);
            CheckBox? VisibleBox(DependencyObject parent)
            {
                if (parent is CheckBox box && box.Name != "DockSave" && box.IsVisible) return box;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    if (VisibleBox(VisualTreeHelper.GetChild(parent, i)) is CheckBox child) return child;
                return null;
            }
            var tick = VisibleBox(row) ?? throw new InvalidOperationException("missing palette checkbox " + key);
            tick.SetCurrentValue(CheckBox.IsCheckedProperty, tick.IsChecked != true);
            tick.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Pump();
        }
        Check(palette.IsVisible && !a.CanInsert && !a.FindBar.IsVisible && palette.Items.Count == 9,
            "toolbar panel guards the hidden draft and find bar");
        Check(!a.FixedGap.IsVisible && a.Spring.IsVisible && a.Commit.Parent == a.HeaderBar,
            "default toolbar has flexible space and title save button");
        palette.Move(Index(EditorTool.Save), 1);
        Switch(EditorTool.Gap);
        Switch(EditorTool.Color);
        Check(a.Commit.Parent == a.Strip && a.Strip.Children[1] == a.Commit && a.FixedGap.IsVisible &&
            !a.ColorTools.IsVisible && b.Commit.Parent == b.HeaderBar && b.ColorTools.IsVisible,
            "live toolbar changes confined to one window");
        render(a, "editor-toolbar");
        Click(palette.Cancel);
        Pump();
        Check(a.Commit.Parent == a.HeaderBar && a.ColorTools.IsVisible && !a.FixedGap.IsVisible &&
            a.Editor.Selection.Text == "湖岸" && a.Query.Text == "湖岸" && a.FindBar.IsVisible &&
            !a.Dirty && a.Editor.CanRedo && !a.Editor.CanUndo, "cancel restores controls, find state, selection and redo");
        a.Customize();
        Pump();
        Switch(EditorTool.Save);
        Switch(EditorTool.Mode);
        Switch(EditorTool.Find);
        Switch(EditorTool.Spring);
        palette.Move(Index(EditorTool.Font), 0);
        Click(palette.Done);
        Pump();
        Check(!a.Commit.IsVisible && !a.Mode.IsVisible && !a.FindButton.IsVisible &&
            !a.Spring.IsVisible && a.FontTools.IsVisible && a.Extra.IsVisible &&
            a.Strip.Children[0] == a.FontTools, "apply order and hide save, format, find, spring");
        var c = show(null, content, false);
        Check(c.Commit.IsVisible && c.Commit.Parent == c.HeaderBar && c.Mode.IsVisible &&
            c.PlainTools.IsVisible && !c.ColorTools.IsVisible, "new editor starts fresh");
        c.Close();
        a.Customize();
        Pump();
        Check(!a.Commit.IsVisible && a.CustomHint.Text.Contains("Ctrl + S"), "hidden save shortcut remains advertised");
        Click(palette.Reset);
        Switch(EditorTool.Gap);
        palette.Move(Index(EditorTool.Save), Index(EditorTool.Find));
        a.Width = a.MinWidth;
        a.Height = a.MinHeight;
        Pump();
        CheckToolBounds(a);
        Theme.Apply("Dark");
        render(a, "editor-toolbar-small");
        Check(palette.Order.ActualHeight > 50 && palette.Done.IsVisible && palette.Reset.IsVisible &&
            palette.Order.ActualWidth >= 360, "minimum palette keeps header, scrollable commands and footer");
        Click(palette.Done);
        a.Width = 714;
        a.Height = 558;
        a.Customize();
        Pump();
        Switch(EditorTool.Styles);
        render(a, "editor-toolbar-dark");
        Click(palette.Reset);
        Click(palette.Done);
        Pump();
        Check(a.Commit.Parent == a.HeaderBar && a.Commit.IsVisible && a.Mode.IsVisible && a.StyleTools.IsVisible &&
            a.FindButton.IsVisible && a.Spring.IsVisible && !a.FixedGap.IsVisible &&
            !a.Dirty && a.ContentValue.SameAs(content), "reset reuses live tools without draft changes");
        a.Editor.Redo();
        Check(a.ContentValue.Pieces.Any(p => p.Style.Bold && p.Text == "湖岸"), "redo remains valid after rearranging");
        a.Editor.Undo();
        a.Close();
        b.Close();
        Theme.Apply("Light");
    }
}
