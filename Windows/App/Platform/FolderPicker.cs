using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OpenClipboard.Platform;

// .NET Framework 4.8 predates WPF's OpenFolderDialog. Use the common item
// dialog so that the address bar, recent locations and keyboard work normally.
internal static class FolderPicker
{
    private const int Cancelled = unchecked((int)0x800704C7);
    private const uint PickFolders = 0x20, FileSystem = 0x40, PathMustExist = 0x800,
        NoDirectoryChange = 0x8, DontAddToRecent = 0x02000000, FileSystemPath = 0x80058000;

    internal static string? Choose(Window owner, string title)
    {
        IntPtr hwnd = new WindowInteropHelper(owner).EnsureHandle();
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            dialog.GetOptions(out uint initial);
            dialog.SetOptions(initial | PickFolders | FileSystem | PathMustExist | NoDirectoryChange | DontAddToRecent);
            dialog.SetTitle(title);
            dialog.SetOkButtonLabel(Words.ChooseFolder);
            ComponentDispatcher.PushModal();
            int result;
            try { result = dialog.Show(hwnd); }
            finally { ComponentDispatcher.PopModal(); }
            if (result == Cancelled) return null;
            Marshal.ThrowExceptionForHR(result);
            dialog.GetResult(out var selected);
            try
            {
                selected.GetDisplayName(FileSystemPath, out string path);
                return path;
            }
            finally { Marshal.ReleaseComObject(selected); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialog { }

    // IModalWindow followed by IFileDialog through GetResult, in vtable order.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr value);
        void GetParent(out IShellItem item);
        void GetDisplayName(uint name, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }
}
