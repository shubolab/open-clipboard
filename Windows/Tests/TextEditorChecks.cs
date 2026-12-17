using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTextEditor(MainWindow panel, History history, bool screenshots)
    {
        TextEditorWindow Show(Clip? clip, StyledText value, bool rich = false)
        {
            var view = panel.CreateTextEditor(clip, value, rich);
            view.Left = view.Top = -24000;
            view.ShowActivated = view.ShowInTaskbar = false;
            view.Show();
            Pump();
            return view;
        }

        void Render(TextEditorWindow view, string name)
        {
            Pump();
            if (!screenshots) return;
            var surface = view.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var initial = StyledText.Plain("草稿\r\n\r\n第一行 🌿\r\n第二行");
        var view = Show(null, initial);
        Check(view.PlainTools.IsVisible && !view.Tools.IsVisible && !view.Dirty, "independent editor starts plain");
        view.ChangeSize(2);
        Check(!view.Dirty && !view.ContentValue.Styled && view.ContentValue.Text == initial.Text, "plain display size never changes content");
        Click(view.Mode);
        Check(view.Rich && view.Tools.IsVisible, "switch to formatting");
        view.Layout.Select(view.Editor, 0, 2);
        view.Toggle("bold");
        view.Toggle("italic");
        view.Toggle("under");
        view.Toggle("strike");
        view.ChangeSize(2);
        view.Apply(TextElement.ForegroundProperty, RichFlow.BrushFor(0x563ACA));
        var first = view.ContentValue.Pieces.First();
        Check(first.Text == "草稿" && first.Style.Bold && first.Style.Italic && first.Style.Underline && first.Style.Strike &&
            first.Style.Ink == 0x563ACA && first.Style.HalfPoints == 28, "independent selection format and 14pt size");
        var before = view.ContentValue;
        view.SetMode(false);
        Check(!view.Rich && !view.ContentValue.Styled && view.ContentValue.Text == initial.Text, "convert without losing text");
        view.Editor.Undo();
        Check(view.Rich && view.ContentValue.SameAs(before), "undo restores rich editing after conversion");
        view.Editor.Redo();
        Check(!view.Rich && !view.ContentValue.Styled && !view.Editor.CanRedo, "redo restores plain toolbar as well as the text");
        view.Editor.Undo();
        view.Editor.Undo();
        Check(view.Rich && !view.ContentValue.SameAs(before), "another undo removes just the last rich style");
        view.Editor.Redo();
        Check(view.Rich && view.ContentValue.SameAs(before), "redoing an ordinary style retains the rich toolbar");
        view.Layout.Select(view.Editor, 0, 2);
        view.OpenFind(true);
        Check(view.Query.Text == "草稿" && view.ReplaceBar.IsVisible, "selected rich find term");
        view.Replacement.Text = "标题";
        view.Replace(false);
        Check(view.ContentValue.Pieces.First().Text == "标题" && view.ContentValue.Pieces.First().Style.Bold, "selection replace retains style");
        view.Query.Text = "行";
        view.Replacement.Text = "段";
        view.Replace(true);
        Check(view.ContentValue.Text == "标题\r\n\r\n第一段 🌿\r\n第二段" && view.ContentValue.Pieces.First().Style.Italic,
            "styled replace all retains blank lines and literal order");
        view.Editor.Undo();
        Check(view.ContentValue.Text.Contains("第一行") && view.ContentValue.Text.StartsWith("标题"), "one undo for all replacements");
        view.Editor.Redo();
        Check(view.ContentValue.Text.Contains("第一段"), "redo all replacements");
        var pending = view.RequestClose();
        Check(!pending.IsCompleted && view.Prompt.IsVisible && !view.Workspace.IsEnabled, "unsaved prompt blocks editing");
        Click(view.Stay);
        Check(pending.IsCompleted && !pending.Result && view.IsVisible && view.Workspace.IsEnabled, "cancel aborts exit");
        pending = view.RequestClose();
        Click(view.Discard);
        Check(pending.IsCompleted && pending.Result && !view.IsVisible, "explicit discard proceeds");

        CheckEditorColors(Show, Render);
        CheckEditorToolbar(Show, Render);

        var example = history.Get(history.Items.Single(c => c.HasFormatting).Id);
        var value = StyledText.Read(example);
        var editor = Show(example.Item, value);
        Check(editor.Rich && !editor.Dirty && editor.ContentValue.SameAs(value), "edit existing rich item");
        editor.Layout.Select(editor.Editor, 0, 4);
        Render(editor, "editor");
        editor.Width = 462;
        Render(editor, "editor-small");
        editor.Width = 714;
        var open = Show(null, StyledText.Plain("before[replace]after"), true);
        open.Layout.Select(open.Editor, 7, 7);
        open.Insert(value);
        Check(open.ContentValue.Text == "before[" + value.Text + "]after" &&
            open.ContentValue.Pieces.Single(p => p.Style.Bold).Text == "旅行清单", "insert rich history at selected text");
        open.Editor.Undo();
        Check(open.ContentValue.Text == "before[replace]after", "one undo for rich insertion");
        open.Close();
        Check(!open.IsVisible && editor.IsVisible, "restored draft closes without prompt and other editor survives");
        editor.Layout.Select(editor.Editor, 0, 4);
        editor.Insert(StyledText.Plain("出发准备"));
        var changed = panel.ModifyLibrary(store => store.Edit(example.Item.Id, "a conflicting edit"));
        WaitFor(() => changed.IsCompleted && changed.Result.Id == example.Item.Id, "other content changed");
        var save = editor.Save();
        WaitFor(() => save.IsCompleted && !save.Result && editor.Message.IsVisible && editor.SaveCopy.IsVisible,
            "reject stale change and offer to save as a new record");
        Check(editor.ContentValue.Text.StartsWith("出发准备") && editor.Workspace.IsEnabled && !editor.Saving, "failed save preserves draft");
        save = editor.Save(true);
        var exit = editor.RequestClose();
        WaitFor(() => save.IsCompleted && save.Result && exit.IsCompleted && exit.Result && !editor.IsVisible,
            "exit waits for independent save");
        Check(history.Items.Any(c => c.Text.StartsWith("出发准备") && c.HasFormatting) &&
            history.Get(example.Item.Id).Item.Text == "a conflicting edit", "save as new never clobbers old entry");

        var reset = panel.ModifyLibrary(store =>
        {
            store.Delete(store.Items.Single(c => c.Text.StartsWith("出发准备")).Id);
            return store.EditText(example.Item.Id, changed.Result.Digest, value);
        });
        WaitFor(() => reset.IsCompleted && reset.Result.Digest == example.Item.Digest, "editor restores original fixture");
        Theme.Apply("Dark");
        var second = Show(null, value, true);
        second.Layout.Select(second.Editor, 0, 4);
        second.OpenFind(true);
        second.Replacement.Text = "出发清单";
        Render(second, "editor-dark");
        second.Close();
        Theme.Apply("Light");
    }
}
