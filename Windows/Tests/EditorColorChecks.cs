using System;
using System.Linq;
using System.Windows.Documents;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckEditorColors(Func<Clip?, StyledText, bool, TextEditorWindow> show,
        Action<TextEditorWindow, string> render)
    {
        var builder = new StyledText.Builder();
        builder.Add("湖畔来信", new LetterStyle { Ink = 0x1D2230, Paper = 0xFFFFFF, Bold = true, HalfPoints = 36 });
        builder.Add("\r\n");
        builder.Add("春日散步时，", new LetterStyle { Ink = 0x141619, Paper = 0xFBFBFB });
        builder.Add("记下沿途的颜色", new LetterStyle { Ink = 0x194B62, Paper = 0xFFE698, Italic = true });
        builder.Add("。");
        StyledText source = builder.Build();
        var draft = show(null, source, true);
        Run Title() => ((Paragraph)draft.Editor.Document.Blocks.FirstBlock).Inlines.OfType<Run>().First();
        static Color Display(Brush brush) => brush is GradientBrush gradient
            ? gradient.GradientStops.Single().Color : ((SolidColorBrush)brush).Color;
        Color Ink() => Display(Title().Foreground);
        Color Paper() => Display(Title().Background);
        bool Exact() => source.SameAs(new RichFlow.Layout(draft.Editor).Value) && !draft.Dirty;
        var document = draft.Editor.Document;
        Check(Exact() && Ink() == RichFlow.From(0x1D2230) && Paper() == Colors.White,
            "light editor starts with literal page colours");
        draft.Layout.Select(draft.Editor, 0, 4);
        draft.Toggle("bold");
        draft.Editor.Undo();
        draft.Layout.Select(draft.Editor, 0, 4);
        int revision = draft.Revision;
        Theme.Apply("Dark");
        Pump();
        Check(Exact() && Ink() == RichFlow.From(0xF3F4FD) && Paper().A == 0,
            "dark browser body text uses reading ink without white strips");
        Check(draft.Editor.Document == document && draft.Editor.Selection.Text == "湖畔来信" &&
            draft.Revision == revision && draft.Editor.CanRedo && !draft.Editor.CanUndo,
            "appearance change preserves document, selection, revision and redo");
        PreviewColors.Configure(false);
        Pump();
        Check(Exact() && Ink() == RichFlow.From(0x1D2230) && Paper() == Colors.White &&
            draft.Editor.CanRedo, "opt out restores exact colours in a live draft");
        PreviewColors.Configure(true);
        Pump();
        draft.Editor.Redo();
        Check(!draft.ContentValue.Pieces[0].Style.Bold && Ink() == RichFlow.From(0xF3F4FD) && Paper().A == 0,
            "redo of ordinary edit uses the active palette");
        draft.Editor.Undo();
        draft.Layout.Select(draft.Editor, 0, source.Text.Length);
        draft.ChangeColor(true, 0xFFC9D7);
        Check(draft.ContentValue.Pieces.Any(p => p.Style.Ink == 0x194B62 && p.Style.Paper == 0xFFC9D7) &&
            draft.ContentValue.Pieces.First().Style.Ink == 0x1D2230, "mixed selection highlight preserves source ink");
        draft.Editor.Undo();
        Check(Exact(), "one undo restores all page colours");
        draft.Layout.Select(draft.Editor, 0, 4);
        draft.ChangeColor(false, 0x007C80);
        Check(draft.ContentValue.Pieces[0].Style.Ink == 0x007C80 &&
            draft.ContentValue.Pieces[0].Style.Paper == 0xFFFFFF, "changing text ink preserves the hidden white paper");
        draft.ChangeColor(true, null);
        Check(draft.ContentValue.Pieces[0].Style.Paper == null &&
            draft.ContentValue.Pieces[0].Style.Ink == 0x007C80, "clear only highlight");
        draft.Editor.Undo();
        draft.Editor.Undo();
        Check(Exact(), "undo restores ink and paper tags");
        draft.Layout.Select(draft.Editor, 0, source.Text.Length);
        draft.Insert(source);
        Pump();
        Check(Exact() && Ink() == RichFlow.From(0xF3F4FD) && Paper().A == 0,
            "rich insertion applies dark ink without changing stored style");
        draft.SetMode(false);
        draft.Editor.Undo();
        Theme.Apply("Light");
        Pump();
        Check(Exact() && Ink() == RichFlow.From(0x1D2230) && Paper() == Colors.White,
            "undo after clearing formatting keeps the live source colours");
        Theme.Apply("Dark");
        Pump();
        Check(Exact() && Ink() == RichFlow.From(0xF3F4FD) && Paper().A == 0,
            "undo-restored colours follow the next appearance change");
        draft.Layout.Select(draft.Editor, source.Text.Length, 0);
        WaitFor(() => !draft.Modified.IsVisible, "appearance did not mark the draft as modified");
        render(draft, "editor-colors");
        draft.Close();

        var two = new StyledText.Builder();
        two.Add("甲", new LetterStyle { Ink = 0, Paper = 0xFFFFFF });
        two.Add("乙", new LetterStyle { Ink = 0x101010, Paper = 0xFBFBFB });
        var pair = two.Build();
        var adjacent = show(null, StyledText.Plain("原文"), true);
        adjacent.Editor.SelectAll();
        adjacent.Insert(pair);
        Check(adjacent.ContentValue.SameAs(pair), "same-looking dark colours retain different source RGB on insertion");
        adjacent.Editor.SelectAll();
        adjacent.Toggle("italic");
        adjacent.Editor.Undo();
        Check(adjacent.ContentValue.SameAs(pair), "format changes do not merge distinct source colours");
        adjacent.Editor.Undo();
        Check(!adjacent.Dirty, "same-looking colour insertion is one undo unit");
        adjacent.Close();
        int[] highlights = [0xFFE698, 0xFFD8AF, 0xFFC9D7, 0xD7CDFF, 0xB9DDFF, 0xAAEBD6, 0xDAF3A1, 0xCCD3DF];
        Check(highlights.All(p => PreviewColors.DarkPaper(p, 0x232530) is int color && color != p),
            "all editor highlights stay visible on the dark canvas");
        Theme.Apply("Light");
    }
}
