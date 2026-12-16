using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Exercise real cross-process OLE proxy/stub marshaling. Use an isolated
    // clipboard as the rendezvous for the very same IDataObject that is
    // passed to DoDragDrop. Never touch the user's station or synthesize input.
    private static string TestStation(Guid id) => "OpenClipboard.Test." + id.ToString("N");
    private const string PeerNote = "OC-WIN-621-Drop\r\n跨应用拖放 🌿";

    private static void CheckDragTransport(Guid stationId)
    {
        using var history = History.Demo([]);
        using var process = Process.GetCurrentProcess();
        var rich = history.Add(Entry.FromText(PeerNote, "web", FormattedHtml("<b>OC-WIN-621-Drop</b><br><i>跨应用拖放 🌿</i>"), null));
        var file = history.Add(new Entry(Clip.FromFiles([@"C:\测试.txt", @"C:\more.txt"], "explorer")));
        byte[] png = Pixels();
        var image = history.Add(new Entry(Clip.FromImage(png, "paint"), png));
        var pdf = history.Add(Entry.FromPdf(SamplePdf(), "reader", PdfData.Apple));
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        try
        {
            foreach (var item in new[] { rich, file, image, pdf })
            {
                var content = DragData.Prepare(history, [item], false, () => true,
                    (clip, part, page) => DragData.ReadAttachment(history, clip, part, page));
                using var provider = item.HasFormatting ? DragData.PendingText(
                    System.Threading.Tasks.Task.Run(() => { Thread.Sleep(25); return content; }), () => true) : content;
                Marshal.ThrowExceptionForHR(OleSetClipboard(provider));
                try
                {
                    using var peer = Process.Start(new ProcessStartInfo(process.MainModule.FileName,
                        $"--drag-peer {stationId:N} {item.Kind}") { UseShellExecute = false, CreateNoWindow = true,
                            RedirectStandardOutput = true, RedirectStandardError = true });
                    var output = peer.StandardOutput.ReadToEndAsync();
                    var errors = peer.StandardError.ReadToEndAsync();
                    var timer = Stopwatch.StartNew();
                    while (!peer.HasExited)
                    {
                        if (timer.ElapsedMilliseconds > 8000)
                        {
                            peer.Kill();
                            throw new TimeoutException("OLE provider unresponsive");
                        }
                        Pump();
                        Thread.Sleep(5);
                    }
                    Console.Write(output.GetAwaiter().GetResult());
                    Console.Error.Write(errors.GetAwaiter().GetResult());
                    Check(peer.ExitCode == 0 && provider.Delivered && !provider.Invalidated,
                        "second process consumed " + item.Kind + " through OLE");
                }
                finally { Marshal.ThrowExceptionForHR(OleSetClipboard(null)); }
            }
        }
        finally { OleUninitialize(); }
    }

    private static void ReadFromProvider(Guid stationId, string kind)
    {
        var station = OpenWindowStation(TestStation(stationId), false, 0x37f);
        if (station == IntPtr.Zero || !SetProcessWindowStation(station) || GetProcessWindowStation() != station)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open private station");
        var desktop = OpenDesktop("Test", 0, false, 0x1ff);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop) || GetThreadDesktop(GetCurrentThreadId()) != desktop ||
                    station != GetProcessWindowStation()) throw new Win32Exception(Marshal.GetLastWin32Error());
                Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                try { CheckPeerFormats(kind); }
                finally { OleUninitialize(); }
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Exception("OLE receiver " + kind, error);
    }

    private static void CheckPeerFormats(string kind)
    {
        Marshal.ThrowExceptionForHR(OleGetClipboard(out var remote));
        try
        {
            Check(Marshal.IsComObject(remote) && SystemClipboard.CanImportDrop(remote), "native proxy offers data");
            var input = SystemClipboard.ImportDrop(remote, "test", new Preferences());
            var wpf = (IDataObject)System.Windows.Clipboard.GetDataObject();
            var wrapped = SystemClipboard.ImportDrop(wpf, "test", new Preferences());
            if (kind == "Text")
                Check(input.Text == PeerNote && wrapped.Text == PeerNote && input.Html != null && wrapped.Html != null, "rich text");
            else if (kind == "Files")
                Check(input.Paths.SequenceEqual(new[] { @"C:\测试.txt", @"C:\more.txt" }) && input.Paths.SequenceEqual(wrapped.Paths), "file order");
            else
            {
                var expected = kind == "Pdf" ? SamplePdf() : Pixels();
                if (kind == "Pdf")
                    Check(input.Filter(new()).Entries.Single().Pdf!.SequenceEqual(expected) &&
                        wrapped.Filter(new()).Entries.Single().Pdf!.SequenceEqual(expected), "cross-process PDF");
                else
                    Check(kind == "Image" && input.Bitmap!.Take(expected.Length).SequenceEqual(expected) &&
                        wrapped.Bitmap!.Take(expected.Length).SequenceEqual(expected), "cross-process PNG");
                var stream = new FORMATETC
                {
                    cfFormat = unchecked((short)SystemClipboard.RegisterClipboardFormat("FileContents")),
                    lindex = 0, tymed = TYMED.TYMED_ISTREAM, dwAspect = DVASPECT.DVASPECT_CONTENT
                };
                remote.GetData(ref stream, out var value);
                try
                {
                    var file = (IStream)Marshal.GetObjectForIUnknown(value.unionmember);
                    try
                    {
                        var bytes = new byte[expected.Length];
                        file.Read(bytes, bytes.Length, IntPtr.Zero);
                        Check(bytes.SequenceEqual(expected), "remote virtual file stream");
                    }
                    finally { Marshal.ReleaseComObject(file); }
                }
                finally { ReleaseStgMedium(ref value); }
            }
            Console.WriteLine("PASS native OLE peer " + kind);
        }
        finally { Marshal.ReleaseComObject(remote); }
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenWindowStation(string name, bool inherit, uint access);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("ole32")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32")] private static extern void OleUninitialize();
    [DllImport("ole32")] private static extern int OleGetClipboard([MarshalAs(UnmanagedType.Interface)] out IDataObject data);
    [DllImport("ole32")] private static extern int OleSetClipboard([MarshalAs(UnmanagedType.Interface)] IDataObject? data);
}
