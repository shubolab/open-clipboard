using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Only the clipboard listener calls this, after releasing the clipboard and
// filtering excluded items. A drag, format test or import cannot trigger I/O.
internal static class FileCapture
{
    internal static bool Explorer(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var source = Process.GetProcessById((int)pid);
            return string.Equals(source.MainModule?.FileName,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or ArgumentException or NotSupportedException or SecurityException)
        {
            return false;
        }
    }

    internal static CaptureResult AddSnapshots(CaptureResult capture, Preferences settings)
    {
        if (!settings.FileImages || !settings.Images || !settings.Files || settings.Paused ||
            capture.Entries.Length == 0 || capture.Entries.Any(e => e.Item.Kind != Kind.Files ||
                !e.Item.Source.Equals("explorer", StringComparison.OrdinalIgnoreCase))) return capture;
        long budget = settings.ItemMiB == 0 ? FileSnapshot.MaxBatch :
            Math.Min(FileSnapshot.MaxBatch, settings.ItemMiB * 1048576L - capture.Entries.Sum(e => (long)e.Item.Cost));
        if (budget <= 0) return capture;

        var timer = Stopwatch.StartNew();
        var results = (Entry[])capture.Entries.Clone();
        for (int i = 0; i < results.Length && budget > 0 && timer.ElapsedMilliseconds < 1000; ++i)
        {
            var clip = results[i].Item;
            var paths = clip.Paths;
            var saved = new List<FileSnapshot>();
            for (int j = 0; j < paths.Length && budget > 0 && timer.ElapsedMilliseconds < 1000; ++j)
            {
                if (FilePreview.Identify(paths[j]) != FileContent.Image) continue;
                try
                {
                    int limit = (int)Math.Min(FileSnapshot.MaxImage, budget);
                    var (data, _) = LocalFile.Read(paths[j], limit, false, default);
                    budget -= data.Length;
                    saved.Add(new FileSnapshot(j, paths[j], data));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException
                    or NotSupportedException or ArgumentException or InvalidOperationException or FormatException or COMException or OverflowException)
                {
                    // A missing, offline, unreadable or malformed image must
                    // never prevent the paths from reaching history.
                }
            }
            if (saved.Count > 0) results[i] = new Entry(clip, snapshots: saved.ToArray());
        }
        return new CaptureResult(capture.Reason, capture.Formats, results, capture.Match, capture.Skipped);
    }
}
