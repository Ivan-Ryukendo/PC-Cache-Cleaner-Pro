using System;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanPC.Pro
{
    /// <summary>Win32 P/Invoke surface (Recycle Bin, Authenticode verify, console attach, link resolve).</summary>
    internal static class Native
    {
        [DllImport("kernel32.dll")] public static extern bool AttachConsole(int pid);

        // ---- SHFileOperation (Recycle Bin) ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct SHFOS32 { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public int fAnyAborted; public IntPtr hMap; public string title; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFOS64 { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public int fAnyAborted; public IntPtr hMap; public string title; }
        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)] static extern int SHFileOp32(ref SHFOS32 op);
        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)] static extern int SHFileOp64(ref SHFOS64 op);

        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

        /// <summary>
        /// Sends ONE file or folder to the Recycle Bin (FOF_ALLOWUNDO). Never a deliberate permanent delete: if Windows would
        /// have to destroy the item instead of recycling it, FOF_WANTNUKEWARNING makes the shell ask first.
        /// Returns null on success, otherwise a reason.
        /// </summary>
        public static string RecycleOne(string path) { return RecyclePath(path); }

        public static string RecyclePath(string path)
        {
            int rc; bool aborted;
            string from = path + "\0";   // marshaller appends the second NUL
            ushort flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI);
            try
            {
                if (IntPtr.Size == 8)
                {
                    var o = new SHFOS64 { wFunc = FO_DELETE, pFrom = from, fFlags = flags };
                    rc = SHFileOp64(ref o); aborted = o.fAnyAborted != 0;
                }
                else
                {
                    var o = new SHFOS32 { wFunc = FO_DELETE, pFrom = from, fFlags = flags };
                    rc = SHFileOp32(ref o); aborted = o.fAnyAborted != 0;
                }
            }
            catch (Exception e) { return e.Message; }
            if (aborted) return "cancelled / would not fit in the Recycle Bin (kept)";
            if (rc != 0) return "Windows error 0x" + rc.ToString("X");
            return (System.IO.File.Exists(path) || System.IO.Directory.Exists(path)) ? "item still exists after the operation" : null;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);
        public static int EmptyRecycleBin(string driveRoot)
        {
            return SHEmptyRecycleBin(IntPtr.Zero, driveRoot, 0x1 | 0x2 | 0x4);   // no confirm, no progress, no sound
        }

        // ---- WinVerifyTrust ----
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class WtFileInfo { public uint cb = (uint)Marshal.SizeOf(typeof(WtFileInfo)); public string path; public IntPtr hFile; public IntPtr known; }
        [StructLayout(LayoutKind.Sequential)]
        class WtData
        {
            public uint cb = (uint)Marshal.SizeOf(typeof(WtData)); public IntPtr policy, sip; public uint ui = 2, revoke = 0, union = 1;
            public IntPtr file; public uint state = 0; public IntPtr stateData, url; public uint provFlags = 0x10 | 0x1000, uiCtx = 0; public IntPtr sigSettings;
        }
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, WtData data);

        public static string VerifyFile(string path)
        {
            IntPtr pf = IntPtr.Zero;
            try
            {
                var fi = new WtFileInfo { path = path };
                pf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WtFileInfo)));
                Marshal.StructureToPtr(fi, pf, false);
                var d = new WtData { file = pf };
                int r = WinVerifyTrust(IntPtr.Zero, new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"), d);
                uint u = unchecked((uint)r);
                switch (u)
                {
                    case 0: return "Valid";
                    case 0x800B0100: return "NotSigned";
                    case 0x80096010: return "HashMismatch";
                    case 0x800B0109: return "NotTrusted";
                    case 0x800B010C: return "Revoked";
                    default: return "Invalid(0x" + u.ToString("X") + ")";
                }
            }
            catch { return "Unknown"; }
            finally { if (pf != IntPtr.Zero) Marshal.FreeHGlobal(pf); }
        }

        // ---- resolve a directory link (junction/symlink) to its final target + hardlink metadata ----
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(IntPtr h, StringBuilder sb, uint len, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(IntPtr h, out BY_HANDLE_FILE_INFORMATION info);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME_RAW { public uint Low; public uint High; }

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME_RAW CreationTime;
            public FILETIME_RAW LastAccessTime;
            public FILETIME_RAW LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        public struct FileLinkInfo
        {
            public bool Valid;
            public uint VolumeSerial;
            public ulong FileIndex;
            public uint LinkCount;
            public long FileSize;
        }

        public static string ToLongPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith(@"\\?\")) return path;
            if (path.Length >= 248 && path.Length >= 3 && path[1] == ':' && path[2] == '\\') return @"\\?\" + path;
            return path;
        }

        /// <summary>
        /// Reads NTFS VolumeSerial, FileIndex, NumberOfLinks and size using metadata-only access (dwDesiredAccess = 0),
        /// so it succeeds even on exclusively locked files. Never follows reparse points.
        /// </summary>
        public static FileLinkInfo GetFileLinkInfo(string path)
        {
            var res = new FileLinkInfo();
            if (string.IsNullOrEmpty(path)) return res;
            IntPtr h = CreateFile(ToLongPath(path), 0, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);   // FILE_FLAG_OPEN_REPARSE_POINT
            if (h == new IntPtr(-1)) return res;
            try
            {
                BY_HANDLE_FILE_INFORMATION info;
                if (!GetFileInformationByHandle(h, out info)) return res;
                res.Valid = true;
                res.VolumeSerial = info.VolumeSerialNumber;
                res.FileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                res.LinkCount = info.NumberOfLinks;
                res.FileSize = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
                return res;
            }
            catch { return res; }
            finally { CloseHandle(h); }
        }

        public static string FinalPath(string path)
        {
            IntPtr h = CreateFile(ToLongPath(path), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);   // FILE_FLAG_BACKUP_SEMANTICS
            if (h == new IntPtr(-1)) return null;
            try
            {
                var sb = new StringBuilder(1024);
                uint n = GetFinalPathNameByHandle(h, sb, 1024, 0);
                if (n == 0 || n >= 1024) return null;
                string s = sb.ToString();
                return s.StartsWith(@"\\?\") ? s.Substring(4) : s;
            }
            finally { CloseHandle(h); }
        }

        // ---- Loaded-module fallback for AccessDenied .dll/.pyd/.exe/.node files ----
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint desiredAccess, bool inherit, int pid);
        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool EnumProcessModulesEx(IntPtr hProcess, [Out] IntPtr[] lphModule, uint cb, out uint lpcbNeeded, uint dwFilterFlag);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetModuleFileNameEx(IntPtr hProcess, IntPtr hModule, StringBuilder lpBaseName, uint nSize);

        /// <summary>Returns paths of modules loaded in the given PID (read-only; empty if protected/inaccessible).</summary>
        public static System.Collections.Generic.List<string> LoadedModules(int pid)
        {
            var list = new System.Collections.Generic.List<string>();
            IntPtr h = OpenProcess(0x0400 | 0x0010, false, pid);   // PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
            if (h == IntPtr.Zero) return list;
            try
            {
                var mods = new IntPtr[1024];
                uint needed;
                if (!EnumProcessModulesEx(h, mods, (uint)(mods.Length * IntPtr.Size), out needed, 0x03)) return list;   // LIST_MODULES_ALL
                int count = (int)Math.Min(mods.Length, needed / (uint)IntPtr.Size);
                var sb = new StringBuilder(1024);
                for (int i = 0; i < count; i++)
                {
                    sb.Length = 0;
                    if (GetModuleFileNameEx(h, mods[i], sb, (uint)sb.Capacity) > 0)
                        list.Add(sb.ToString());
                }
            }
            catch { }
            finally { CloseHandle(h); }
            return list;
        }

        // ---- Working set trim & fast handle stat (VolumeIndex / USN delta sync) ----
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

        public static void TrimWorkingSet()
        {
            try { SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0); }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FILE_BASIC_INFO
        {
            public long CreationTime;
            public long LastAccessTime;
            public long LastWriteTime;
            public long ChangeTime;
            public uint FileAttributes;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FILE_STANDARD_INFO
        {
            public long AllocationSize;
            public long EndOfFile;
            public uint NumberOfLinks;
            public byte DeletePending;
            public byte Directory;
            public ushort Reserved;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandleEx(IntPtr hFile, int fileInformationClass, out FILE_BASIC_INFO info, uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandleEx(IntPtr hFile, int fileInformationClass, out FILE_STANDARD_INFO info, uint dwBufferSize);
    }
}
