using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.ApplicationModel.DataTransfer;

namespace OpenClipboard.Platform;

// Desktop apps must bind the share UI to the actual top-level HWND.
// https://learn.microsoft.com/windows/apps/develop/ui-input/display-ui-objects
internal static class SharePicker
{
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopShare
    {
        IntPtr GetForWindow(IntPtr window, ref Guid iid);
        void ShowShareUIForWindow(IntPtr window);
    }

    internal static async Task Open(Window owner, DataPackage data)
    {
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero || !owner.IsVisible || !owner.IsActive)
            throw new OperationCanceledException();
        if (!DataTransferManager.IsSupported())
            throw new InvalidOperationException("此系统不支持 Windows 共享。请复制或另存。");
        var interop = (IDesktopShare)WindowsRuntimeMarshal.GetActivationFactory(typeof(DataTransferManager));
        var iid = new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
        var pointer = interop.GetForWindow(handle, ref iid);
        DataTransferManager manager;
        try { manager = (DataTransferManager)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }

        var supplied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Requested(DataTransferManager _, DataRequestedEventArgs args)
        {
            try
            {
                args.Request.Data = data;
                supplied.TrySetResult(true);
            }
            catch (Exception error) { supplied.TrySetException(error); }
        }

        manager.DataRequested += Requested;
        try
        {
            interop.ShowShareUIForWindow(handle);
            if (await Task.WhenAny(supplied.Task, Task.Delay(12000)) != supplied.Task)
                throw new InvalidOperationException("Windows 共享没有响应，请复制或另存。");
            await supplied.Task;
        }
        finally { manager.DataRequested -= Requested; }
    }
}
