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
        view.Closed += (_, _) => { if (database == view) database = null; };
        return view;
    }

    internal void ShowDatabase(string key = Filter.All)
    {
        if (exiting || choosingFile) return;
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

    internal Task<BitmapSource> LoadPicture(Core.Clip item) => worker.Run(() =>
    {
        var entry = history.Get(item.Id);
        if (entry.Item.Digest != item.Digest || entry.Image == null)
            throw new InvalidOperationException("图片已变化，请重新选择。");
        return Pictures.Decode(entry.Image, 1920);
    });

    internal Task<byte[]> LoadPdf(Core.Clip item, CancellationToken token) => worker.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var entry = history.Get(item.Id);
        if (entry.Item.Digest != item.Digest || entry.Pdf == null)
            throw new InvalidOperationException("PDF 已变化，请重新选择。");
        token.ThrowIfCancellationRequested();
        return entry.Pdf;
    });

    internal async Task CopyLibrary(Core.Clip[] selected, bool? plain, OutputFormat? style, CancellationToken token)
    {
        if (writing) throw new InvalidOperationException("正在使用剪贴板，请稍后再试。");
        var sequence = SystemClipboard.Sequence;
        var ids = selected.Select(c => c.Id).ToArray();
        bool asText = (plain ?? preferences.PlainText) && selected.All(item => item.Editable);
        bool wrote = false;
        writing = true;
        try
        {
            await ModifyLibrary(store =>
            {
                var current = store.Items.ToDictionary(c => c.Id);
                if (selected.Any(c => !current.TryGetValue(c.Id, out var item) || item.Digest != c.Digest))
                    throw new InvalidOperationException("选区已改变，请重试。");
                if (style is OutputFormat output)
                    SystemClipboard.WriteText(handle, store.ConvertSelection(ids, output, token), sequence, () => token.IsCancellationRequested);
                else SystemClipboard.WriteSelection(handle, store, ids, sequence, asText, false,
                    () => token.IsCancellationRequested, token);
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
