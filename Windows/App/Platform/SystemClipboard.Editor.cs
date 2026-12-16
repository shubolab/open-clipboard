using System;
using System.IO;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    // A deliberate paste into a draft is independent of recording preferences.
    // Only request the bounded native text formats. Never deserialize an OLE
    // object or allow RichTextBox to prefer XAML, embedded files or images.
    internal static StyledText ReadDraft(uint expected, bool rich)
    {
        byte[]? html = null, rtf = null, files = null;
        AlternativeText? alternative = null;
        string text = "";
        Open(IntPtr.Zero);
        try
        {
            if (Sequence != expected) throw new ClipboardChangedException();
            if (IsClipboardFormatAvailable(DropFiles)) files = ReadFileList();
            else if (IsClipboardFormatAvailable(UnicodeText))
            {
                var bytes = ReadBytes(UnicodeText, (Clip.MaxText + 16) * 2) ?? throw new InvalidDataException(Words.ClipboardTextError);
                text = Encoding.Unicode.GetString(bytes);
                int end = text.IndexOf('\0');
                if (end >= 0) text = text.Substring(0, end);
                if (rich)
                {
                    html = OptionalTextFormat(Html);
                    rtf = OptionalTextFormat(Rtf);
                }
            }
            else alternative = ReadTextAlternative(IsClipboardFormatAvailable, OptionalTextFormat);
        }
        finally { CloseClipboard(); }
        if (files != null) text = string.Join("\r\n", UnpackPaths(files));
        else if (alternative?.Resolve() is { } value)
        {
            text = value.Text;
            if (rich) { html = value.Html; rtf = value.Rtf; }
        }
        else if (text.Length == 0) throw new InvalidDataException(Words.NoTextToInsert);
        if (text.Length > Clip.MaxText || text.Length == 0) throw new InvalidDataException(Words.CheckPasteLength);
        return (html != null || rtf != null) && !string.IsNullOrWhiteSpace(text)
            ? StyledText.Read(Entry.FromText(text, "", html, rtf)) : StyledText.Plain(text);
    }
}
