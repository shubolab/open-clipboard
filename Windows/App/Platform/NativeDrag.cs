using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OpenClipboard.Platform;

// WPF's DataObject copies arbitrary managed values into private formats and
// can't describe indexed virtual files. Give OLE the real data object instead.
internal static class NativeDrag
{
    [ComImport, Guid("00000121-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
        [PreserveSig] int GiveFeedback(uint effect);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class Source(Func<bool> valid, Action<bool> feedback) : IDropSource
    {
        public int QueryContinueDrag(bool escape, uint keys)
        {
            if (escape || (keys & (2 | 16)) != 0 || !valid()) return 0x40101; // DRAGDROP_S_CANCEL
            return (keys & 1) == 0 ? 0x40100 : 0; // DRAGDROP_S_DROP on left-button release
        }

        public int GiveFeedback(uint effect)
        {
            feedback((effect & 1) != 0);
            return 0x40102; // DRAGDROP_S_USEDEFAULTCURSORS
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)] IDataObject data,
        [MarshalAs(UnmanagedType.Interface)] IDropSource source, uint effects, out uint result);

    internal static bool Copy(DragData data, Func<bool> valid, Action<bool> feedback)
    {
        var source = new Source(() => !data.Invalidated && valid(), feedback);
        int status = DoDragDrop(data, source, 1, out uint result);
        if (status < 0) Marshal.ThrowExceptionForHR(status);
        return status == 0x40100 && (result & 1) != 0;
    }
}
