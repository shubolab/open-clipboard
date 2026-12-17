using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    private static FORMATETC Request(uint id) => new()
    {
        cfFormat = unchecked((short)id), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1,
        tymed = TYMED.TYMED_HGLOBAL, ptd = IntPtr.Zero
    };

    private static bool Offers(IDataObject source, uint id)
    {
        var request = Request(id);
        return id != 0 && source.QueryGetData(ref request) == 0;
    }

    // Do not use WPF's object-converting GetData. Never ask a drag source
    // for serialized objects, virtual files, streams or filesystem metadata.
    internal static DroppedFormats InspectDrop(IDataObject source)
    {
        if (MarkedPrivate(id => Offers(source, id)) || Offers(source, HistoryFlag) || Offers(source, Internal))
            throw new InvalidOperationException(Words.PrivateSource);
        // Some sources list a marker without offering an HGLOBAL for it.
        DragFormats(source, inspecting: true);
        var snapshot = new DroppedFormats();
        var formats = new List<ClipFormat>
        {
            new(DropFiles, "CF_HDROP"), new(UnicodeText, "CF_UNICODETEXT"), new(Html, "HTML Format"),
            new(Rtf, "Rich Text Format"),
            new(1, "CF_TEXT"), new(WebUrl, "UniformResourceLocatorW"),
            new(RegisterClipboardFormat("UniformResourceLocator"), "UniformResourceLocator"),
            new(UriList, "text/uri-list"), AppleLink, AppleTitle
        };
        formats.AddRange(PlainAliases);
        formats.AddRange(HtmlAliases);
        formats.AddRange(RtfAliases);
        formats.AddRange(PdfFormats);
        formats.AddRange(ImageFormats);
        formats.AddRange(VectorFormats);
        formats.AddRange(ColorFormats);
        formats.AddRange(AppleFiles);
        foreach (string name in PropertyList.Names)
            if (name != PropertyList.FileNames) formats.Add(new ClipFormat(RegisterClipboardFormat(name), name));
        foreach (var format in formats)
        {
            try
            {
                if (!Offers(source, format.Id)) continue;
                var request = Request(format.Id);
                source.GetData(ref request, out var medium);
                try
                {
                    if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero) continue;
                    var part = ReadPrefix(medium.unionmember, format);
                    if (snapshot.Cost + part.Bytes.Length <= 36L * 1024 * 1024) snapshot.Add(format, part);
                }
                finally { ReleaseStgMedium(ref medium); }
            }
            catch (Exception error) when (error is COMException or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                // Some sources advertise a synthesized format but provide only
                // the original. Other representations can still be inspected.
            }
        }
        if (snapshot.Formats.Length == 0) throw new InvalidDataException(Words.DropKinds);
        return snapshot;
    }

    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}
