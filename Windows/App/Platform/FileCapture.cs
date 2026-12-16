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
        // A path can be accepted while its optional image representation
        // is excluded. Decide before disk access and reuse per extension.
        var allowed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var rules = settings.Rules.Where(r => r.Enabled && r.Field == ExclusionField.Format).ToArray();
        bool CanRetain(string path)
        {
            if (rules.Length == 0) return true;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (allowed.TryGetValue(ext, out bool value)) return value;
            string[] formats = ext switch
            {
                ".png" => ["PNG", "image/png"],
                ".jpg" or ".jpeg" => ["JPEG", "JFIF", "image/jpeg", "image/jpg"],
                ".gif" => ["GIF", "image/gif"],
                ".bmp" => ["CF_BITMAP", "CF_DIB", "CF_DIBV5", "image/bmp"],
                ".svg" => SvgDocument.Formats,
                ".tif" or ".tiff" => ["TIFF", "CF_TIFF", "image/tiff"],
                ".ico" => Raster.IconNames,
                _ => []
            };
            var pending = new CaptureInput("explorer", formats);
            try { return allowed[ext] = formats.Length > 0 && !rules.Any(r => r.Matches(pending, [])); }
            catch (TimeoutException) { return allowed[ext] = false; }
        }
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
                    if (!CanRetain(paths[j])) continue;
                    int limit = (int)Math.Min(FileSnapshot.Vector(paths[j]) ? SvgDocument.Limit : FileSnapshot.MaxImage, budget);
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
