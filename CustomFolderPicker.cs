using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GfdmChartEditor
{
    static class CustomFolderPicker
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800, NoChangeDirectory = 0x8;
        const uint FileSystemPathName = 0x80058000;
        const int Cancelled = unchecked((int)0x800704c7);

        internal static string Choose(Window owner, string title, string initial, string confirmLabel = "选择文件夹")
        {
            IFileOpenDialog dialog = null;
            IShellItem result = null;
            try
            {
                dialog = Create(title, initial, confirmLabel);
                int status = dialog.Show(owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).EnsureHandle());
                if (status == Cancelled) return null;
                Marshal.ThrowExceptionForHR(status);
                dialog.GetResult(out result);
                return FileSystemPath(result);
            }
            catch (COMException error) { throw new IOException("无法使用 Windows 文件夹选择窗口：" + error.Message, error); }
            finally { Release(result); Release(dialog); }
        }

        // The inherited methods below follow the Windows SDK's IFileOpenDialog vtable:
        // https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ifileopendialog
        // Create/GetFolder can be exercised without opening a modal window.
        internal static IFileOpenDialog Create(string title, string initial, string confirmLabel = "选择文件夹")
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();
            IShellItem folder = null;
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | PickFolders | ForceFileSystem | PathMustExist | NoChangeDirectory);
                dialog.SetTitle(CustomLocalization.T(title));
                dialog.SetOkButtonLabel(CustomLocalization.T(confirmLabel));
                Guid shellItemId = typeof(IShellItem).GUID;
                string path = InitialDirectory(initial);
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemId, out folder));
                dialog.SetDefaultFolder(folder);
                dialog.SetFolder(folder);
                return dialog;
            }
            catch { Release(dialog); throw; }
            finally { Release(folder); }
        }

        internal static string InitialDirectory(string initial)
        {
            string fallback = Path.GetFullPath(Environment.CurrentDirectory);
            if (String.IsNullOrWhiteSpace(initial)) return fallback;
            try
            {
                string path = Path.GetFullPath(initial.Trim().Trim('"'));
                while (!Directory.Exists(path))
                {
                    string parent = Path.GetDirectoryName(path);
                    if (String.IsNullOrEmpty(parent) || parent == path) return fallback;
                    path = parent;
                }
                return path;
            }
            catch (ArgumentException) { return fallback; }
            catch (NotSupportedException) { return fallback; }
            catch (IOException) { return fallback; }
        }

        internal static string FileSystemPath(IShellItem item)
        {
            IntPtr name = IntPtr.Zero;
            try
            {
                item.GetDisplayName(FileSystemPathName, out name);
                string path = Marshal.PtrToStringUni(name);
                if (String.IsNullOrEmpty(path) || !Directory.Exists(path)) throw new IOException("请选择可访问的文件夹。");
                return Path.GetFullPath(path);
            }
            finally { if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name); }
        }

        internal static void Release(object value)
        { if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IFileOpenDialog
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
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int placement);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int status);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr items);
            void GetSelectedItems(out IntPtr items);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint nameType, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
