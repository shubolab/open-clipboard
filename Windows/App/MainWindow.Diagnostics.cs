using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal void ShowDiagnostics()
    {
        if (choosingFile || exiting || Page.Content is not SettingsPage) return;
        if (desktop == null) diagnostics.Settings(false, preferences.Paused, false, false, preferences.AutoPaste);
        ShowPage(new DiagnosticsPage(this, diagnostics), "本机诊断报告");
    }

    internal async Task<string> SaveDiagnosticReport(DiagnosticLog.Snapshot report)
    {
        if (exiting || choosingFile) return "请稍后重试";
        choosingFile = true;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出本机诊断报告", Filter = "UTF-8 文本 (*.txt)|*.txt", DefaultExt = ".txt",
                FileName = "Open Clipboard - 诊断报告 " + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                AddExtension = true, OverwritePrompt = true, RestoreDirectory = true, ValidateNames = true
            };
            if (dialog.ShowDialog(this) != true) return "已取消导出";
            string fileName = dialog.FileName;
            if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return "请另存为 TXT 文本";
            bool exists = File.Exists(fileName);
            await Task.Run(() => report.Export(fileName, exists));
            return "已导出诊断报告";
        }
        catch (Exception) { return "无法导出，请换个位置重试"; }
        finally { choosingFile = false; }
    }
}
