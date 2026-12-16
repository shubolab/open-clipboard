using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class Exports
{
    internal static string Suffix(Clip item) => item.Kind switch { Kind.Image => ".png", Kind.Pdf => ".pdf", _ => ".txt" };
    internal static string Label(Clip item) => item.Kind switch { Kind.Image => "保存图片…", Kind.Pdf => "保存 PDF…", _ => "保存文本…" };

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
        string suffix = Suffix(entry.Item);
        if (!destination.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"请另存为 {suffix} 文件。");
        byte[] data = entry.Item.Kind switch
        {
            Kind.Image => entry.Image ?? throw new InvalidDataException("图片内容已不可用。"),
            Kind.Pdf => entry.Pdf != null && entry.Item.MatchesPdf(entry.Pdf) ? entry.Pdf : throw PdfData.Invalid(),
            _ => new UTF8Encoding(false, true).GetBytes(entry.Item.Text)
        };
        WriteFile(destination, replace, stream => stream.Write(data, 0, data.Length));
    }

    internal static void SaveSnapshot(FileSnapshot image, string destination, bool replace)
    {
        if (!destination.EndsWith(image.Extension, StringComparison.OrdinalIgnoreCase) &&
            !(image.Format == "JPEG" && destination.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请将快照另存为 " + image.Format + " 图片。");
        WriteFile(destination, replace, stream => stream.Write(image.Bytes, 0, image.Bytes.Length));
    }

    public static void WriteFile(string destination, bool replace, Action<Stream> write)
    {
        string path = Path.GetFullPath(destination);
        string temporary = Path.Combine(Path.GetDirectoryName(path), ".open-clipboard-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(output);
                output.Flush(true);
            }
            if (replace) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    public static void Reveal(string target, bool file)
    {
        if (file)
        {
            if (!ValidPath(target) || !File.Exists(target) && !Directory.Exists(target))
                throw new InvalidOperationException("无法定位文件，可能已被移动或删除。");
            using var explorer = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                "/select,\"" + target + "\"") { UseShellExecute = false });
            return;
        }
        var links = TextOutput.Links(target);
        if (links.Length != 1) throw new InvalidOperationException("无法打开此链接。");
        using var browser = Process.Start(new ProcessStartInfo(new Uri(links[0]).AbsoluteUri) { UseShellExecute = true });
    }

    internal static bool ValidPath(string value)
    {
        if (value.Any(c => char.IsControl(c) || c == '"') || value.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            value.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        return value.StartsWith(@"\\", StringComparison.Ordinal) && value.Length > 2 ||
            value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && value[2] == '\\' && value.IndexOf(':', 2) < 0;
    }
}
