using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CleanPC.Pro
{
    /// <summary>
    /// Parallel work-stealing Win32 FindFirstFileExW (FindExInfoBasic | FIND_FIRST_EX_LARGE_FETCH) builder
    /// populating the compact SoA VolumeIndex directly. Zero per-file CreateFileW hardlink calls.
    /// Used automatically for non-admin runs, non-NTFS volumes, and folder-rooted scans.
    /// </summary>
    internal static class Win32IndexBuilder
    {
        const int FindExInfoBasic = 1;
        const int FindExSearchNameMatch = 0;
        const int FIND_FIRST_EX_LARGE_FETCH = 2;
        const uint FILE_ATTRIBUTE_HIDDEN = 0x02;
        const uint FILE_ATTRIBUTE_SYSTEM = 0x04;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x200;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const uint FILE_ATTRIBUTE_COMPRESSED = 0x800;
        const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
        const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
        const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;
        static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public FILETIME ftCreationTime;
            public FILETIME ftLastAccessTime;
            public FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData,
            int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

        struct PendingEntry
        {
            public string Name;
            public VolumeEntryFlags Flags;
            public uint ModSec;
            public uint CreateSec;
            public long Logical;
            public long Alloc;
        }

        public static VolumeIndex Build(string normalizedRoot, IProgress<string> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            if (!Directory.Exists(normalizedRoot))
                throw new DirectoryNotFoundException("Folder not found: " + normalizedRoot);

            bool isDrive = normalizedRoot.Length == 3 && normalizedRoot[1] == ':' && normalizedRoot[2] == '\\';
            char driveLetter = isDrive ? char.ToUpperInvariant(normalizedRoot[0]) : '\0';

            var index = new VolumeIndex(isDrive ? 16384 : 1024)
            {
                DriveLetter = driveLetter,
                RootPath = normalizedRoot,
                IsMftBacked = false,
                IsUsnSynced = false,
                ScanMode = "Fast Win32 Scan"
            };

            uint rootOff; ushort rootLen;
            index.AppendNameString(normalizedRoot, out rootOff, out rootLen);
            index.RootIdx = index.AddEntry(-1, rootOff, rootLen, 0, VolumeEntryFlags.IsDir, 1, 0, 0, 0, 0, 0);

            var queue = new ConcurrentQueue<int>();
            queue.Enqueue(index.RootIdx);
            int pendingDirs = 1;
            int filesSeen = 0;
            int lastReport = 0;

            int workers = Math.Max(1, Math.Min(Environment.ProcessorCount, 3));
            var allDone = new ManualResetEventSlim(false);
            Exception firstErr = null;

            Action worker = () =>
            {
                var local = new List<PendingEntry>(32);
                var toEnqueue = new List<int>(8);
                while (!ct.IsCancellationRequested)
                {
                    int dirIdx;
                    if (!queue.TryDequeue(out dirIdx))
                    {
                        if (Volatile.Read(ref pendingDirs) == 0) { allDone.Set(); break; }
                        Thread.Sleep(1);
                        continue;
                    }

                    try
                    {
                        string curPath;
                        lock (index.SyncRoot) curPath = index.BuildPath(dirIdx);
                        string pattern = Native.ToLongPath(curPath.TrimEnd('\\') + @"\*");

                        local.Clear();
                        WIN32_FIND_DATAW fd;
                        IntPtr hFind = FindFirstFileExW(pattern, FindExInfoBasic, out fd, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                        if (hFind != INVALID_HANDLE && hFind != IntPtr.Zero)
                        {
                            try
                            {
                                do
                                {
                                    string name = fd.cFileName;
                                    if (string.IsNullOrEmpty(name) || name == "." || name == "..") continue;
                                    uint attrs = fd.dwFileAttributes;
                                    bool isDir = (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
                                    if (isDir && string.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase))
                                        continue;

                                    VolumeEntryFlags vf = VolumeEntryFlags.None;
                                    if (isDir) vf |= VolumeEntryFlags.IsDir;
                                    if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) vf |= VolumeEntryFlags.IsReparse;
                                    if ((attrs & FILE_ATTRIBUTE_SYSTEM) != 0) vf |= VolumeEntryFlags.IsSystem;
                                    if ((attrs & FILE_ATTRIBUTE_HIDDEN) != 0) vf |= VolumeEntryFlags.IsHidden;
                                    if ((attrs & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)) != 0)
                                        vf |= VolumeEntryFlags.IsOfflineOrCloud;
                                    if ((attrs & (FILE_ATTRIBUTE_COMPRESSED | FILE_ATTRIBUTE_SPARSE_FILE)) != 0)
                                        vf |= VolumeEntryFlags.IsCompOrSparse;

                                    long modFt = ((long)fd.ftLastWriteTime.dwHighDateTime << 32) | fd.ftLastWriteTime.dwLowDateTime;
                                    long crFt = ((long)fd.ftCreationTime.dwHighDateTime << 32) | fd.ftCreationTime.dwLowDateTime;
                                    long logical = 0, alloc = 0;
                                    if (!isDir && (vf & VolumeEntryFlags.IsReparse) == 0)
                                    {
                                        logical = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                                        alloc = logical;
                                        if ((vf & VolumeEntryFlags.IsCompOrSparse) != 0)
                                        {
                                            string full = (curPath.EndsWith("\\") ? curPath : curPath + "\\") + name;
                                            uint hi;
                                            uint lo = GetCompressedFileSizeW(Native.ToLongPath(full), out hi);
                                            if (!(lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0))
                                                alloc = ((long)hi << 32) | lo;
                                        }
                                    }

                                    local.Add(new PendingEntry
                                    {
                                        Name = name,
                                        Flags = vf,
                                        ModSec = VolumeIndex.FileTimeToUnixSec(modFt),
                                        CreateSec = VolumeIndex.FileTimeToUnixSec(crFt),
                                        Logical = logical,
                                        Alloc = alloc
                                    });
                                } while (FindNextFileW(hFind, out fd));
                            }
                            finally
                            {
                                FindClose(hFind);
                            }
                        }

                        if (local.Count > 0)
                        {
                            toEnqueue.Clear();
                            int localFiles = 0;
                            lock (index.SyncRoot)
                            {
                                for (int i = 0; i < local.Count; i++)
                                {
                                    var e = local[i];
                                    uint nOff; ushort nLen;
                                    index.AppendNameString(e.Name, out nOff, out nLen);
                                    bool isDir = (e.Flags & VolumeEntryFlags.IsDir) != 0;
                                    bool isRep = (e.Flags & VolumeEntryFlags.IsReparse) != 0;
                                    ushort extId = isDir ? (ushort)0 : index.InternExtFromArena(nOff, nLen);
                                    int childIdx = index.AddEntry(dirIdx, nOff, nLen, extId, e.Flags, 1, e.ModSec, e.CreateSec, 0, e.Logical, e.Alloc);
                                    index.LinkChild(dirIdx, childIdx);
                                    if (isDir && !isRep) toEnqueue.Add(childIdx);
                                    else if (!isDir) localFiles++;
                                }
                            }
                            if (toEnqueue.Count > 0)
                            {
                                Interlocked.Add(ref pendingDirs, toEnqueue.Count);
                                for (int i = 0; i < toEnqueue.Count; i++) queue.Enqueue(toEnqueue[i]);
                            }
                            if (localFiles > 0)
                            {
                                int totalF = Interlocked.Add(ref filesSeen, localFiles);
                                if (prog != null && totalF - Volatile.Read(ref lastReport) >= 15000)
                                {
                                    Volatile.Write(ref lastReport, totalF);
                                    prog.Report(string.Format("Scanning {0} ({1:N0} files)...", Fmt.Mid(curPath, 50), totalF));
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (firstErr == null) firstErr = ex;
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pendingDirs) == 0) allDone.Set();
                    }
                }
            };

            var tasks = new Task[workers];
            for (int i = 0; i < workers; i++) tasks[i] = Task.Run(worker);
            try { Task.WaitAll(tasks); }
            finally { allDone.Dispose(); }

            ct.ThrowIfCancellationRequested();
            if (index.Count == 0 && firstErr != null) throw firstErr;

            index.RecomputeAggregates();
            sw.Stop();
            index.ElapsedMs = sw.ElapsedMilliseconds;
            return index;
        }
    }
}
