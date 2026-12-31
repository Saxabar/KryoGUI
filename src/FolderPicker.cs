// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>
    /// Asks for a folder with the window that Windows has since Vista, which opens where it is told. Windows XP has only the tree.
    /// </summary>
    static class FolderPicker
    {
        /// <summary>Returns null when the user gives up. A start folder that does not exist gives way to the nearest one above it.</summary>
        public static string Ask(IWin32Window owner, string title, string start)
        {
            start = Existing(start);
            if (Environment.OSVersion.Version.Major < 6) return Tree(owner, title, start);
            IFileDialog d = (IFileDialog)new FileOpenDialog();
            try
            {
                Prepare(d, title, start);
                int r = d.Show(owner == null ? IntPtr.Zero : owner.Handle);
                if (r == Cancelled) return null;
                Marshal.ThrowExceptionForHR(r);
                IShellItem item;
                d.GetResult(out item);
                return PathOf(item);
            }
            finally { Marshal.ReleaseComObject(d); }
        }

        internal static void Prepare(IFileDialog d, string title, string start)
        {
            uint options;
            d.GetOptions(out options);
            d.SetOptions(options | PickFolders | FileSystemOnly);
            d.SetTitle(title);
            if (start == "") return;
            Guid id = typeof(IShellItem).GUID;
            IShellItem item;
            if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref id, out item) == 0) d.SetFolder(item);
        }

        internal static string PathOf(IShellItem item)
        {
            string path;
            item.GetDisplayName(FileSystemPath, out path);
            return path;
        }

        static string Existing(string path)
        {
            try { for (path = Path.GetFullPath(path); path != null; path = Path.GetDirectoryName(path)) if (Directory.Exists(path)) return path; }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (IOException) { }
            return "";
        }

        static string Tree(IWin32Window owner, string title, string start)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = title; d.SelectedPath = start;
                return d.ShowDialog(owner) == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        const uint PickFolders = 0x20, FileSystemOnly = 0x40, FileSystemPath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        internal class FileOpenDialog { }

        // The order of the methods is that of Windows. Those not used have no arguments here.
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel();
            void SetFileNameLabel();
            void GetResult(out IShellItem item);
            void AddPlace();
            void SetDefaultExtension();
            void Close(int result);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
    }
}
