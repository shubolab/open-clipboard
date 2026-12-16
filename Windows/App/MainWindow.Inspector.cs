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

    internal Task<StoredFormats> LoadFormats(Core.Clip item, CancellationToken token = default) => worker.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var entry = history.Get(item.Id);
        token.ThrowIfCancellationRequested();
        if (entry.Item.Digest != item.Digest) throw new InvalidOperationException(Words.ClipChanged);
        return new StoredFormats(entry);
    });

    internal async Task CopyInspection(BitmapSource? picture, string text, CancellationToken token)
    {
        if (writing || exiting) throw new InvalidOperationException(Words.RetrySoon);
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

    internal Task<string?> ExportNative(Window owner, Core.Clip item, StoredFormats? data = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = Words.ExportRawData, Filter = Words.RawFilter, AddExtension = true,
            DefaultExt = ".json", FileName = $"Open Clipboard {item.Id} Formats.json", OverwritePrompt = true
        };
        return Transfer(owner, dialog, "Save", (path, token) => PrepareNativeExport(item, path, token, data));
    }

    internal async Task<TransferPlan> PrepareNativeExport(Core.Clip item, string path, CancellationToken prepare,
        StoredFormats? saved = null)
    {
        prepare.ThrowIfCancellationRequested();
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Words.SaveRawJson);
        bool replace = File.Exists(path);
        var data = saved ?? await LoadFormats(item, prepare);
        if (!data.Matches(item)) throw new InvalidOperationException(Words.InspectionChanged);
        Task<bool> Verify(CancellationToken token) => worker.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            history.VerifySelection([item], null);
            return true;
        });
        if (saved != null) await Verify(prepare);
        prepare.ThrowIfCancellationRequested();
        return new TransferPlan(string.Format(Words.ClipFormats, item.Id, data.Formats.Length),
            string.Join(Environment.NewLine, data.Formats.Select(f => $"{f.DisplayName}  {DatabaseRow.Size(data.SizeOf(f))}")),
            Words.RawExportHelp,
            Words.ExportRawData, async token =>
            {
                await Verify(token);
                await Task.Run(() => Exports.WriteFile(path, replace, stream => data.Export(stream, token), () =>
                {
                    // Another window can edit the record during a long write.
                    Verify(token).GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                }), token);
                return Words.RawExported;
            });
    }
}
