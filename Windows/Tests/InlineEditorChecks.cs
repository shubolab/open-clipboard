using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
        void VisiblePictures(TextEditorWindow window, string step)
        {
            Pump();
            window.Editor.UpdateLayout();
            var figures = new System.Collections.Generic.List<InlineUIContainer>();
            for (var p = window.Editor.Document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
                if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    p.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer figure) figures.Add(figure);
            static Image? View(InlineUIContainer f) => f.Child is Grid g ? g.Children.OfType<Image>().SingleOrDefault() : f.Child as Image;
            Check(figures.Count == window.Draft.Count && figures.All(f =>
                View(f) is { Source: BitmapSource, ActualWidth: > 8, ActualHeight: > 8, IsVisible: true }),
                step + " shows every image: " + string.Join(", ", figures.Select(f =>
                    View(f) is Image image ? image.ActualWidth + "×" + image.ActualHeight + " visible " + image.IsVisible +
                    " source " + image.Source?.GetType().Name : f.Child?.GetType().Name ?? "null")));
        }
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
        VisiblePictures(editor, "open");
        Theme.Apply("Dark");
        Pump();
        box.SelectAll();
        editor.ChangeColor(true, 0xAAEBD6);
        VisiblePictures(editor, "apply colour across two figures");
        Check(editor.Draft.Images.Select(p => p.Start).SequenceEqual(expected.Images.Select(p => p.Start)) &&
            editor.ContentValue.Pieces.Any(p => p.Style.Paper == 0xAAEBD6), "tint crosses images without shifting positions");
        box.Undo();
        Check(editor.Draft.SameAs(expected) && !editor.Dirty, "one undo restores all text and both original pictures");
        editor.Layout.Select(box, 0, 0);
        WaitFor(() => !editor.Modified.IsVisible, "dark editor becomes clean after undo");
        Snap("inline-editor-dark");
        Theme.Apply("Light");
        Pump();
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
        var paste = editor.Paste(false);
        WaitFor(() => paste.IsCompleted, "paste native PNG back into editor");
        Check(editor.Draft.Count == 2 && editor.Draft.Images[0].Start == first &&
            editor.Draft.Images[0].Png.SequenceEqual(images[0].Png) && editor.Draft.Images[1].Start == last,
            "native image insertion at original position: " + editor.Feedback.Text);
        box.Undo();
        Check(editor.Draft.Count == 1, "undo pasted picture");
        box.Undo();
        Check(editor.Draft.SameAs(expected) && !editor.Dirty, "undo cut restores exact original pictures");
        VisiblePictures(editor, "undo cut");
        editor.SetMode(false);
        Check(!editor.Rich && editor.Draft.Count == 0 && editor.ContentValue.Text == expected.Value.Text.Replace("\uFFFC", "") &&
            !editor.ContentValue.Styled, "plain conversion removes pictures and styles");
        box.Undo();
        Check(editor.Rich && editor.Draft.SameAs(expected) && !editor.Dirty, "one undo restores both images and styles");
        Snap("inline-editor-restored");
        VisiblePictures(editor, "undo plain");
        box.Redo();
        Check(!editor.Rich && editor.Draft.Count == 0 && !box.CanRedo, "redo removes attachments again");
        box.Undo();
        Check(editor.Rich && editor.Draft.SameAs(expected), "return to rich mode without loss");
        VisiblePictures(editor, "repeat undo after redo");
        box.SelectAll();
        copy = editor.Copy(false);
        WaitFor(() => copy.IsCompleted, "copy rich editor picture selection");
        var compose = panel.CreateTextEditor(null, StyledText.Plain("左[替换]右"), true);
        compose.ShowActivated = compose.ShowInTaskbar = false;
        compose.Left = compose.Top = -23000;
        compose.Show();
        Pump();
        compose.Layout.Select(compose.Editor, 2, 2);
        paste = compose.Paste(false);
        WaitFor(() => paste.IsCompleted, "insert mixed clipboard in second rich editor");
        Check(compose.Draft.Count == 2 && compose.Draft.Images[0].Start == first + 2 &&
            compose.Draft.Images[1].Start == last + 2 && compose.ContentValue.Text == "左[" + expected.Value.Text + "]右",
            "two images pasted in displayed order with original surroundings: " + compose.Feedback.Text);
        Check(compose.ContentValue.Pieces.Any(p => p.Style.Bold && p.Text == "傍晚") &&
            compose.ContentValue.Pieces.Any(p => p.Style.Italic && p.Text.Contains("第一缕")),
            "mixed insertion restores text styles");
        Check(compose.Layout.Selection(compose.Editor) == (2 + expected.Value.Text.Length, 0), "caret follows images");
        compose.Editor.Undo();
        Check(!compose.Dirty && compose.ContentValue.Text == "左[替换]右" && compose.Draft.Count == 0, "one undo for entire insertion");
        compose.Editor.Redo();
        Check(compose.Draft.Count == 2 && compose.Draft.Images[0].Png.SequenceEqual(images[0].Png), "redo exact original images");
        VisiblePictures(compose, "redo paste");
        compose.Editor.Undo();
        compose.Layout.Select(compose.Editor, 2, 2);
        paste = compose.Paste(true);
        WaitFor(() => paste.IsCompleted, "paste rich clipboard as plain");
        Check(compose.Draft.Count == 0 && !compose.ContentValue.Styled && compose.ContentValue.Text.Contains("[图片 640 × 373]"),
            "plain paste skips images and keeps the plain alternative");
        compose.Editor.Undo();
        string firstPicture = ImgTag(images[0].Png);
        string secondPicture = ImgTag(images[1].Png);
        var ends = StyledText.ReadInline(InlineEntry("A🌱B", firstPicture + "A🌱" + secondPicture +
            firstPicture + "B" + secondPicture)).Symbols();
        compose.Editor.SelectAll();
        compose.Insert(ends.Value, pictures: new InlinePreview(ends, default));
        string Outline(InlineDocument doc) => doc.Value.Text.Replace("\uFFFC", "[X]") + " / " +
            string.Join(",", doc.Images.Select(p => p.Start + ":" + p.Width)) + " " + doc.Value.Styled;
        Check(compose.Draft.SameAs(ends), "paste leading, adjacent and trailing pictures. Actual " + Outline(compose.Draft) +
            " expected " + Outline(ends));
        compose.Editor.Undo();
        Check(!compose.Dirty, "undo leading, adjacent and trailing pictures together");
        compose.Layout.Select(compose.Editor, 0, 1);
        var sixtyFour = Enumerable.Range(0, 64).Select(n => images[0].AtSymbol(n)).ToArray();
        var huge = new InlineDocument(StyledText.Plain(new string('\uFFFC', 64)), sixtyFour);
        Fails<InvalidDataException>(() => compose.Insert(huge.Value, pictures: new InlinePreview(huge, default)),
            "reject oversized insertion before touching text");
        Check(!compose.Dirty && compose.Editor.Selection.Text == "左", "selection survives oversized paste");
        var broken = new InlineDocument(StyledText.Plain("A"), [images[0].AtSymbol(0)]);
        Fails<InvalidDataException>(() => compose.Insert(broken.Value, pictures: new InlinePreview(broken, default)),
            "unmatched picture anchor rejected");
        Check(!compose.Dirty && compose.ContentValue.Text == "左[替换]右", "failed insertion rolls back without losing original");
        compose.Editor.SelectAll();
        byte[] tiny = AlphaSample();
        var line = new InlineDocument(StyledText.Plain(new string('\uFFFC', 64)),
            Enumerable.Range(0, 64).Select(i => new InlinePicture(i, 1, "", tiny, 3, 2)).ToArray());
        compose.Insert(line.Value, pictures: new InlinePreview(line, default));
        Check(compose.Draft.SameAs(line), "64 adjacent picture symbols preserve every entry");
        compose.Editor.Undo();
        Check(!compose.Dirty, "undo a whole line of pictures");
        var rows = panel.List.Items.Cast<Row>().Select(r => r.Clip).ToArray();
        var owner = new System.Windows.Interop.WindowInteropHelper(panel).Handle;
        SystemClipboard.WriteSelection(owner, history, rows.Select(c => c.Id).ToArray(), SystemClipboard.Sequence,
            false, true, () => false, default, richEditor: true);
        compose.Layout.Select(compose.Editor, 2, 2);
        paste = compose.Paste(false);
        WaitFor(() => paste.IsCompleted, "handoff two articles to an independent rich editor");
        Check(compose.Draft.Count == 4 && compose.ContentValue.Text.StartsWith("左[") &&
            compose.ContentValue.Text.EndsWith("]右") && compose.ContentValue.Text.Contains("湖畔手记") &&
            compose.ContentValue.Text.Contains("开始\uFFFC中间\uFFFC结束"), "insert both articles and all four images");
        compose.Editor.Undo();
        Check(!compose.Dirty && compose.ContentValue.Text == "左[替换]右", "one undo for a rich batch");
        compose.Close();
        Check(!compose.IsVisible, "no dirty state after undoing paste as plain text");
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
        VisiblePictures(editor, "redo replacement");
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
