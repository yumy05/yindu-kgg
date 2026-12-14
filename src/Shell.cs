using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Yindu
{
    internal static class Shell
    {
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")] class FileOpen {}
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Item
        {
            void BindToHandler(); void GetParent();
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        }
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Dialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
            void SetOptions(uint flags); void GetOptions(out uint flags);
            void SetDefaultFolder(); void SetFolder(Item item); void GetFolder(); void GetCurrentSelection();
            void SetFileName(); void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string name);
            void SetOkButtonLabel(); void SetFileNameLabel();
            void GetResult(out Item item);
        }
        [DllImport("shell32.dll", CharSet=CharSet.Unicode, PreserveSig=true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid guid, out Item item);

        public static string Folder(Window owner, string title, string start)
        {
            Dialog dialog = (Dialog)new FileOpen();
            Item initial = null, item = null;
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x2000000);
                dialog.SetTitle(title);
                var guid = typeof(Item).GUID;
                if (Directory.Exists(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, ref guid, out initial) == 0)
                    dialog.SetFolder(initial);
                if (dialog.Show(new WindowInteropHelper(owner).Handle) != 0) return null;
                dialog.GetResult(out item);
                string path;
                item.GetDisplayName(0x80058000, out path);
                return path;
            }
            finally
            {
                if (initial != null) Marshal.ReleaseComObject(initial);
                if (item != null) Marshal.ReleaseComObject(item);
                Marshal.ReleaseComObject(dialog);
            }
        }

        public static void Reveal(string filename, bool select)
        {
            if (!File.Exists(filename)) throw new FileNotFoundException("输出文件已移动或删除。");
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(explorer, select ? "/select,\"" + filename + "\"" : "\"" + Path.GetDirectoryName(filename) + "\"");
        }
    }
}
