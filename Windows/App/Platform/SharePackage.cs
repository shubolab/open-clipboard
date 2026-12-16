using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenClipboard.Platform;

// A share package is built only after an explicit user gesture. Keep text
// and links as text/links, and share files by reference if they still exist.
// The Windows picker owns the decision to select a recipient or cancel.
internal static class SharePackage
{
    internal const int MaxGenerated = 32 * 1024 * 1024, MaxFiles = 512;

    internal static bool Supports(Clip[] clips) => clips.Length is > 0 and <= 10000 &&
        (clips.All(c => c.Editable) || clips.All(c => c.Binary || c.Kind == Kind.Files));

    internal static async Task<DataPackage> Build(Clip[] clips, bool link, bool demo,
        Func<Clip, Task<Entry>> get, Func<Clip, int, Task<FileSnapshot>> recover, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(clips) || link && clips.Length != 1)
            throw new InvalidOperationException("请选择文字和链接，或选择文件、图片与 PDF。");
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        var first = clips[0];
        data.Properties.Title = clips.Length > 1 ? $"Open Clipboard · {clips.Length} 条记录" :
            first.Title.Length > 0 ? first.Title : "Open Clipboard · " + first.KindName;
        if (link)
        {
            var uri = new ClipLink(first.Id, demo).Address;
            data.Properties.Title = "Open Clipboard · 本机条目链接";
            data.SetText(uri);
            data.SetApplicationLink(new Uri(uri));
            return data;
        }
        if (first.Editable)
        {
            // A single URL gets a native link representation. Multiple links
            // retain every title and destination instead of losing all but one.
            if (clips.Length == 1 && first.Kind == Kind.Link && Bookmark.For(first) is { Length: 1 } links)
            {
                var web = links[0];
                data.SetWebLink(new Uri(web.Address));
                if (first.Title == "" && web.Title != "") data.Properties.Title = web.Title;
            }
            var text = new System.Text.StringBuilder();
            foreach (var clip in clips)
            {
                token.ThrowIfCancellationRequested();
                if (text.Length > 0) text.Append("\r\n");
                text.Append(clip.Kind == Kind.Link && clip.Bookmarks.Length <= 1
                    ? TextOutput.Format([clip], OutputFormat.WebTitles, token)
                    : TextOutput.Plain(clip));
                if (text.Length > Clip.MaxText)
                    throw new InvalidOperationException("分享的文字过长，请减少选中的条目。");
            }
            data.SetText(text.ToString());
            return data;
        }

        if (clips.Sum(c => c.Binary ? 1L : c.FileCount) > MaxFiles)
            throw new InvalidOperationException($"一次最多分享 {MaxFiles} 个文件，请分批分享。");
        if (clips.Sum(c => c.Binary ? (long)c.Cost : 0L) > MaxGenerated)
            throw new InvalidOperationException("生成的分享附件合计最多 32 MiB，请分批分享。");
        var files = new List<IStorageItem>();
        int generated = 0;
        void Count(int length)
        {
            if (length > MaxGenerated - generated)
                throw new InvalidOperationException("生成的分享附件合计最多 32 MiB，请分批分享。");
            generated += length;
        }
        foreach (var item in clips)
        {
            if (item.Binary)
            {
                token.ThrowIfCancellationRequested();
                Count(item.Cost);
                var entry = await get(item);
                token.ThrowIfCancellationRequested();
                var bytes = entry.Image ?? entry.Pdf;
                if (bytes == null || !(item.MatchesPdf(bytes) || item.MatchesImage(bytes)))
                    throw new InvalidOperationException("附件已变更，请重新选择。");
                string name = clips.Length == 1 ? Exports.Name(item) :
                    $"Open Clipboard {files.Count + 1:D3}" + Exports.Suffix(item);
                var attachment = await Generated(name, bytes, token);
                files.Add(attachment);
                if (clips.Length == 1 && entry.Image != null)
                {
                    // A .NET MemoryStream projected via AsRandomAccessStream
                    // cannot be cloned by a WinRT consumer. A file reference
                    // supports repeated reads and stays valid after the call.
                    var reference = RandomAccessStreamReference.CreateFromFile(attachment);
                    data.SetBitmap(reference);
                    data.Properties.Thumbnail = reference;
                }
                continue;
            }

            var paths = item.Paths;
            for (int i = 0; i < paths.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                string path = paths[i];
                bool missing = false;
                try
                {
                    LocalFile.Confirm(path, token);
                    var file = await StorageFile.GetFileFromPathAsync(path).AsTask(token);
                    if (!string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("文件位置已变更，请重新选择。");
                    files.Add(file);
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    missing = true;
                }
                if (!missing) continue;
                if (!item.FileImages.Any(slot => slot.Index == i))
                    throw new InvalidOperationException("所选文件已移走或删除，分享已取消。");
                var saved = await recover(item, i);
                token.ThrowIfCancellationRequested();
                Count(saved.Bytes.Length);
                files.Add(await Generated(Path.GetFileName(path), saved.Bytes, token));
            }
        }
        token.ThrowIfCancellationRequested();
        if (files.Count == 0) throw new InvalidDataException("没有可以分享的附件。");
        data.SetStorageItems(files, true);
        return data;
    }

    internal static async Task<DataPackage> Report(DiagnosticLog.Snapshot report, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = await Generated("Open Clipboard - 诊断报告.txt", report.Verified(path), token);
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        data.Properties.Title = "Open Clipboard · 本机诊断报告";
        data.SetStorageItems([file], true);
        return data;
    }

    // Do not save plaintext attachments in the history directory. Windows
    // requests the contents of a streamed file when the receiver needs them.
    private static Task<StorageFile> Generated(string name, byte[] bytes, CancellationToken token) =>
        StorageFile.CreateStreamedFileAsync(name, async request =>
        {
            try
            {
                int offset = 0;
                while (offset < bytes.Length)
                {
                    uint count = await request.WriteAsync(bytes.AsBuffer(offset, bytes.Length - offset));
                    if (count == 0) throw new EndOfStreamException();
                    offset += checked((int)count);
                }
                if (!await request.FlushAsync()) throw new IOException();
                request.Dispose();
            }
            catch (Exception)
            {
                try { request.FailAndClose(StreamedFileFailureMode.Failed); }
                catch (Exception) { }
            }
        }, null).AsTask(token);
}
