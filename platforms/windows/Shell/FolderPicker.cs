// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Psylaunch.Shell
{
    static class FolderPicker
    {
        const uint NoChangeDirectory = 0x8, PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
        const uint FileSystemPath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        public static string Pick(IWin32Window owner, string title, string initialPath, bool pickDirectory)
        {
            try
            {
                return PickWithComDialog(owner.Handle, title ?? "", initialPath, pickDirectory);
            }
            catch (COMException)
            {
                if (pickDirectory)
                {
                    using (var fallback = new FolderBrowserDialog { Description = title ?? "", SelectedPath = initialPath ?? "" })
                        return fallback.ShowDialog(owner) == DialogResult.OK ? fallback.SelectedPath : null;
                }
                using (var fallback = new OpenFileDialog { Title = title ?? "", InitialDirectory = initialPath ?? "" })
                    return fallback.ShowDialog(owner) == DialogResult.OK ? fallback.FileName : null;
            }
        }

        static string PickWithComDialog(IntPtr owner, string title, string initialPath, bool pickDirectory)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                uint options;
                dialog.GetOptions(out options);
                uint flags = options | ForceFileSystem | PathMustExist | NoChangeDirectory;
                if (pickDirectory) flags |= PickFolders;
                dialog.SetOptions(flags);
                dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(initialPath) && Directory.Exists(initialPath))
                {
                    var iid = typeof(IShellItem).GUID;
                    IShellItem folder;
                    if (SHCreateItemFromParsingName(initialPath, IntPtr.Zero, ref iid, out folder) >= 0)
                    {
                        try { dialog.SetFolder(folder); }
                        finally { Marshal.ReleaseComObject(folder); }
                    }
                }
                int result = dialog.Show(owner);
                if (result == Cancelled) return null;
                Marshal.ThrowExceptionForHR(result);
                IShellItem selected;
                dialog.GetResult(out selected);
                try
                {
                    IntPtr path;
                    selected.GetDisplayName(FileSystemPath, out path);
                    try { return Marshal.PtrToStringUni(path); }
                    finally { Marshal.FreeCoTaskMem(path); }
                }
                finally { Marshal.ReleaseComObject(selected); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem selection);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem result);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint nameType, out IntPtr name);
        }
    }
}
