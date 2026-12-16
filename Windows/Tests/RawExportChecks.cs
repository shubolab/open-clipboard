using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckRawExport(string folder, SerialWorker worker, bool screenshots)
    {
        Directory.CreateDirectory(folder);
        var styled = new StyledText.Builder();
        const string text = "湖畔春日 🪷";
        styled.Add(text, new LetterStyle { Bold = true, Italic = true });
        using var records = History.Demo([styled.Build().Encode("chrome"), Text("另一段文字")]);
        var panel = new MainWindow(records, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22200, Top = -22200,
            ShowActivated = false, ShowInTaskbar = false, Width = 396, Height = 550
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 2, "format export fixture");
        var db = OffscreenDatabase(panel);
        var row = panel.List.Items.Cast<Row>().Single(r => r.Clip.Text == text);
        var item = row.Clip;
        panel.List.SelectedItem = row;
        db.Table.SelectedItem = db.Table.Items.Cast<DatabaseRow>().Single(r => r.Id == item.Id);
        Pump();
        static bool Has(ContextMenu menu, string name) =>
            menu.Items.OfType<MenuItem>().Any(m => (m.Header is TextBlock label ? label.Text : m.Header as string) == name);
        foreach (bool extended in new[] { false, true })
        {
            var historyMenu = panel.CreateRowMenu(row, null, true, extended);
            Check(Has(historyMenu, "排除规则") == extended, "extended menu also offers one-condition rule editing");
            foreach (var menu in new[] { historyMenu, db.CreateRowMenu(extended) })
                Check(Has(menu, "检查数据格式…") && Has(menu, "导出原始数据…") == extended && Has(menu, "共享…") != extended,
                    "raw and normal share actions occupy the same slot");
        }
        db.Table.SelectAll();
        panel.List.SelectAll();
        Pump();
        Check(!Has(panel.CreateRowMenu(row, null, true, true), "导出原始数据…") &&
              !Has(db.CreateRowMenu(true), "导出原始数据…"), "raw export is never a multi-row command");

        panel.List.UnselectAll();
        panel.List.SelectedItem = row;
        db.Table.UnselectAll();
        db.Table.SelectedItem = db.Table.Items.Cast<DatabaseRow>().Single(r => r.Id == item.Id);
        Pump();
        string path = Path.Combine(folder, "湖畔春日.json");
        const string title = "导出原始数据";
        TransferSheet Review(StoredFormats? saved = null) => new(title, path, "Save",
            token => panel.PrepareNativeExport(item, path, token, saved));
        var sheet = Review();
        var writing = panel.RunTransfer(panel, title, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible, "review native export");
        Check(!File.Exists(path) && !panel.Workspace.IsEnabled && db.TransferProgress.IsVisible &&
            sheet.Summary.Text.Contains("3 种格式") && sheet.Detail.Text.Contains("HTML Format") &&
            sheet.Detail.Text.Contains("Rich Text Format") && sheet.Detail.Text.Contains("CF_UNICODETEXT  16 B") &&
            sheet.Hint.Text.Contains("未加密"), "before writing, disclose every native format and size");
        RenderExample(panel, "raw-export", screenshots);
        sheet.RequestCancel();
        WaitFor(() => writing.IsCompleted && !File.Exists(path) && panel.Workspace.IsEnabled, "cancel native export");

        void Apply() => sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var snapshot = new StoredFormats(records.Get(item.Id));
        sheet = Review(snapshot);
        writing = panel.RunTransfer(db, title, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible && !db.Workspace.IsEnabled, "use inspector snapshot in database owner");
        records.Rename(item.Id, "改名不改变原始内容");
        Apply();
        WaitFor(() => writing.IsCompleted && db.Workspace.IsEnabled, "publish selected saved bytes");
        string json = File.ReadAllText(path);
        Check(writing.Result == "原始数据已导出" &&
            json.Replace("\\/", "/").Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes(text + "\0"))),
            "the saved data includes native NUL but no edited title");
        var wrong = new StoredFormats(records.Get(records.Items.Single(c => c.Id != item.Id).Id));
        Fails<InvalidOperationException>(() => panel.PrepareNativeExport(item, path, default, wrong).GetAwaiter().GetResult(),
            "reject viewer snapshot from a different entry");
        Fails<InvalidDataException>(() => panel.PrepareNativeExport(item, path + ".txt", default).GetAwaiter().GetResult(),
            "require JSON extension");
        Fails<OperationCanceledException>(() => panel.PrepareNativeExport(item, path, new CancellationToken(true)).GetAwaiter().GetResult(),
            "skip loading when already cancelled");
        sheet = Review();
        writing = panel.RunTransfer(panel, title, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible, "prepare replacement");
        records.Edit(item.Id, "更改文字");
        Apply();
        WaitFor(() => sheet.Summary.Text == "操作未完成", "stale selection blocked");
        Check(sheet.Detail.Text.Contains("已变化") && !sheet.Apply.IsVisible, "explain stale replacement");
        sheet.RequestCancel();
        WaitFor(() => writing.IsCompleted, "close failed raw export");
        Fails<OperationCanceledException>(() => Exports.WriteFile(path, true, s => s.WriteByte(1),
            () => throw new OperationCanceledException()), "cancel after flushing the staged file");
        Check(File.ReadAllText(path) == json && Directory.GetFiles(folder).Length == 1, "preserve existing output and remove temp file");
        db.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
