using System;
using System.IO;

namespace OpenClipboard.Core;

// Inspect larger PDFs on request. Persist only complete documents within
// the per-attachment and archive block limits. Never open a named file here.
internal static class PdfData
{
    internal const int Limit = 16 * 1024 * 1024, HistoryLimit = 12 * 1024 * 1024;
    internal const string Native = "Portable Document Format", Mime = "application/pdf", Apple = "com.adobe.pdf";
    internal static readonly string[] Names = [Native, "PDF", Mime, "Adobe PDF", Apple];
    internal static string? Format(string name) =>
        Array.Find(Names, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));

    internal static bool Header(byte[] bytes) => bytes.Length is >= 8 and <= Limit &&
        bytes[0] == '%' && bytes[1] == 'P' && bytes[2] == 'D' && bytes[3] == 'F' && bytes[4] == '-';

    // HGLOBAL may be rounded up. Strip only allocator NULs, not the PDF's
    // own newline, binary streams, incremental revisions or signature bytes.
    internal static byte[] FromClipboard(byte[] bytes)
    {
        if (bytes.Length > HistoryLimit + 64) throw Invalid();
        int length = bytes.Length;
        while (length > 0 && bytes[length - 1] == 0) --length;
        if (length != bytes.Length) Array.Resize(ref bytes, length);
        return bytes;
    }

    // Envelope check only. The Windows decoder is invoked solely for a
    // user-requested page, never during capture, import, search or startup.
    internal static bool Complete(byte[] bytes)
    {
        if (bytes.Length > HistoryLimit || !Header(bytes) || bytes[5] is not (49 or 50) ||
            bytes[6] != '.' || bytes[7] is < 48 or > 57) return false;
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] is 9 or 10 or 12 or 13 or 32) --end;
        return end >= 13 && bytes[end - 5] == '%' && bytes[end - 4] == '%' &&
            bytes[end - 3] == 'E' && bytes[end - 2] == 'O' && bytes[end - 1] == 'F';
    }

    internal static InvalidDataException Invalid() => new("PDF 数据不完整、格式不支持或超过 12 MiB。");
}
