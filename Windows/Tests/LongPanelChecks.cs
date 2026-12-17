using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLongPanel(SerialWorker worker, bool screenshots)
    {
        const string line = "沿湖记录  ·  清晨五点，白鹭越过堤岸。湖对面的旧码头刚刚亮灯，渔船正向芦苇荡转弯。\r\n";
        const string lead = "出发前 · 准备清单\n湖畔 🌿\r\n记录日期\r备注\r\n";
        const string tail = "\r\n抵达  ·  北岸\r\n\r\n把车停在 Café４２ 门口，过桥后左转。🌿\r\n";
        string text = lead + string.Concat(Enumerable.Repeat(line, 18000)) + tail;
        var item = Clip.FromPlainText(text, "notepad");
        using var history = History.Demo([new Entry(item)]);
        var host = new MainWindow(history, worker)
        {
            Left = -24000, Top = -24000, Width = 466, Height = 654, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
        };
        host.AttachClipboard(false);
        host.Show();
        WaitFor(() => host.List.Items.Count == 1 && host.List.IsHitTestVisible, "long history row");
        host.Search.Text = "cafe42";
        WaitFor(() => host.List.Items.Count == 1 && host.List.IsHitTestVisible &&
            ((Row)host.List.Items[0]).Caption.Contains("Café４２"), "find final accented token");
        var row = (Row)host.List.Items[0];
        host.Detail(row, false);
        var page = (DetailPage)host.Page.Content;
        WaitFor(() => page.Body.SelectedText == "Café４２", "open at original hit in final section");
        Check(!page.LastPage.IsEnabled && page.Paged && !page.HasManualSelection, "auto hit allows full clip paste");
        if (screenshots) Directory.CreateDirectory(".build/previews");
        RenderExample(host, "long-capture", screenshots);
        page.SetDestination("Chrome");
        host.Width = host.MinWidth;
        Pump();
        RenderExample(host, "long-count", screenshots);
        Check(page.TotalCharacters.IsVisible && page.TotalCharacters.Text == Words.CharacterCount(text.Length) &&
            page.TotalCharacters.ActualWidth > 60 && !page.Length.IsVisible &&
            page.PasteRecord.IsVisible && page.Matches.IsVisible, "read the complete count with search and paste at minimum width");
        var hit = page.Body.GetRectFromCharacterIndex(page.Body.SelectionStart);
        Check(!hit.IsEmpty && hit.Top >= 0 && hit.Bottom <= page.Body.ActualHeight && page.Body.SelectedText == "Café４２" &&
            !page.HasManualSelection, "keep the original match visible after reflow without changing paste scope");
        page.Body.ScrollToHome();
        Pump();
        host.Width = 466;
        page.SetDestination(null);
        Pump();
        Check(page.Body.VerticalOffset < 1, "resizing respects a deliberate scroll away from the match");
        KeyDown(host, Key.Left);
        string before = page.Position.Text;
        Check(page.LastPage.IsEnabled && page.Body.SelectionLength == 0, "move to previous section");
        page.Jump(false);
        page.Flip(-1);
        string manual = page.Position.Text;
        Check(manual != before, "manual navigation after request");
        page.OpenFind();
        page.FindBox.Text = "出发前";
        WaitFor(() => page.Body.SelectedText == "出发前" && !page.FirstPage.IsEnabled, "new local search wins");
        page.FindBox.Text = "北岸";
        WaitFor(() => page.Body.SelectedText == "北岸" && !page.LastPage.IsEnabled, "search across all segments");
        var pinned = host.GetPreview(row, page);
        pinned.Left = pinned.Top = -24000;
        pinned.ShowActivated = pinned.ShowInTaskbar = false;
        pinned.Show();
        Pump();
        var oldPage = pinned.Detail;
        Check(!oldPage.LastPage.IsEnabled, "pin current section before editing");
        host.EditText(row);
        Pump();
        var editor = Application.Current.Windows.OfType<TextEditorWindow>().Single(w => w.ItemId == row.Clip.Id);
        Check(editor.Sections.IsVisible && !editor.Mode.IsVisible && editor.Editor.Selection.Text == "北岸" &&
            !editor.EndSection.IsEnabled && editor.PrevSection.IsEnabled && !editor.Dirty &&
            editor.Layout.Value.Text.Length <= TextSections.Size, "open long editor at preview selection");
        static void Click(Button button)
        {
            Check(button.IsEnabled, "enabled " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Snap(string name)
        {
            Pump();
            if (!screenshots) return;
            var ui = editor.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        Snap("long-editor");
        editor.Insert(StyledText.Plain("东岸"));
        Check(editor.Dirty && editor.ContentValue.Text.Contains("东岸"), "change tail");
        Click(editor.StartSection);
        Check(editor.ContentValue.Text.StartsWith(lead, StringComparison.Ordinal) && editor.Dirty &&
            !editor.StartSection.IsEnabled && editor.EndSection.IsEnabled, "raw mixed line breaks in first section");
        Click(editor.Undo);
        Check(!editor.Dirty && editor.ContentValue.Text.Contains("北岸"), "undo navigates back to modified section");
        Click(editor.Redo);
        Check(editor.Dirty && editor.ContentValue.Text.Contains("东岸"), "redo section edit");
        Click(editor.StartSection);
        editor.Layout.Select(editor.Editor, 0, 3);
        editor.Insert(StyledText.Plain("旅行前"));
        editor.OpenFind(true);
        editor.Query.Text = "东岸";
        Check(editor.Editor.Selection.Text == "东岸" && !editor.EndSection.IsEnabled, "editor searches beyond displayed section");
        editor.Query.Text = "旧码头";
        editor.Replacement.Text = "新码头";
        Check(editor.MatchCount.Text == Words.ManyMatches, "bounded count for frequent matches");
        editor.Replace(true);
        Check(editor.Editor.Selection.Text == "新码头" && editor.MatchCount.Text == string.Format(Words.Replaced, 18000),
            "replace all sections, report actual count");
        Click(editor.Undo);
        Check(editor.ContentValue.Text.Contains("旧码头"), "undo all in one step");
        Click(editor.Redo);
        Check(editor.ContentValue.Text.Contains("新码头"), "redo all sections");
        editor.Width = editor.MinWidth;
        Theme.Apply("Dark");
        Pump();
        Check(editor.PartNumber.IsVisible && editor.EndSection.IsVisible && editor.Sections.ActualWidth > 360,
            "section controls on narrow window");
        Snap("long-editor-dark");
        Theme.Apply("Light");
        editor.Query.Text = "东岸";
        Check(editor.Editor.Selection.Text == "东岸", "select new last-page text before saving");
        var offset = editor.Layout.Selection(editor.Editor);
        Check(offset.Length == 2 && offset.Start > 0, "end match is an editor selection");
        var save = editor.Save();
        WaitFor(() => save.IsCompleted && !editor.IsVisible, "commit long document");
        var changed = history.Get(row.Clip.Id).Item;
        string final = text.Replace("北岸", "东岸").Replace("出发前", "旅行前").Replace("旧码头", "新码头");
        Check(changed.Text == final && changed.LongText && history.Items.Length == 1, "save once preserving untouched line endings");
        var updated = (DetailPage)host.Page.Content;
        WaitFor(() => updated.IsLoaded && pinned.Detail.IsLoaded, "all readers loaded the updated document");
        Check(updated.TextPosition == (final.IndexOf("东岸", StringComparison.Ordinal), 0) && !updated.LastPage.IsEnabled &&
            !updated.HasManualSelection, "main reader shows saved caret on last section, without stale selection");
        Check(pinned.IsVisible && pinned.Detail != oldPage && !pinned.Detail.LastPage.IsEnabled &&
            pinned.Detail.Body.Text.Contains("东岸") && pinned.Detail.TextPosition.Length == 0,
            "pinned long reader reloads content at its own current position");
        pinned.Close();
        updated.Body.Select(2, 3);
        Check(updated.HasManualSelection, "manually selected part stays independent of whole record");
        host.ShowHistory();
        host.Hide();
        host.Disconnect();
        host.Close();
        Pump();
    }
}
