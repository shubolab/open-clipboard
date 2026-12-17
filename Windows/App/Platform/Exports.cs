using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class Exports
{
    internal static int FileBytes(Clip item) => item.Vector ? item.VectorSize : item.PngBytes;
    internal static string Suffix(Clip item) => item.Vector ? ".svg" : item.Kind switch { Kind.Image => ".png", Kind.Pdf => ".pdf", _ => ".txt" };
    internal static string Label(Clip item) => item.IsImageGroup ? string.Format(Words.SaveImages, item.ImageCount) :
        item.Vector ? Words.SaveVectorMenu : item.Kind switch { Kind.Image => Words.SaveImageMenu, Kind.Pdf => Words.SavePdfMenu, _ => Words.SaveTextMenu };

    public static string Name(Clip item)
    {
        string suffix = Suffix(item);
        string stem = item.Title.Length > 0 ? item.Title : item.CopiedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        var invalid = Path.GetInvalidFileNameChars();
        stem = new string(stem.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        return "Open Clipboard - " + stem + suffix;
    }

    public static void Save(Entry entry, string destination, bool replace)
    {
        if (entry.Item.IsImageGroup) throw new InvalidOperationException(Words.SaveMultiple);
        bool raster = entry.Item.Vector && destination.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        string suffix = raster ? ".png" : Suffix(entry.Item);
        if (!destination.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Format(Words.UseFileType, suffix));
        byte[] data = entry.Item.Kind switch
        {
            Kind.Image when entry.Item.Vector && !raster => entry.Vector?.Original ?? throw VectorImage.Invalid(),
            Kind.Image => entry.Image ?? throw new InvalidDataException(Words.MissingImage),
            Kind.Pdf => entry.Pdf != null && entry.Item.MatchesPdf(entry.Pdf) ? entry.Pdf : throw PdfData.Invalid(),
            _ => new UTF8Encoding(false, true).GetBytes(entry.Item.Text)
        };
        WriteFile(destination, replace, stream => stream.Write(data, 0, data.Length));
    }

    internal static void SaveSnapshot(FileSnapshot image, string destination, bool replace)
    {
        if (!image.Matches(destination))
            throw new InvalidDataException(Words.SnapshotTypePrefix + image.Format + Words.SnapshotTypeSuffix);
        WriteFile(destination, replace, stream => stream.Write(image.Bytes, 0, image.Bytes.Length));
    }

    public static void WriteFile(string destination, bool replace, Action<Stream> write, Action? beforeCommit = null) =>
        WriteAtomic(destination, replace, FileShare.None, output => write(output), beforeCommit);

    internal static void WriteDatabase(string destination, bool replace, Action<string> write, Action beforeCommit) =>
        WriteAtomic(destination, replace, FileShare.ReadWrite, output => write(output.Name), beforeCommit);

    // SQLite opens the same new file by name. Keep the CreateNew handle
    // alive, denying deletion or replacement until SQLite has closed it.
    private static void WriteAtomic(string destination, bool replace, FileShare share,
        Action<FileStream> write, Action? beforeCommit)
    {
        string path = Path.GetFullPath(destination);
        string temporary = Path.Combine(Path.GetDirectoryName(path), ".open-clipboard-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, share))
            {
                created = true;
                write(output);
                output.Flush(true);
            }
            beforeCommit?.Invoke();
            if (replace) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    internal static string? EdgePath()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            var root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root)) continue;
            var exe = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    public static void Reveal(string target, bool file, bool edge = false) => Launch(Prepare(target, file, edge));

    internal static void Launch(ProcessStartInfo info)
    {
        using var process = Process.Start(info);
    }

    internal static ProcessStartInfo Prepare(string target, bool file, bool edge)
    {
        if (file)
        {
            if (!ValidPath(target) || !File.Exists(target) && !Directory.Exists(target))
                throw new InvalidOperationException(Words.FileNotLocated);
            return new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                "/select,\"" + target + "\"") { UseShellExecute = false };
        }
        var uri = WebAddress.Parse(target) ?? throw new InvalidOperationException(Words.LinkFailed);
        if (edge)
        {
            string path = EdgePath() ?? throw new InvalidOperationException(Words.NoEdge);
            return new ProcessStartInfo(path, "\"" + uri.AbsoluteUri + "\"") { UseShellExecute = false };
        }
        return new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true };
    }

    internal static bool ValidPath(string value)
    {
        if (value.Any(c => char.IsControl(c) || c == '"') || value.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            value.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        return value.StartsWith(@"\\", StringComparison.Ordinal) && value.Length > 2 ||
            value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && value[2] == '\\' && value.IndexOf(':', 2) < 0;
    }
}
