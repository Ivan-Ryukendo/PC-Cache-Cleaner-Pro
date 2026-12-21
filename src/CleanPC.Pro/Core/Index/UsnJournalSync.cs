using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    public enum UsnSyncResult
    {
        Fresh,
        NoChanges,
        Updated,
        NeedsFullRebuild,
        Unavailable
    }

    internal struct UsnChangeRecord
    {
        public ulong Frn;
        public ulong ParentFrn;
        public uint Reason;
        public uint FileAttributes;
        public string FileName;
    }

    /// <summary>
    /// Pure user-mode NTFS USN Change Journal incremental sync for VolumeIndex.
    /// Keeps an already-built MFT index fresh in milliseconds without re-reading $MFT.
    /// </summary>
    internal static class UsnJournalSync
    {
        const uint GENERIC_READ = 0x80000000;
        const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

        const uint FSCTL_QUERY_USN_JOURNAL = 0x000900F4;
        const uint FSCTL_READ_USN_JOURNAL = 0x000900BB;

        internal const uint USN_REASON_DATA_OVERWRITE = 0x00000001;
        internal const uint USN_REASON_DATA_EXTEND = 0x00000002;
        internal const uint USN_REASON_DATA_TRUNCATION = 0x00000004;
        internal const uint USN_REASON_FILE_CREATE = 0x00000100;
        internal const uint USN_REASON_FILE_DELETE = 0x00000200;
        internal const uint USN_REASON_BASIC_INFO_CHANGE = 0x00008000;
        internal const uint USN_REASON_RENAME_NEW_NAME = 0x00002000;
        internal const uint USN_REASON_HARD_LINK_CHANGE = 0x00010000;
        internal const uint USN_REASON_CLOSE = 0x80000000;

        const uint FILE_ATTRIBUTE_HIDDEN = 0x02;
        const uint FILE_ATTRIBUTE_SYSTEM = 0x04;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x200;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const uint FILE_ATTRIBUTE_COMPRESSED = 0x800;
        const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
        const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
        const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;

        const int MaxUniqueFrns = 150000;
        static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct USN_JOURNAL_DATA_V0
        {
            public ulong UsnJournalID;
            public long FirstUsn;
            public long NextUsn;
            public long LowestValidUsn;
            public long MaxUsn;
            public ulong MaximumSize;
            public ulong AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct READ_USN_JOURNAL_DATA_V0
        {
            public long StartUsn;
            public uint ReasonMask;
            public uint ReturnOnlyOnClose;
            public ulong Timeout;
            public ulong BytesToWaitFor;
            public ulong UsnJournalID;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_ID_DESCRIPTOR
        {
            public uint dwSize;
            public int Type;
            public long FileId;
            public long Reserved;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize,
            out USN_JOURNAL_DATA_V0 lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, ref READ_USN_JOURNAL_DATA_V0 lpInBuffer, uint nInBufferSize,
            IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenFileById(IntPtr hVolumeHint, ref FILE_ID_DESCRIPTOR lpFileId,
            uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwFlagsAndAttributes);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr hObject);

        public static bool TryQueryCheckpoint(char driveLetter, out ulong journalId, out long nextUsn, out long firstUsn)
        {
            journalId = 0; nextUsn = 0; firstUsn = 0;
            string volPath = @"\\.\" + char.ToUpperInvariant(driveLetter) + ":";
            IntPtr hVol = CreateFileW(volPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hVol == INVALID_HANDLE || hVol == IntPtr.Zero) return false;
            try
            {
                USN_JOURNAL_DATA_V0 data;
                uint ret;
                if (!DeviceIoControl(hVol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0,
                    out data, (uint)Marshal.SizeOf(typeof(USN_JOURNAL_DATA_V0)), out ret, IntPtr.Zero))
                    return false;
                journalId = data.UsnJournalID;
                firstUsn = data.FirstUsn;
                nextUsn = data.NextUsn;
                return true;
            }
            catch { return false; }
            finally { CloseHandle(hVol); }
        }

        public static UsnSyncResult SyncDelta(VolumeIndex index, CancellationToken ct, bool forceCheck = false)
        {
            if (index == null || !index.IsMftBacked || !index.IsUsnSynced || index.DriveLetter == '\0')
                return UsnSyncResult.Unavailable;

            if (!forceCheck && !index.IsDirty && (DateTime.UtcNow - index.LastUsnSyncUtc) < TimeSpan.FromSeconds(2))
                return UsnSyncResult.Fresh;

            string volPath = @"\\.\" + index.DriveLetter + ":";
            IntPtr hVol = CreateFileW(volPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hVol == INVALID_HANDLE || hVol == IntPtr.Zero) return UsnSyncResult.Unavailable;

            IntPtr buf = IntPtr.Zero;
            try
            {
                USN_JOURNAL_DATA_V0 cur;
                uint ret;
                if (!DeviceIoControl(hVol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0,
                    out cur, (uint)Marshal.SizeOf(typeof(USN_JOURNAL_DATA_V0)), out ret, IntPtr.Zero))
                    return UsnSyncResult.Unavailable;

                if (cur.UsnJournalID != index.UsnJournalId || index.LastUsn < cur.FirstUsn)
                    return UsnSyncResult.NeedsFullRebuild;

                if (cur.NextUsn == index.LastUsn)
                {
                    index.LastUsnSyncUtc = DateTime.UtcNow;
                    index.IsDirty = false;
                    return UsnSyncResult.NoChanges;
                }

                const int bufSize = 512 * 1024;
                buf = Marshal.AllocHGlobal(bufSize);
                var managedCopy = new byte[bufSize];

                var readData = new READ_USN_JOURNAL_DATA_V0
                {
                    StartUsn = index.LastUsn,
                    ReasonMask = USN_REASON_DATA_OVERWRITE | USN_REASON_DATA_EXTEND | USN_REASON_DATA_TRUNCATION |
                                 USN_REASON_FILE_CREATE | USN_REASON_FILE_DELETE | USN_REASON_BASIC_INFO_CHANGE |
                                 USN_REASON_RENAME_NEW_NAME | USN_REASON_HARD_LINK_CHANGE | USN_REASON_CLOSE,
                    ReturnOnlyOnClose = 1,
                    Timeout = 0,
                    BytesToWaitFor = 0,
                    UsnJournalID = index.UsnJournalId
                };

                var latestByFrn = new Dictionary<ulong, UsnChangeRecord>(256);
                long endUsn = cur.NextUsn;
                int loops = 0;

                while (readData.StartUsn < endUsn && loops < 1000)
                {
                    ct.ThrowIfCancellationRequested();
                    loops++;
                    uint bytesReturned;
                    if (!DeviceIoControl(hVol, FSCTL_READ_USN_JOURNAL, ref readData,
                        (uint)Marshal.SizeOf(typeof(READ_USN_JOURNAL_DATA_V0)),
                        buf, (uint)bufSize, out bytesReturned, IntPtr.Zero))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == 38) break; // ERROR_HANDLE_EOF
                        if (err == 1181) return UsnSyncResult.NeedsFullRebuild; // ERROR_JOURNAL_ENTRY_DELETED
                        return UsnSyncResult.Unavailable;
                    }
                    if (bytesReturned <= 8) break;

                    Marshal.Copy(buf, managedCopy, 0, (int)bytesReturned);
                    long nextUsn;
                    var parsed = ParseUsnBuffer(managedCopy, (int)bytesReturned, out nextUsn);
                    for (int i = 0; i < parsed.Count; i++)
                    {
                        var rec = parsed[i];
                        UsnChangeRecord prev;
                        if (latestByFrn.TryGetValue(rec.Frn, out prev))
                        {
                            rec.Reason |= prev.Reason;
                            if (string.IsNullOrEmpty(rec.FileName)) rec.FileName = prev.FileName;
                            if (rec.ParentFrn == 0) rec.ParentFrn = prev.ParentFrn;
                        }
                        latestByFrn[rec.Frn] = rec;
                        if (latestByFrn.Count > MaxUniqueFrns) return UsnSyncResult.NeedsFullRebuild;
                    }
                    if (nextUsn <= readData.StartUsn) break;
                    readData.StartUsn = nextUsn;
                }

                if (latestByFrn.Count == 0)
                {
                    index.LastUsn = readData.StartUsn;
                    index.LastUsnSyncUtc = DateTime.UtcNow;
                    index.IsDirty = false;
                    return UsnSyncResult.NoChanges;
                }

                ApplyChanges(index, hVol, latestByFrn, ct);
                index.LastUsn = readData.StartUsn;
                index.LastUsnSyncUtc = DateTime.UtcNow;
                index.IsDirty = false;
                return UsnSyncResult.Updated;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Error("UsnJournalSync.SyncDelta", e);
                return UsnSyncResult.Unavailable;
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseHandle(hVol);
            }
        }

        internal static List<UsnChangeRecord> ParseUsnBuffer(byte[] buf, int bytesReturned, out long nextUsn)
        {
            var list = new List<UsnChangeRecord>();
            nextUsn = 0;
            if (buf == null || bytesReturned <= 8) return list;

            nextUsn = BitConverter.ToInt64(buf, 0);
            int offset = 8;
            while (offset + 60 <= bytesReturned)
            {
                uint recLen = BitConverter.ToUInt32(buf, offset);
                if (recLen < 60 || offset + recLen > bytesReturned) break;

                ushort major = BitConverter.ToUInt16(buf, offset + 4);
                if (major == 2)
                {
                    ulong frn = BitConverter.ToUInt64(buf, offset + 8) & 0x0000FFFFFFFFFFFFUL;
                    ulong parentFrn = BitConverter.ToUInt64(buf, offset + 16) & 0x0000FFFFFFFFFFFFUL;
                    uint reason = BitConverter.ToUInt32(buf, offset + 40);
                    uint attrs = BitConverter.ToUInt32(buf, offset + 52);
                    ushort fnLen = BitConverter.ToUInt16(buf, offset + 56);
                    ushort fnOff = BitConverter.ToUInt16(buf, offset + 58);
                    string name = "";
                    if (fnLen > 0 && fnOff >= 58 && offset + fnOff + fnLen <= offset + recLen)
                        name = Encoding.Unicode.GetString(buf, offset + fnOff, fnLen);

                    if (frn != 0)
                    {
                        list.Add(new UsnChangeRecord
                        {
                            Frn = frn,
                            ParentFrn = parentFrn,
                            Reason = reason,
                            FileAttributes = attrs,
                            FileName = name
                        });
                    }
                }
                offset += (int)recLen;
            }
            return list;
        }

        static void ApplyChanges(VolumeIndex index, IntPtr hVol, Dictionary<ulong, UsnChangeRecord> changes, CancellationToken ct)
        {
            int descSize = Marshal.SizeOf(typeof(FILE_ID_DESCRIPTOR));
            uint basicSize = (uint)Marshal.SizeOf(typeof(Native.FILE_BASIC_INFO));
            uint stdSize = (uint)Marshal.SizeOf(typeof(Native.FILE_STANDARD_INFO));

            lock (index.SyncRoot)
            {
                foreach (var kv in changes)
                {
                    ct.ThrowIfCancellationRequested();
                    var rec = kv.Value;
                    uint recNum32 = unchecked((uint)rec.Frn);
                    if (rec.Frn > uint.MaxValue) continue;

                    int existingIdx;
                    bool exists = index.MftMapTryGet(recNum32, out existingIdx) && !index.IsDeleted(existingIdx);

                    // 1. Deleted
                    if ((rec.Reason & USN_REASON_FILE_DELETE) != 0)
                    {
                        if (exists)
                        {
                            if (!index.IsDir(existingIdx))
                                index.ApplySingleFileDelete(existingIdx);
                            else
                            {
                                int parent = index.ParentIdx[existingIdx];
                                index.UnlinkChild(parent, existingIdx);
                                index.Flags[existingIdx] |= (byte)VolumeEntryFlags.IsDeleted;
                                index.MftMapRemove(recNum32);
                                index.PropagateDelta(parent, -index.LogicalSize[existingIdx], -index.AllocSize[existingIdx], -index.DirFileCount[existingIdx], -(1 + index.DirFolderCount[existingIdx]));
                                index.DirCount = Math.Max(0, index.DirCount - 1);
                            }
                        }
                        continue;
                    }

                    // 2. Rename / Move / Create / Modify -> query live stat via OpenFileById for accuracy
                    Native.FILE_BASIC_INFO bi;
                    Native.FILE_STANDARD_INFO si;
                    bool haveStat = TryStatById(hVol, rec.Frn, descSize, basicSize, stdSize, out bi, out si);
                    if (!haveStat) continue;

                    bool isDir = si.Directory != 0 || (bi.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
                    VolumeEntryFlags vf = AttrsToFlags(bi.FileAttributes, isDir);
                    uint modSec = VolumeIndex.FileTimeToUnixSec(bi.LastWriteTime);
                    uint createSec = VolumeIndex.FileTimeToUnixSec(bi.CreationTime);
                    long logical = isDir ? 0 : Math.Max(0, si.EndOfFile);
                    long alloc = isDir ? 0 : Math.Max(0, si.AllocationSize);
                    byte links = (byte)Math.Max(1, Math.Min(255, (int)si.NumberOfLinks));

                    int parentIdx;
                    bool hasParent = index.MftMapTryGet(unchecked((uint)rec.ParentFrn), out parentIdx) && index.IsDir(parentIdx) && !index.IsDeleted(parentIdx);

                    if (exists)
                    {
                        long oldLogical = index.LogicalSize[existingIdx];
                        long oldAlloc = index.AllocSize[existingIdx];
                        int oldParent = index.ParentIdx[existingIdx];

                        if (!isDir)
                        {
                            index.LogicalSize[existingIdx] = logical;
                            index.AllocSize[existingIdx] = alloc;
                            index.LinkCount[existingIdx] = links;
                        }
                        index.Flags[existingIdx] = (byte)vf;
                        index.ModTimeSec[existingIdx] = modSec;
                        index.CreateTimeSec[existingIdx] = createSec;

                        if (!string.IsNullOrEmpty(rec.FileName) && (rec.Reason & USN_REASON_RENAME_NEW_NAME) != 0)
                        {
                            uint nOff; ushort nLen;
                            index.AppendNameString(rec.FileName, out nOff, out nLen);
                            index.NameOffset[existingIdx] = nOff;
                            index.NameByteLen[existingIdx] = nLen;
                            if (!isDir) index.ExtId[existingIdx] = index.InternExtFromArena(nOff, nLen);
                        }

                        if (hasParent && parentIdx != oldParent && existingIdx != index.RootIdx)
                        {
                            index.UnlinkChild(oldParent, existingIdx);
                            index.LinkChild(parentIdx, existingIdx);
                            if (!isDir)
                            {
                                index.PropagateDelta(oldParent, -oldLogical, -oldAlloc, -1, 0);
                                index.PropagateDelta(parentIdx, logical, alloc, 1, 0);
                            }
                            else
                            {
                                int fc = index.DirFileCount[existingIdx];
                                int dc = 1 + index.DirFolderCount[existingIdx];
                                index.PropagateDelta(oldParent, -oldLogical, -oldAlloc, -fc, -dc);
                                index.PropagateDelta(parentIdx, oldLogical, oldAlloc, fc, dc);
                            }
                        }
                        else if (!isDir && (logical != oldLogical || alloc != oldAlloc))
                        {
                            index.PropagateDelta(oldParent, logical - oldLogical, alloc - oldAlloc, 0, 0);
                        }
                    }
                    else if (hasParent && !string.IsNullOrEmpty(rec.FileName))
                    {
                        uint nOff; ushort nLen;
                        index.AppendNameString(rec.FileName, out nOff, out nLen);
                        ushort extId = isDir ? (ushort)0 : index.InternExtFromArena(nOff, nLen);
                        int newIdx = index.AddEntry(parentIdx, nOff, nLen, extId, vf, links, modSec, createSec, recNum32, logical, alloc);
                        index.LinkChild(parentIdx, newIdx);
                        index.MftMapSet(recNum32, newIdx);
                        if (isDir)
                        {
                            index.DirCount++;
                            index.PropagateDelta(parentIdx, 0, 0, 0, 1);
                        }
                        else
                        {
                            index.FileCount++;
                            index.PropagateDelta(parentIdx, logical, alloc, 1, 0);
                        }
                    }
                }
            }
        }

        static bool TryStatById(IntPtr hVol, ulong frn, int descSize, uint basicSize, uint stdSize,
            out Native.FILE_BASIC_INFO bi, out Native.FILE_STANDARD_INFO si)
        {
            bi = new Native.FILE_BASIC_INFO();
            si = new Native.FILE_STANDARD_INFO();
            var desc = new FILE_ID_DESCRIPTOR { dwSize = (uint)descSize, Type = 0, FileId = unchecked((long)frn) };
            IntPtr hFile = OpenFileById(hVol, ref desc, 0, FILE_SHARE_ALL, IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT);
            if (hFile == INVALID_HANDLE || hFile == IntPtr.Zero) return false;
            try
            {
                if (!Native.GetFileInformationByHandleEx(hFile, 0, out bi, basicSize)) return false;
                if (!Native.GetFileInformationByHandleEx(hFile, 1, out si, stdSize)) return false;
                return si.DeletePending == 0;
            }
            catch { return false; }
            finally { CloseHandle(hFile); }
        }

        static VolumeEntryFlags AttrsToFlags(uint attrs, bool isDir)
        {
            VolumeEntryFlags vf = VolumeEntryFlags.None;
            if (isDir) vf |= VolumeEntryFlags.IsDir;
            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) vf |= VolumeEntryFlags.IsReparse;
            if ((attrs & FILE_ATTRIBUTE_SYSTEM) != 0) vf |= VolumeEntryFlags.IsSystem;
            if ((attrs & FILE_ATTRIBUTE_HIDDEN) != 0) vf |= VolumeEntryFlags.IsHidden;
            if ((attrs & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)) != 0)
                vf |= VolumeEntryFlags.IsOfflineOrCloud;
            if ((attrs & (FILE_ATTRIBUTE_COMPRESSED | FILE_ATTRIBUTE_SPARSE_FILE)) != 0)
                vf |= VolumeEntryFlags.IsCompOrSparse;
            return vf;
        }
    }
}
