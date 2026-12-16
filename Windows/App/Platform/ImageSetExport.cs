using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class ImageSetExport
{
    internal static string Name => Words.ClipboardImages;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr attributes);

    internal static string Number(int index, int total, Clip? clip = null) => (index + 1).ToString(
        "D" + Math.Max(3, total.ToString(CultureInfo.InvariantCulture).Length), CultureInfo.InvariantCulture) + (clip?.Vector == true ? ".svg" : ".png");

    // Stage beside the destination, one original at a time. A same-parent
    // rename publishes the complete set, without a check-then-overwrite race.
    internal static string Save(string parent, Clip[] images, Func<Clip, Entry> load,
        Func<bool> unchanged, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        int total = images.Sum(c => c.ImageCount);
        if (total is < 2 or > 10000 || images.Any(c => c.Kind != Kind.Image) ||
            images.Select(c => c.Id).Distinct().Count() != images.Length)
            throw new InvalidOperationException(Words.OnlyImages);
        parent = Path.GetFullPath(parent);
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException();
        string temp = Path.Combine(parent, ".oc-" + Guid.NewGuid().ToString("N"));
        var created = new List<string>(total);
        if (!CreateDirectory(temp, IntPtr.Zero))
            throw new IOException(Words.FolderCreationFailed);
        bool committed = false;
        try
        {
            for (int i = 0; i < images.Length; ++i)
            {
                cancel.ThrowIfCancellationRequested();
                var item = images[i];
                var stored = load(item);
                if (stored.Item.Id != item.Id || stored.Item.Digest != item.Digest)
                    throw new InvalidDataException(Words.ChangedImage);
                for (int page = 0; page < item.ImageCount; ++page)
                {
                    cancel.ThrowIfCancellationRequested();
                    var data = stored.Vector?.Original ?? stored.PictureBytes(page);
                    string path = Path.Combine(temp, Number(created.Count, total, item));
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created.Add(path);
                    output.Write(data, 0, data.Length);
                    output.Flush(true);
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (!unchanged()) throw new InvalidOperationException(Words.SomeImagesChanged);
            for (int n = 1; n <= 10000; ++n)
            {
                cancel.ThrowIfCancellationRequested();
                string target = Path.Combine(parent, n == 1 ? Name : Name + " (" + n.ToString(CultureInfo.InvariantCulture) + ")");
                if (File.Exists(target) || Directory.Exists(target)) continue;
                try { Directory.Move(temp, target); }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
                committed = true;
                return target;
            }
            throw new IOException(Words.TooManyFolders);
        }
        finally
        {
            if (!committed)
            {
                // Never recursively remove an output location. Only remove the
                // numbered files created by this operation and its empty folder.
                foreach (string path in created)
                {
                    try { File.Delete(path); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                try { Directory.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(string.Format(Words.TemporaryFolderError, Path.GetFileName(temp)), error);
                }
            }
        }
    }
}
