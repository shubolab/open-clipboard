using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckInlineEditor(MainWindow panel, History history, Row row, bool screenshots)
    {
        var original = StyledText.ReadInline(history.Get(row.Clip.Id));
        var images = original.Images;
        var expected = original.Symbols();
        var pictureView = new InlinePreview(original, default);
        var editor = panel.CreateTextEditor(row.Clip, original.Value, pictures: pictureView);
        editor.ShowActivated = editor.ShowInTaskbar = false;
        editor.Left = editor.Top = -24000;
        editor.Height = 700;
        editor.Show();
        var box = editor.Editor;
        Pump();
        Check(editor.Rich && !editor.Dirty && editor.Draft.SameAs(expected), "open rich editor with both pictures");
        void Snap(string name)
        {
            Pump();
            if (!screenshots) return;
            var surface = editor.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        Snap("inline-editor");
        int first = expected.Images[0].Start;
        int last = expected.Images[1].Start;
        editor.Layout.Select(box, first, 1);
        Check(editor.Layout.Selection(box) == (first, 1), "one editor object occupies one logical position");
        var copy = editor.Copy(false);
        WaitFor(() => copy.IsCompleted, "copy embedded picture from editor");
        Check(SystemClipboard.Read(SystemClipboard.Sequence, new(), IntPtr.Zero).Entries.Single().Image!.SequenceEqual(images[0].Png),
            "editor picture is full-size on clipboard");
        var cut = editor.Copy(true);
        WaitFor(() => cut.IsCompleted, "cut embedded picture");
        Check(editor.Draft.Count == 1 && editor.Draft.Images[0].Start == last - 1 && editor.Dirty,
            "cut first picture and retain second offset");
        box.Undo();
        Check(editor.Draft.SameAs(expected) && !editor.Dirty, "undo cut restores exact original pictures");
        editor.SetMode(false);
        Check(!editor.Rich && editor.Draft.Count == 0 && editor.ContentValue.Text == expected.Value.Text.Replace("\uFFFC", "") &&
            !editor.ContentValue.Styled, "plain conversion removes pictures and styles");
        box.Undo();
        Check(editor.Rich && editor.Draft.SameAs(expected) && !editor.Dirty, "one undo restores both images and styles");
        box.Redo();
        Check(!editor.Rich && editor.Draft.Count == 0 && !box.CanRedo, "redo removes attachments again");
        box.Undo();
        Check(editor.Rich && editor.Draft.SameAs(expected), "return to rich mode without loss");
        int title = expected.Value.Text.IndexOf("傍晚", StringComparison.Ordinal);
        editor.Layout.Select(box, title, 2);
        Check(box.Selection.Text == "傍晚", "find a styled caption after an attachment");
        editor.Insert(StyledText.Plain("傍晚时分"));
        Check(editor.Draft.Count == 2 && editor.Draft.Images[1].Start == last + 2 &&
            editor.Draft.Images[0].Start == first, "edit between images updates offsets");
        box.Undo();
        Check(!editor.Dirty && editor.Draft.SameAs(expected), "undo edit between images");
        editor.OpenFind(true);
        editor.Query.Text = "。";
        editor.Replacement.Text = "！🌿";
        editor.Replace(true);
        Check(editor.ContentValue.Text == expected.Value.Text.Replace("。", "！🌿") &&
            editor.Draft.Count == 2 && editor.Draft.Images[0].Start == first + 2 && editor.Draft.Images[1].Start == last + 4,
            "replace all changes variable-length text on both sides of both images");
        Check(editor.ContentValue.Pieces.Any(p => p.Style.Italic && p.Text.Contains("第一缕")) &&
            editor.ContentValue.Pieces.Any(p => p.Style.Bold && p.Text == "傍晚"), "replace around images preserves supported formatting");
        var replaced = editor.Draft;
        box.Undo();
        Check(editor.Draft.SameAs(expected) && !editor.Dirty, "one undo for all replacements around images");
        box.Redo();
        Check(editor.Draft.SameAs(replaced) && editor.Dirty, "redo restores replacements with attachments");
        editor.Query.Text = "\uFFFC";
        editor.Replacement.Text = "cannot delete";
        editor.Replace(true);
        Check(editor.Draft.SameAs(replaced) && !editor.ReplaceMany.IsEnabled, "search cannot accidentally replace picture symbols");
        var save = editor.Save();
        WaitFor(() => save.IsCompleted && !editor.Saving, "saving a draft with attachments");
        Check(save.Result && !editor.IsVisible, "edited image document saved: " + editor.Feedback.Text);
        var stored = history.Get(row.Clip.Id);
        Check(stored.Item.Text == row.Clip.Text.Replace("。", "！🌿") && StyledText.ReadInline(stored).Symbols().SameAs(replaced),
            "reopen saved text, captions, formatting and PNGs");
    }
}
