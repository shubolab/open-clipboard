using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal enum TargetAction { Browser, Edge, Locate, Document }

internal static class DocumentOpening
{
    // Purely lexical. A visible row and its menu must never probe a drive.
    // Use an allowlist even though Launcher has its own restrictions.
    internal static string? Type(string path)
    {
        if (!LocalFile.Candidate(path)) return null;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".txt" or ".log" or ".md" or ".markdown" or ".json" or ".rtf" or ".pdf" or
            ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".ico" or ".webp" or ".heic" or
            ".wav" or ".mp3" or ".mp4" or ".flac" or ".m4a" or ".mov" or ".mkv" or ".webm" => extension,
            _ => null
        };
    }

    internal static TargetAction ActionFor(string path, bool file, bool locate = false) =>
        !file ? TargetAction.Browser : locate || Type(path) == null ? TargetAction.Locate : TargetAction.Document;

    internal static async Task<Func<Task>> Prepare(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Type(path) == null) throw new InvalidOperationException("此类型请先在资源管理器中定位。");
        StorageFile file;
        try
        {
            LocalFile.Confirm(path, token);
            file = await StorageFile.GetFileFromPathAsync(path).AsTask(token).ConfigureAwait(false);
            if (!string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("文件位置已变更，请重新选择。");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException("找不到原文件，可能已被移动或删除。", e);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or COMException or IOException)
        {
            throw new InvalidOperationException("无法读取原文件。按 Ctrl+Shift+O 可在资源管理器中定位。", e);
        }

        // The caller revalidates selection and foreground ownership on the
        // dispatcher just before calling the Windows default-app broker.
        return async () =>
        {
            token.ThrowIfCancellationRequested();
            bool opened;
            try { opened = await Launcher.LaunchFileAsync(file); }
            catch (Exception e) when (e is UnauthorizedAccessException or COMException or IOException)
            {
                throw new InvalidOperationException("未能打开原文件，请先在资源管理器中定位。", e);
            }
            if (!opened) throw new InvalidOperationException("未打开文件，按 Ctrl+Shift+O 可定位原文件。");
        };
    }

    // Only a whitelisted extension or a known web scheme reaches the shell.
    // The returned display name is never a command, executable or file path.
    internal static string? Association(string value, bool file)
    {
        string? type = file ? Type(value) : WebAddress.Parse(value)?.Scheme;
        if (type == null) return null;
        const uint Protocol = 0x1000, FriendlyAppName = 4;
        var name = new StringBuilder(512);
        int length = name.Capacity;
        if (AssocQueryString(file ? 0u : Protocol, FriendlyAppName, type, null, name, ref length) != 0) return null;
        string result = name.ToString().Trim();
        if (result.Length is 0 or > 80 || result.IndexOfAny(['\\', '/', ':', '\n', '\r']) >= 0) return null;
        return result;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint id, string type, string? verb,
        StringBuilder output, ref int length);
}
