using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private InspectorWindow? inspector;
    internal Preferences InspectorPreferences => preferences.Clone();

    internal InspectorWindow GetInspector()
    {
        if (inspector != null) return inspector;
        var view = inspector = new InspectorWindow(this, history.IsDemo);
        view.Closed += (_, _) => { if (inspector == view) inspector = null; };
        return view;
    }

    internal void ShowInspector(Core.Clip? item = null)
    {
        if (choosingFile || exiting || markup != null) return;
        pending?.Cancel();
        CancelSelection();
        var view = GetInspector();
        if (!view.IsVisible)
        {
            IntPtr hwnd = new WindowInteropHelper(view).EnsureHandle();
            PanelPlacement.PlaceInspector(hwnd, layout);
            HwndSource.FromHwnd(hwnd).AddHook(Track);
            IntPtr Track(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (message == 0x0232 && view.WindowState == WindowState.Normal && inspector == view)
                    RememberLayout(PanelPlacement.InspectorFrame(window, layout));
                return IntPtr.Zero;
            }
            view.Show();
        }
        if (view.WindowState == WindowState.Minimized) view.WindowState = WindowState.Normal;
        view.Activate();
        if (item == null) view.SystemSource();
        else view.HistorySource(item);
        if (transient && IsVisible && !Topmost && Page.Content == null) Dismiss();
    }

    internal Task<StoredFormats> LoadFormats(Core.Clip item) => worker.Run(() =>
    {
        var entry = history.Get(item.Id);
        if (entry.Item.Digest != item.Digest) throw new InvalidOperationException("这条记录已更改。");
        return new StoredFormats(entry);
    });

    internal async Task CopyInspection(BitmapSource? picture, string text, CancellationToken token)
    {
        if (writing || exiting) throw new InvalidOperationException("请稍后重试。");
        uint sequence = SystemClipboard.Sequence;
        writing = true;
        try
        {
            await worker.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (picture == null) return SystemClipboard.WriteText(handle, text, sequence, () => token.IsCancellationRequested);
                byte[] png = Pictures.AsPng(picture);
                var entry = new Entry(Core.Clip.FromImage(png, "Open Clipboard"), png);
                return SystemClipboard.Write(handle, entry, sequence, cancelled: () => token.IsCancellationRequested);
            });
        }
        finally { writing = false; }
    }

    internal async Task<string?> ExportNative(InspectorWindow owner, Core.Clip item, StoredFormats data)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出原始数据", Filter = "原始剪贴板数据 (*.json)|*.json", AddExtension = true,
            DefaultExt = ".json", FileName = $"Open Clipboard {item.Id} Formats.json", OverwritePrompt = true
        };
        return await Transfer(owner, dialog, "Save", (path, _) =>
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请将原始数据保存为 .json 文件。");
            bool replace = File.Exists(path);
            return Task.FromResult(new TransferPlan($"导出记录 #{item.Id} 的 {data.Formats.Length} 种格式",
                string.Join("  ·  ", data.Formats.Select(f => f.Name)),
                "此 JSON 未加密，包含所存格式的原始字节，可能含来源网址或路径。只用于检查数据。跨平台迁移请使用数据库的 PasteNow 导出。",
                "导出原始数据", async token =>
                {
                    if (!items.Any(c => c.Id == item.Id && c.Digest == item.Digest))
                        throw new InvalidOperationException("记录已更改，请重新选择。");
                    await Task.Run(() => Exports.WriteFile(path, replace, stream => data.Export(stream, token)), token);
                    return "原始数据已导出";
                }));
        });
    }
}
