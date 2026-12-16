using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private DatabaseWindow? database;

    internal DatabaseWindow GetDatabase(string key)
    {
        if (database != null) return database;
        var view = database = new DatabaseWindow(this, items, groups, key, history.IsDemo);
        UpdateTransferStatus();
        view.IsVisibleChanged += (_, _) => ScheduleCalendar();
        view.Closed += (_, _) => { if (database == view) database = null; ScheduleCalendar(); };
        return view;
    }

    internal void ShowDatabase(string key = Filter.All)
    {
        if (exiting || ActivateFileTransfer() || choosingFile) return;
        pending?.Cancel();
        CancelSelection();
        var view = GetDatabase(key);
        if (!view.IsVisible) view.Show();
        else view.SetScope(key);
        if (view.WindowState == WindowState.Minimized) view.WindowState = WindowState.Normal;
        view.Activate();
    }

    internal async Task<T> ModifyLibrary<T>(Func<History, T> action)
    {
        var result = await worker.Run(() =>
        {
            var value = action(history);
            return (value, history.Items, history.Groups);
        });
        if (!exiting && (groups != result.Groups || !items.SequenceEqual(result.Items)))
        {
            ApplySnapshot(result.Items, result.Groups);
            if (IsVisible) Refresh(SelectedId);
        }
        return result.value;
    }

    internal async Task<BitmapSource> LoadPicture(Core.Clip item) => (await LoadFrame(item, 0, default)).Image;

    internal Task<(BitmapSource Image, int Width, int Height)> LoadFrame(Core.Clip item, int page, CancellationToken token) => worker.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var entry = history.PictureForPaste(item);
        token.ThrowIfCancellationRequested();
        byte[] bytes = entry.PictureBytes(page);
        var (width, height) = Pictures.Dimensions(bytes);
        return (Pictures.Decode(bytes, 1920), width, height);
    });

    internal Task<BitmapSource[]> LoadStrip((Core.Clip Clip, int Page)[] pages, CancellationToken token) => worker.Run(() =>
    {
        var images = new BitmapSource[pages.Length];
        Entry? entry = null;
        for (int i = 0; i < images.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (item, page) = pages[i];
            if (entry == null || entry.Item.Id != item.Id || entry.Item.Digest != item.Digest) entry = history.PictureForPaste(item);
            images[i] = Pictures.Decode(entry.PictureBytes(page), 160);
        }
        return images;
    });

    internal async Task CopyFrame(Window owner, Core.Clip item, int page, CancellationToken token)
    {
        if (exiting || writing) return;
        uint sequence = SystemClipboard.Sequence;
        writing = true;
        try
        {
            await worker.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var entry = history.PictureForPaste(item).Frame(page);
                token.ThrowIfCancellationRequested();
                return SystemClipboard.Write(handle, entry, sequence, cancelled: () => token.IsCancellationRequested);
            });
            if (!token.IsCancellationRequested) ReportExport(owner, Words.CopiedOk);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested) ReportExport(owner, FailureMessage(error)); }
        finally { writing = false; }
    }

    internal Task<byte[]> LoadPdf(Core.Clip item, CancellationToken token) => worker.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var entry = history.Get(item.Id);
        if (entry.Item.Digest != item.Digest || entry.Pdf == null)
            throw new InvalidOperationException(Words.PdfChanged);
        token.ThrowIfCancellationRequested();
        return entry.Pdf;
    });

    internal async Task CopyLibrary(Core.Clip[] selected, bool? plain, OutputFormat? style, CancellationToken token)
    {
        if (writing) throw new InvalidOperationException(Words.ClipboardBusy);
        var sequence = SystemClipboard.Sequence;
        var ids = selected.Select(c => c.Id).ToArray();
        bool asText = (plain ?? preferences.PlainText) && selected.Any(item => item.Editable);
        bool wrote = false;
        writing = true;
        try
        {
            await ModifyLibrary(store =>
            {
                store.VerifySelection(selected, style);
                SystemClipboard.WriteSelection(handle, store, ids, sequence, asText, false,
                    () => token.IsCancellationRequested, token, style);
                wrote = true;
                store.Used(ids);
                return true;
            });
        }
        finally
        {
            writing = false;
            if (wrote) RecordUse(false);
        }
    }
}
