using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    // A deliberate paste into a draft is independent of recording preferences.
    // Never allow RichTextBox to deserialize XAML, active objects or embedded
    // files. Use the same bounded picture readers as passive capture.
    internal static StyledText ReadDraft(uint expected, bool rich) => ReadInsertion(expected, rich, default).Value;

    internal static InlineDocument ReadInsertion(uint expected, bool rich, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[]? html = null, rtf = null, files = null;
        AlternativeText? alternative = null;
        PasteboardReference? reference = null;
        bool fragment = false;
        CaptureInput? image = null;
        string text = "";
        Open(IntPtr.Zero);
        try
        {
            if (Sequence != expected) throw new ClipboardChangedException();
            if (IsClipboardFormatAvailable(DropFiles)) files = ReadFileList();
            else if (ReferenceType(IsClipboardFormatAvailable) is { } format)
                reference = ReadReference(format, IsClipboardFormatAvailable, OptionalBytes);
            else if (IsClipboardFormatAvailable(UnicodeText))
            {
                var bytes = ReadBytes(UnicodeText, (Clip.MaxText + 16) * 2) ?? throw new InvalidDataException(Words.ClipboardTextError);
                text = Encoding.Unicode.GetString(bytes);
                int end = text.IndexOf('\0');
                if (end >= 0) text = text.Substring(0, end);
                if (rich) (html, fragment, rtf, _) = ReadStyles(IsClipboardFormatAvailable, OptionalTextFormat);
            }
            else if (!rich || !OffersImage(IsClipboardFormatAvailable))
                alternative = ReadTextAlternative(IsClipboardFormatAvailable, OptionalTextFormat);
            if (rich && reference == null && files == null && string.IsNullOrWhiteSpace(text) && OffersImage(IsClipboardFormatAvailable))
            {
                image = new CaptureInput("Open Clipboard", []);
                ReadImageBytes(image, IsClipboardFormatAvailable, (id, limit) =>
                {
                    try { return ReadBytes(id, limit); }
                    catch (Exception e) when (e is InvalidDataException or Win32Exception) { return null; }
                });
            }
        }
        finally { CloseClipboard(); }
        token.ThrowIfCancellationRequested();
        if (fragment && html != null) html = AlternativeText.WrapHtml(html, text);
        if (image != null)
        {
            var result = image.Filter(new Preferences());
            if (result.Entries.Length == 0) throw new InvalidDataException(result.Reason);
            return InlineDocument.FromPictures(result.Entries[0], token);
        }
        if (files != null) text = string.Join("\r\n", UnpackPaths(files));
        else if (reference != null)
        {
            var resolved = reference.Resolve() ?? throw new InvalidDataException(Words.NoTextToInsert);
            text = resolved.Text;
        }
        else if (alternative?.Resolve() is { } value)
        {
            text = value.Text;
            if (rich) { html = value.Html; rtf = value.Rtf; }
        }
        else if (rich && string.IsNullOrWhiteSpace(text) &&
            (alternative?.Images() ?? StyledText.PicturesOnly(html, rtf))?.ToEntry("Open Clipboard", token: token) is { } pictures)
            return InlineDocument.FromPictures(pictures, token);
        else if (text.Length == 0) throw new InvalidDataException(Words.NoTextToInsert);
        if (text.Length > Clip.MaxText || text.Length == 0) throw new InvalidDataException(Words.CheckPasteLength);
        return (html != null || rtf != null) && !string.IsNullOrWhiteSpace(text)
            ? StyledText.ReadInline(Entry.FromText(text, "", html, rtf), token).Symbols()
            : new InlineDocument(StyledText.Plain(text).WindowsLines(), []);
    }
}
