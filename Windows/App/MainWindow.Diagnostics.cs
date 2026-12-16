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
        ShowPage(new DiagnosticsPage(this, diagnostics), Words.Diagnostics);
    }

    internal async Task<(string Message, string? Path)> SaveDiagnosticReport(DiagnosticLog.Snapshot report)
    {
        if (exiting || choosingFile) return (Words.TryShortly, null);
        choosingFile = true;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = Words.ExportDiagnostics, Filter = Words.TextFilter, DefaultExt = ".txt",
                FileName = Words.ReportFilePrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                AddExtension = true, OverwritePrompt = true, RestoreDirectory = true, ValidateNames = true
            };
            if (dialog.ShowDialog(this) != true) return (Words.ExportCanceled, null);
            string fileName = dialog.FileName;
            if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return (Words.SaveAsText, null);
            bool exists = File.Exists(fileName);
            await Task.Run(() => report.Export(fileName, exists));
            return (Words.ReportExported, fileName);
        }
        catch (Exception) { return (Words.ExportFailed, null); }
        finally { choosingFile = false; }
    }
}
