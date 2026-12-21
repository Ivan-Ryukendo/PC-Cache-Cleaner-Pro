using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CleanPC.Pro
{
    /// <summary>
    /// High-throughput, double-buffered, parallel NTFS $MFT reader populating the compact SoA VolumeIndex directly.
    /// Captures a USN Change Journal checkpoint BEFORE reading $MFT, fixes extension-record ordering, reads
    /// HardLinkCount + secondary non-DOS $FILE_NAME parent aliases + $STANDARD_INFORMATION FileAttributes + $REPARSE_POINT.
    /// Zero unsafe code, zero third-party dependencies.
    /// </summary>
    internal static class MftIndexBuilder
    {
        const uint GENERIC_READ = 0x80000000;
        const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
        const uint OPEN_EXISTING = 3;
        const uint FILE_BEGIN = 0;
        const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
        const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;
        const uint FSCTL_GET_RETRIEVAL_POINTERS = 0x00090073;
        const int ERROR_MORE_DATA = 234;
        const int NTFS_USA_STRIDE = 512;
        const uint FILE_ATTRIBUTE_HIDDEN = 0x02;
        const uint FILE_ATTRIBUTE_SYSTEM = 0x04;
        const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x200;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const uint FILE_ATTRIBUTE_COMPRESSED = 0x800;
        const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
        const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
        const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;

        static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode,
            byte[] lpInBuffer, int nInBufferSize, byte[] lpOutBuffer, int nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(IntPtr hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        struct MftExtent
        {
            public long Lcn;
            public long ClusterCount;
        }

        struct RawRec
        {
            public ulong RecId;
            public ulong ParentId;
            public uint NameOff;
            public ushort NameLen;
            public byte LinkCount;
            public byte Flags;
            public byte HasName;
            public uint ModTimeSec;
            public uint CreateTimeSec;
            public long LogicalSize;
            public long AllocSize;
        }

        struct RawAlias
        {
            public ulong RecId;
            public ulong ParentId;
            public uint NameOff;
            public ushort NameLen;
        }

        struct ExtDataPatch
        {
            public ulong BaseRecId;
            public long LogicalSize;
            public long AllocatedSize;
        }

        struct ExtNamePatch
        {
            public ulong BaseRecId;
            public ulong ParentId;
            public uint NameOff;
            public ushort NameLen;
            public byte NameSpace;
        }

        sealed class MftChunk
        {
            public byte[] Buffer;
            public int ByteCount;
            public ulong StartRecId;
            public int RecordCount;
        }

        sealed class WorkerBatch
        {
            public readonly List<byte[]> NameSlabs = new List<byte[]>();
            public byte[] CurSlab;
            public int CurPos;
            public readonly List<RawRec> Recs = new List<RawRec>(16384);
            public readonly List<RawAlias> Aliases = new List<RawAlias>();
            public readonly List<ExtDataPatch> ExtData = new List<ExtDataPatch>();
            public readonly List<ExtNamePatch> ExtNames = new List<ExtNamePatch>();
            public long ValidHeaders;
            public long HardlinkExtras;
            byte[] _utf8Scratch;

            public WorkerBatch()
            {
                CurSlab = new byte[VolumeIndex.SlabSize];
                NameSlabs.Add(CurSlab);
            }

            public void AppendUtf16Name(byte[] src, int offset, int charCount, out uint nameOff, out ushort nameLen)
            {
                if (charCount <= 0) { nameOff = 0; nameLen = 0; return; }
                bool pureAscii = true;
                for (int i = 0; i < charCount; i++)
                {
                    int p = offset + (i << 1);
                    if (src[p + 1] != 0 || src[p] >= 0x80) { pureAscii = false; break; }
                }
                if (pureAscii)
                {
                    int len = Math.Min(charCount, 65535);
                    if (VolumeIndex.SlabSize - CurPos < len)
                    {
                        CurSlab = new byte[VolumeIndex.SlabSize];
                        CurPos = 0;
                        NameSlabs.Add(CurSlab);
                    }
                    int si = NameSlabs.Count - 1;
                    int pos = CurPos;
                    for (int i = 0; i < len; i++) CurSlab[pos + i] = src[offset + (i << 1)];
                    CurPos = pos + len;
                    nameOff = ((uint)si << 16) | (uint)pos;
                    nameLen = (ushort)len;
                }
                else
                {
                    int maxB = charCount * 3;
                    if (_utf8Scratch == null || _utf8Scratch.Length < maxB) _utf8Scratch = new byte[Math.Max(512, maxB)];
                    string s = Encoding.Unicode.GetString(src, offset, charCount << 1);
                    int written = Encoding.UTF8.GetBytes(s, 0, s.Length, _utf8Scratch, 0);
                    if (written > 65535) written = 65535;
                    if (VolumeIndex.SlabSize - CurPos < written)
                    {
                        CurSlab = new byte[VolumeIndex.SlabSize];
                        CurPos = 0;
                        NameSlabs.Add(CurSlab);
                    }
                    int si = NameSlabs.Count - 1;
                    int pos = CurPos;
                    Buffer.BlockCopy(_utf8Scratch, 0, CurSlab, pos, written);
                    CurPos = pos + written;
                    nameOff = ((uint)si << 16) | (uint)pos;
                    nameLen = (ushort)written;
                }
            }

            public byte[] GetSlab(uint nameOff) { return NameSlabs[(int)(nameOff >> 16)]; }
            public int GetPos(uint nameOff) { return (int)(nameOff & 0xFFFF); }
        }

        sealed class PagedRecMap
        {
            const int PageBits = 12;
            const int PageSize = 1 << PageBits;
            const int PageMask = PageSize - 1;
            const ulong MaxPagedRec = 16UL * 1024 * 1024; // 16.7M records -> 4096 pages max

            readonly int[][] _pages = new int[4096][];
            Dictionary<ulong, int> _overflow;

            public void Set(ulong recId, int idx)
            {
                if (recId < MaxPagedRec)
                {
                    int p = (int)(recId >> PageBits);
                    int[] page = _pages[p];
                    if (page == null)
                    {
                        page = new int[PageSize];
                        for (int i = 0; i < PageSize; i++) page[i] = -1;
                        _pages[p] = page;
                    }
                    page[(int)(recId & PageMask)] = idx;
                }
                else
                {
                    if (_overflow == null) _overflow = new Dictionary<ulong, int>();
                    _overflow[recId] = idx;
                }
            }

            public bool TryGet(ulong recId, out int idx)
            {
                if (recId < MaxPagedRec)
                {
                    int[] page = _pages[(int)(recId >> PageBits)];
                    if (page == null) { idx = -1; return false; }
                    int v = page[(int)(recId & PageMask)];
                    if (v >= 0) { idx = v; return true; }
                    idx = -1;
                    return false;
                }
                if (_overflow != null) return _overflow.TryGetValue(recId, out idx);
                idx = -1;
                return false;
            }
        }

        public static VolumeIndex Build(char driveLetter, IProgress<string> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            driveLetter = char.ToUpperInvariant(driveLetter);

            // Capture USN checkpoint BEFORE reading $MFT so concurrent writes during scan are caught afterward.
            ulong usnJournalId = 0;
            long usnStart = 0, usnFirst = 0;
            bool hasUsn = UsnJournalSync.TryQueryCheckpoint(driveLetter, out usnJournalId, out usnStart, out usnFirst);

            string volPath = @"\\.\" + driveLetter + ":";
            IntPtr hVol = CreateFileW(volPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (hVol == INVALID_HANDLE || hVol == IntPtr.Zero)
            {
                Log.Write("MftIndexBuilder: could not open " + volPath + " (err=" + Marshal.GetLastWin32Error() + ")");
                return null;
            }

            try
            {
                var volData = new byte[96];
                uint bytesRet;
                if (!DeviceIoControl(hVol, FSCTL_GET_NTFS_VOLUME_DATA, null, 0, volData, volData.Length, out bytesRet, IntPtr.Zero) || bytesRet < 96)
                {
                    Log.Write("MftIndexBuilder: FSCTL_GET_NTFS_VOLUME_DATA failed (err=" + Marshal.GetLastWin32Error() + ")");
                    return null;
                }

                uint bytesPerSector = ReadU32(volData, 40);
                uint bytesPerCluster = ReadU32(volData, 44);
                uint recordSizeU = ReadU32(volData, 48);
                long mftValidDataLength = ReadI64(volData, 56);
                long mftStartLcn = ReadI64(volData, 64);

                if (bytesPerSector < 512 || bytesPerCluster < bytesPerSector || bytesPerCluster > (64 * 1024 * 1024))
                    return null;
                if (recordSizeU < 512 || recordSizeU > 65536 || (recordSizeU % bytesPerSector) != 0)
                    return null;
                if (mftValidDataLength < recordSizeU || mftStartLcn < 0)
                    return null;

                int recordSize = (int)recordSizeU;
                var extents = GetMftExtents(driveLetter, hVol, mftStartLcn, bytesPerCluster, recordSize, mftValidDataLength);
                if (extents == null || extents.Count == 0) return null;

                // 4 MB aligned sequential chunks, double-buffered with bounded BlockingCollection
                int chunkBytes = 4 * 1024 * 1024;
                int align = (int)Math.Max((long)recordSize, Math.Min((long)bytesPerCluster, 16L * 1024 * 1024));
                if (chunkBytes < align) chunkBytes = align;
                chunkBytes = (chunkBytes / align) * align;
                if (chunkBytes <= 0) chunkBytes = recordSize;

                int workerCount = Math.Max(1, Math.Min(Environment.ProcessorCount, 4));
                var workQueue = new BlockingCollection<MftChunk>(3);
                var freePool = new ConcurrentBag<byte[]>();
                for (int i = 0; i < 4; i++) freePool.Add(new byte[chunkBytes]);

                var batches = new WorkerBatch[workerCount];
                for (int i = 0; i < workerCount; i++) batches[i] = new WorkerBatch();

                long totalEntriesParsed = 0;
                var workerTasks = new Task[workerCount];
                for (int wi = 0; wi < workerCount; wi++)
                {
                    var batch = batches[wi];
                    workerTasks[wi] = Task.Run(() =>
                    {
                        foreach (var ch in workQueue.GetConsumingEnumerable())
                        {
                            try
                            {
                                ParseChunk(ch.Buffer, ch.ByteCount, recordSize, ch.StartRecId, ch.RecordCount, driveLetter, batch);
                                Interlocked.Add(ref totalEntriesParsed, ch.RecordCount);
                            }
                            finally
                            {
                                if (ch.Buffer.Length == chunkBytes) freePool.Add(ch.Buffer);
                            }
                        }
                    });
                }

                // Reader loop: SetFilePointerEx ONCE per extent, stream sequentially
                ulong curRecId = 0;
                long bytesProcessed = 0;
                long lastReport = 0;
                long alignMask = bytesPerSector - 1;
                Exception readError = null;

                try
                {
                    for (int ei = 0; ei < extents.Count && bytesProcessed < mftValidDataLength; ei++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var ext = extents[ei];
                        if (ext.ClusterCount <= 0) continue;

                        long extBytes = ext.ClusterCount * (long)bytesPerCluster;
                        if (ext.Lcn < 0)
                        {
                            long skip = Math.Min(extBytes, mftValidDataLength - bytesProcessed);
                            curRecId += (ulong)(skip / recordSize);
                            bytesProcessed += skip;
                            continue;
                        }

                        long diskOffset = ext.Lcn * (long)bytesPerCluster;
                        long newPos;
                        if (!SetFilePointerEx(hVol, diskOffset, out newPos, FILE_BEGIN))
                        {
                            readError = new IOException("SetFilePointerEx failed");
                            break;
                        }

                        long remainingInExtent = Math.Min(extBytes, mftValidDataLength - bytesProcessed);
                        long readRemaining = (remainingInExtent + alignMask) & ~alignMask;

                        while (readRemaining > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            int toRead = (int)Math.Min(readRemaining, chunkBytes);
                            if (toRead < recordSize) break;
                            toRead = (toRead / (int)bytesPerSector) * (int)bytesPerSector;

                            byte[] buf;
                            if (!freePool.TryTake(out buf)) buf = new byte[chunkBytes];

                            uint actuallyRead;
                            if (!ReadFile(hVol, buf, (uint)toRead, out actuallyRead, IntPtr.Zero) || actuallyRead == 0)
                            {
                                freePool.Add(buf);
                                if (bytesProcessed == 0) readError = new IOException("ReadFile failed at start of MFT");
                                break;
                            }

                            int recsInChunk = (int)(actuallyRead / (uint)recordSize);
                            int validRecs = recsInChunk;
                            long maxMore = (mftValidDataLength - bytesProcessed) / recordSize;
                            if (validRecs > maxMore) validRecs = (int)Math.Max(0, maxMore);

                            if (validRecs > 0)
                            {
                                workQueue.Add(new MftChunk
                                {
                                    Buffer = buf,
                                    ByteCount = (int)actuallyRead,
                                    StartRecId = curRecId,
                                    RecordCount = validRecs
                                }, ct);
                            }
                            else
                            {
                                freePool.Add(buf);
                            }

                            curRecId += (ulong)recsInChunk;
                            bytesProcessed += (long)validRecs * recordSize;
                            readRemaining -= actuallyRead;

                            if (prog != null && (bytesProcessed - lastReport >= 64L * 1024 * 1024))
                            {
                                lastReport = bytesProcessed;
                                int pct = (int)Math.Min(99, bytesProcessed * 100 / Math.Max(1L, mftValidDataLength));
                                prog.Report(string.Format("Reading NTFS MFT on {0}: {1}%...", driveLetter, pct));
                            }
                        }
                    }
                }
                finally
                {
                    workQueue.CompleteAdding();
                    Task.WaitAll(workerTasks);
                    workQueue.Dispose();
                }

                if (readError != null) return null;
                ct.ThrowIfCancellationRequested();
                if (prog != null) prog.Report("Building compact index for " + driveLetter + @":\ ...");

                var index = FinalizeFromBatches(driveLetter, batches, ct);
                if (index == null) return null;

                index.IsMftBacked = true;
                index.ScanMode = "NTFS MFT";
                if (hasUsn)
                {
                    index.IsUsnSynced = true;
                    index.UsnJournalId = usnJournalId;
                    index.LastUsn = usnStart;
                    index.LastUsnSyncUtc = DateTime.MinValue;
                    try
                    {
                        var syncRes = UsnJournalSync.SyncDelta(index, ct, forceCheck: true);
                        if (syncRes == UsnSyncResult.Unavailable || syncRes == UsnSyncResult.NeedsFullRebuild)
                            index.IsUsnSynced = false;
                    }
                    catch { index.IsUsnSynced = false; }
                }

                sw.Stop();
                index.ElapsedMs = sw.ElapsedMilliseconds;
                return index;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Error("MftIndexBuilder.Build", e);
                return null;
            }
            finally
            {
                CloseHandle(hVol);
            }
        }

        /// <summary>Unit-testable entry point parsing synthetic MFT records without admin privileges.</summary>
        internal static VolumeIndex ParseSyntheticMftRecords(char driveLetter, byte[] rawRecords, int recordSize)
        {
            if (rawRecords == null || recordSize < 512 || rawRecords.Length < recordSize) return null;
            var batch = new WorkerBatch();
            int recCount = rawRecords.Length / recordSize;
            ParseChunk(rawRecords, rawRecords.Length, recordSize, 0, recCount, char.ToUpperInvariant(driveLetter), batch);
            var index = FinalizeFromBatches(char.ToUpperInvariant(driveLetter), new[] { batch }, CancellationToken.None);
            if (index != null)
            {
                index.IsMftBacked = true;
                index.ScanMode = "NTFS MFT (Synthetic)";
            }
            return index;
        }

        static void ParseChunk(byte[] buf, int byteCount, int recordSize, ulong startRecId, int recordCount, char driveLetter, WorkerBatch batch)
        {
            for (int r = 0; r < recordCount; r++)
            {
                int off = r * recordSize;
                if (off + recordSize > byteCount) break;
                ulong thisId = startRecId + (ulong)r;

                if (!ValidateAndFixupRecord(buf, off, recordSize)) continue;
                batch.ValidHeaders++;

                ushort mftFlags = ReadU16(buf, off + 22);
                if ((mftFlags & 0x01) == 0) continue; // Not in use
                bool isDir = (mftFlags & 0x02) != 0;

                // Skip NTFS metadata records except root directory (5)
                if (thisId < 16 && thisId != 5) continue;

                ushort hardLinkHeader = ReadU16(buf, off + 16);
                ulong baseRef = ReadU64(buf, off + 32) & 0x0000FFFFFFFFFFFFUL;

                ParsedAttrs pa;
                if (!ParseRecordAttrs(buf, off, recordSize, batch, out pa))
                    continue;

                if (baseRef != 0)
                {
                    if (pa.HasUnnamedData && pa.LowestVcn == 0)
                        batch.ExtData.Add(new ExtDataPatch { BaseRecId = baseRef, LogicalSize = pa.DataLogical, AllocatedSize = pa.DataAllocated });
                    if (pa.HasName)
                        batch.ExtNames.Add(new ExtNamePatch { BaseRecId = baseRef, ParentId = pa.ParentId, NameOff = pa.NameOff, NameLen = pa.NameLen, NameSpace = pa.NameSpace });
                    continue;
                }

                // Do NOT discard in-use base records missing $FILE_NAME yet — extension record patches may supply it!
                if (thisId == 5)
                {
                    isDir = true;
                    pa.HasName = true;
                    pa.ParentId = 5;
                }

                VolumeEntryFlags vf = VolumeEntryFlags.None;
                if (isDir) vf |= VolumeEntryFlags.IsDir;
                if (pa.IsReparse) vf |= VolumeEntryFlags.IsReparse;
                if ((pa.StdAttrs & FILE_ATTRIBUTE_SYSTEM) != 0) vf |= VolumeEntryFlags.IsSystem;
                if ((pa.StdAttrs & FILE_ATTRIBUTE_HIDDEN) != 0) vf |= VolumeEntryFlags.IsHidden;
                if ((pa.StdAttrs & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)) != 0)
                    vf |= VolumeEntryFlags.IsOfflineOrCloud;
                if ((pa.StdAttrs & (FILE_ATTRIBUTE_COMPRESSED | FILE_ATTRIBUTE_SPARSE_FILE)) != 0)
                    vf |= VolumeEntryFlags.IsCompOrSparse;

                byte links = (byte)Math.Max(1, Math.Min(255, hardLinkHeader > 0 ? (int)hardLinkHeader : 1));
                if (!isDir && pa.NonDosCount > 1) batch.HardlinkExtras += pa.NonDosCount - 1;

                uint modSec = VolumeIndex.FileTimeToUnixSec(pa.HasStdTimes ? pa.StdModTime : pa.NameModTime);
                uint createSec = VolumeIndex.FileTimeToUnixSec(pa.HasStdTimes ? pa.StdCreateTime : pa.NameCreateTime);

                batch.Recs.Add(new RawRec
                {
                    RecId = thisId,
                    ParentId = pa.ParentId,
                    NameOff = pa.NameOff,
                    NameLen = pa.NameLen,
                    LinkCount = links,
                    Flags = (byte)vf,
                    HasName = (byte)(pa.HasName ? 1 : 0),
                    ModTimeSec = modSec,
                    CreateTimeSec = createSec,
                    LogicalSize = isDir ? 0 : pa.DataLogical,
                    AllocSize = isDir ? 0 : pa.DataAllocated
                });
            }
        }

        struct ParsedAttrs
        {
            public bool HasName;
            public ulong ParentId;
            public uint NameOff;
            public ushort NameLen;
            public byte NameSpace;
            public int NonDosCount;
            public long NameModTime;
            public long NameCreateTime;
            public bool HasStdTimes;
            public long StdModTime;
            public long StdCreateTime;
            public uint StdAttrs;
            public bool IsReparse;
            public bool HasUnnamedData;
            public long LowestVcn;
            public long DataLogical;
            public long DataAllocated;
        }

        static int NamespaceRank(byte ns)
        {
            switch (ns)
            {
                case 3: return 4; // Win32 & DOS
                case 1: return 3; // Win32
                case 0: return 2; // POSIX
                default: return 1; // DOS 8.3
            }
        }

        static bool ParseRecordAttrs(byte[] buf, int offset, int recordSize, WorkerBatch batch, out ParsedAttrs pa)
        {
            pa = new ParsedAttrs();
            ushort firstAttr = ReadU16(buf, offset + 20);
            int recEnd = offset + recordSize;
            int pos = offset + firstAttr;
            if (firstAttr < 42 || pos >= recEnd) return false;

            int bestRank = 0;
            // Up to 8 non-DOS $FILE_NAME slots recorded on stack to pick primary + secondary hardlink aliases without string churn
            int fnCount = 0;
            int[] fnOffsets = null;
            byte[] fnLens = null;
            byte[] fnNs = null;
            ulong[] fnParents = null;
            long[] fnModTimes = null;
            long[] fnCreateTimes = null;
            int bestSlot = -1;

            // Single non-DOS fast path variables (avoids array alloc for 98% of files)
            int f0Off = 0; byte f0Len = 0, f0Ns = 0; ulong f0Parent = 0; long f0Mod = 0, f0Create = 0;
            bool hasF0 = false;

            while (pos + 8 <= recEnd)
            {
                uint attrType = ReadU32(buf, pos);
                if (attrType == 0xFFFFFFFF) break;
                uint attrLen = ReadU32(buf, pos + 4);
                if (attrLen < 16 || (long)pos + attrLen > recEnd) break;

                byte nonResident = buf[pos + 8];
                byte nameLen = buf[pos + 9];
                int attrEnd = pos + (int)attrLen;

                if (attrType == 0x10 && nonResident == 0 && pos + 24 <= attrEnd) // $STANDARD_INFORMATION
                {
                    uint cLen = ReadU32(buf, pos + 16);
                    ushort cOff = ReadU16(buf, pos + 20);
                    int sp = pos + cOff;
                    if (cLen >= 16 && sp + 16 <= attrEnd)
                    {
                        pa.StdCreateTime = ReadI64(buf, sp);
                        pa.StdModTime = ReadI64(buf, sp + 8);
                        pa.HasStdTimes = true;
                        if (cLen >= 36 && sp + 36 <= attrEnd)
                        {
                            pa.StdAttrs = ReadU32(buf, sp + 32);
                            if ((pa.StdAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) pa.IsReparse = true;
                        }
                    }
                }
                else if (attrType == 0x30 && nonResident == 0 && pos + 24 <= attrEnd) // $FILE_NAME
                {
                    uint cLen = ReadU32(buf, pos + 16);
                    ushort cOff = ReadU16(buf, pos + 20);
                    int fp = pos + cOff;
                    if (cLen >= 66 && fp + 66 <= attrEnd)
                    {
                        byte l = buf[fp + 64];
                        byte ns = buf[fp + 65];
                        if (fp + 66 + l * 2 <= attrEnd)
                        {
                            ulong pId = ReadU64(buf, fp) & 0x0000FFFFFFFFFFFFUL;
                            long cTime = ReadI64(buf, fp + 8);
                            long mTime = ReadI64(buf, fp + 16);
                            if (ns != 2) pa.NonDosCount++;
                            int rank = NamespaceRank(ns);

                            if (!hasF0)
                            {
                                hasF0 = true;
                                f0Off = fp + 66; f0Len = l; f0Ns = ns; f0Parent = pId; f0Mod = mTime; f0Create = cTime;
                                bestRank = rank;
                                bestSlot = 0;
                            }
                            else
                            {
                                if (fnOffsets == null)
                                {
                                    fnOffsets = new int[4]; fnLens = new byte[4]; fnNs = new byte[4];
                                    fnParents = new ulong[4]; fnModTimes = new long[4]; fnCreateTimes = new long[4];
                                    fnOffsets[0] = f0Off; fnLens[0] = f0Len; fnNs[0] = f0Ns;
                                    fnParents[0] = f0Parent; fnModTimes[0] = f0Mod; fnCreateTimes[0] = f0Create;
                                    fnCount = 1;
                                }
                                if (fnCount == fnOffsets.Length)
                                {
                                    int n = fnOffsets.Length * 2;
                                    Array.Resize(ref fnOffsets, n); Array.Resize(ref fnLens, n); Array.Resize(ref fnNs, n);
                                    Array.Resize(ref fnParents, n); Array.Resize(ref fnModTimes, n); Array.Resize(ref fnCreateTimes, n);
                                }
                                int slot = fnCount++;
                                fnOffsets[slot] = fp + 66; fnLens[slot] = l; fnNs[slot] = ns;
                                fnParents[slot] = pId; fnModTimes[slot] = mTime; fnCreateTimes[slot] = cTime;
                                if (rank > bestRank) { bestRank = rank; bestSlot = slot; }
                            }
                        }
                    }
                }
                else if (attrType == 0x80 && nameLen == 0) // Unnamed default $DATA stream
                {
                    if (nonResident == 0)
                    {
                        if (pos + 24 <= attrEnd)
                        {
                            pa.HasUnnamedData = true;
                            pa.LowestVcn = 0;
                            pa.DataLogical = ReadU32(buf, pos + 16);
                            pa.DataAllocated = 0;
                        }
                    }
                    else if (pos + 56 <= attrEnd)
                    {
                        long lowestVcn = ReadI64(buf, pos + 16);
                        if (lowestVcn == 0)
                        {
                            ushort attrFlags = ReadU16(buf, pos + 12);
                            long alloc = ReadI64(buf, pos + 40);
                            long data = ReadI64(buf, pos + 48);
                            if (alloc < 0) alloc = 0;
                            if (data < 0) data = 0;
                            if ((attrFlags & 0x8001) != 0 && pos + 72 <= attrEnd)
                            {
                                long comp = ReadI64(buf, pos + 64);
                                if (comp >= 0 && (alloc == 0 || comp <= alloc)) alloc = comp;
                            }
                            pa.HasUnnamedData = true;
                            pa.LowestVcn = 0;
                            pa.DataLogical = data;
                            pa.DataAllocated = alloc;
                        }
                    }
                }
                else if (attrType == 0xC0) // $REPARSE_POINT
                {
                    pa.IsReparse = true;
                }

                pos = attrEnd;
            }

            if (hasF0)
            {
                if (fnOffsets == null)
                {
                    uint nOff; ushort nLen;
                    batch.AppendUtf16Name(buf, f0Off, f0Len, out nOff, out nLen);
                    pa.HasName = true;
                    pa.ParentId = f0Parent;
                    pa.NameOff = nOff;
                    pa.NameLen = nLen;
                    pa.NameSpace = f0Ns;
                    pa.NameModTime = f0Mod;
                    pa.NameCreateTime = f0Create;
                }
                else
                {
                    uint priOff; ushort priLen;
                    batch.AppendUtf16Name(buf, fnOffsets[bestSlot], fnLens[bestSlot], out priOff, out priLen);
                    pa.HasName = true;
                    pa.ParentId = fnParents[bestSlot];
                    pa.NameOff = priOff;
                    pa.NameLen = priLen;
                    pa.NameSpace = fnNs[bestSlot];
                    pa.NameModTime = fnModTimes[bestSlot];
                    pa.NameCreateTime = fnCreateTimes[bestSlot];

                    // Record secondary non-DOS hardlink names (different parent or distinct non-DOS name) on base records only
                    if (pa.NonDosCount > 1)
                    {
                        ulong baseRec = ReadU64(buf, offset + 32) & 0x0000FFFFFFFFFFFFUL;
                        if (baseRec == 0)
                        {
                            ulong recSlotTag = (ulong)batch.Recs.Count;
                            for (int i = 0; i < fnCount; i++)
                            {
                                if (i == bestSlot || fnNs[i] == 2) continue;
                                uint aOff; ushort aLen;
                                batch.AppendUtf16Name(buf, fnOffsets[i], fnLens[i], out aOff, out aLen);
                                batch.Aliases.Add(new RawAlias
                                {
                                    RecId = recSlotTag,
                                    ParentId = fnParents[i],
                                    NameOff = aOff,
                                    NameLen = aLen
                                });
                            }
                        }
                    }
                }
            }

            return true;
        }

        static VolumeIndex FinalizeFromBatches(char driveLetter, WorkerBatch[] batches, CancellationToken ct)
        {
            long validHeaders = 0;
            int totalRecs = 0;
            long hardlinkExtras = 0;
            for (int i = 0; i < batches.Length; i++)
            {
                validHeaders += batches[i].ValidHeaders;
                totalRecs += batches[i].Recs.Count;
                hardlinkExtras += batches[i].HardlinkExtras;
            }
            if (validHeaders == 0 || totalRecs == 0) return null;

            var index = new VolumeIndex(totalRecs + 64)
            {
                DriveLetter = driveLetter,
                RootPath = driveLetter + @":\",
                HardlinkDedupedCount = hardlinkExtras
            };

            // Map record ID -> entry index in VolumeIndex using 2-level paged array (zero LOH Dictionary!)
            var recMap = new PagedRecMap();
            var rawParents = new ulong[totalRecs + 1];
            var batchEntryStart = new int[batches.Length];
            int rootEntryIdx = -1;

            // Pass 1: Add all entries into VolumeIndex, copying UTF-8 name bytes directly from worker slabs
            for (int bi = 0; bi < batches.Length; bi++)
            {
                ct.ThrowIfCancellationRequested();
                var batch = batches[bi];
                var recs = batch.Recs;
                batchEntryStart[bi] = index.Count;

                for (int ri = 0; ri < recs.Count; ri++)
                {
                    var r = recs[ri];
                    uint nameOff = 0;
                    ushort nameLen = 0;
                    ushort extId = 0;
                    bool isDir = (r.Flags & (byte)VolumeEntryFlags.IsDir) != 0;

                    if (r.RecId == 5)
                    {
                        index.AppendNameString(driveLetter + @":\", out nameOff, out nameLen);
                        isDir = true;
                        r.Flags |= (byte)VolumeEntryFlags.IsDir;
                    }
                    else if (r.HasName != 0 && r.NameLen > 0)
                    {
                        byte[] srcSlab = batch.GetSlab(r.NameOff);
                        int srcPos = batch.GetPos(r.NameOff);
                        index.AppendNameUtf8(srcSlab, srcPos, r.NameLen, out nameOff, out nameLen);
                        if (!isDir) extId = index.InternExtFromArena(nameOff, nameLen);
                    }

                    int idx = index.AddEntry(
                        -1, nameOff, nameLen, extId,
                        (VolumeEntryFlags)r.Flags,
                        r.LinkCount,
                        r.ModTimeSec,
                        r.CreateTimeSec,
                        unchecked((uint)r.RecId),
                        r.LogicalSize,
                        r.AllocSize);
                    if (r.RecId > uint.MaxValue)
                    {
                        if (index.HighMftRecs == null) index.HighMftRecs = new Dictionary<int, ulong>();
                        index.HighMftRecs[idx] = r.RecId;
                    }
                    rawParents[idx] = r.ParentId;
                    recMap.Set(r.RecId, idx);
                    if (r.RecId == 5) rootEntryIdx = idx;
                }
            }

            if (rootEntryIdx < 0) return null;
            index.RootIdx = rootEntryIdx;

            // Pass 2: Apply extension record $DATA and $FILE_NAME patches
            for (int bi = 0; bi < batches.Length; bi++)
            {
                var batch = batches[bi];
                for (int i = 0; i < batch.ExtData.Count; i++)
                {
                    var p = batch.ExtData[i];
                    int idx;
                    if (recMap.TryGet(p.BaseRecId, out idx) && !index.IsDir(idx))
                    {
                        if (p.LogicalSize > index.LogicalSize[idx] || p.AllocatedSize > index.AllocSize[idx])
                        {
                            index.LogicalSize[idx] = p.LogicalSize;
                            index.AllocSize[idx] = p.AllocatedSize;
                        }
                    }
                }
                for (int i = 0; i < batch.ExtNames.Count; i++)
                {
                    var p = batch.ExtNames[i];
                    int idx;
                    if (recMap.TryGet(p.BaseRecId, out idx) && index.NameByteLen[idx] == 0 && p.NameLen > 0)
                    {
                        uint nameOff; ushort nameLen;
                        byte[] srcSlab = batch.GetSlab(p.NameOff);
                        int srcPos = batch.GetPos(p.NameOff);
                        index.AppendNameUtf8(srcSlab, srcPos, p.NameLen, out nameOff, out nameLen);
                        index.NameOffset[idx] = nameOff;
                        index.NameByteLen[idx] = nameLen;
                        if (!index.IsDir(idx)) index.ExtId[idx] = index.InternExtFromArena(nameOff, nameLen);
                        rawParents[idx] = p.ParentId;
                    }
                }
            }

            // Pass 3: Link children to parents (skip entries with no name or unmapped parent)
            for (int i = 0; i < index.Count; i++)
            {
                if (i == rootEntryIdx) continue;
                if (index.NameByteLen[i] == 0)
                {
                    index.Flags[i] |= (byte)VolumeEntryFlags.IsDeleted;
                    continue;
                }
                int pIdx;
                if (!recMap.TryGet(rawParents[i], out pIdx)) continue;
                if (pIdx == i || !index.IsDir(pIdx)) continue;
                index.LinkChild(pIdx, i);
            }

            // Pass 4: Register secondary hardlink aliases
            for (int bi = 0; bi < batches.Length; bi++)
            {
                var batch = batches[bi];
                int baseIdx = batchEntryStart[bi];
                for (int ai = 0; ai < batch.Aliases.Count; ai++)
                {
                    var al = batch.Aliases[ai];
                    int priIdx = baseIdx + (int)al.RecId;
                    if (priIdx < 0 || priIdx >= index.Count || index.IsDir(priIdx) || index.IsDeleted(priIdx)) continue;
                    int pIdx;
                    if (!recMap.TryGet(al.ParentId, out pIdx) || !index.IsDir(pIdx)) continue;

                    uint aOff; ushort aLen;
                    byte[] srcSlab = batch.GetSlab(al.NameOff);
                    int srcPos = batch.GetPos(al.NameOff);
                    index.AppendNameUtf8(srcSlab, srcPos, al.NameLen, out aOff, out aLen);
                    index.AddHardlinkAlias(priIdx, pIdx, aOff, aLen);
                }
            }

            // Release worker buffers before aggregation
            for (int bi = 0; bi < batches.Length; bi++) batches[bi] = null;

            index.RecomputeAggregates();
            index.BuildMftMap();
            return index;
        }

        // ---- 3-tier $MFT extent discovery ----

        static List<MftExtent> GetMftExtents(char driveLetter, IntPtr hVol, long mftStartLcn, uint bytesPerCluster, int recordSize, long mftValidDataLength)
        {
            var list = TryGetRetrievalPointers(@"\\.\" + driveLetter + @":\$MFT");
            if (list != null && list.Count > 0) return list;

            list = TryReadMftRecord0Extents(hVol, mftStartLcn, bytesPerCluster, recordSize);
            if (list != null && list.Count > 0) return list;

            long totalClusters = (mftValidDataLength + bytesPerCluster - 1) / bytesPerCluster;
            if (totalClusters > 0 && mftStartLcn >= 0)
                return new List<MftExtent> { new MftExtent { Lcn = mftStartLcn, ClusterCount = totalClusters } };
            return null;
        }

        static List<MftExtent> TryGetRetrievalPointers(string mftPath)
        {
            IntPtr hMft = CreateFileW(mftPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hMft == INVALID_HANDLE || hMft == IntPtr.Zero) return null;
            try
            {
                var result = new List<MftExtent>();
                var inBuf = new byte[8];
                var outBuf = new byte[64 * 1024];
                long startVcn = 0;

                for (int iter = 0; iter < 1024; iter++)
                {
                    WriteI64(inBuf, 0, startVcn);
                    uint ret;
                    bool ok = DeviceIoControl(hMft, FSCTL_GET_RETRIEVAL_POINTERS, inBuf, inBuf.Length, outBuf, outBuf.Length, out ret, IntPtr.Zero);
                    int err = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && err != ERROR_MORE_DATA) return null;
                    if (ret < 16) return null;

                    uint count = ReadU32(outBuf, 0);
                    long curVcn = ReadI64(outBuf, 8);
                    int pos = 16;
                    for (uint i = 0; i < count && pos + 16 <= ret; i++)
                    {
                        long nextVcn = ReadI64(outBuf, pos);
                        long lcn = ReadI64(outBuf, pos + 8);
                        pos += 16;
                        long clusters = nextVcn - curVcn;
                        if (clusters > 0) result.Add(new MftExtent { Lcn = lcn, ClusterCount = clusters });
                        curVcn = nextVcn;
                    }
                    if (ok) break;
                    startVcn = curVcn;
                }
                return result.Count > 0 ? result : null;
            }
            catch { return null; }
            finally { CloseHandle(hMft); }
        }

        static List<MftExtent> TryReadMftRecord0Extents(IntPtr hVol, long mftStartLcn, uint bytesPerCluster, int recordSize)
        {
            try
            {
                var buf = new byte[recordSize];
                long off = mftStartLcn * (long)bytesPerCluster;
                long newPos;
                if (!SetFilePointerEx(hVol, off, out newPos, FILE_BEGIN)) return null;
                uint read;
                if (!ReadFile(hVol, buf, (uint)recordSize, out read, IntPtr.Zero) || read < recordSize) return null;
                if (!ValidateAndFixupRecord(buf, 0, recordSize)) return null;

                int firstAttr = ReadU16(buf, 20);
                int pos = firstAttr;
                while (pos + 8 <= recordSize)
                {
                    uint attrType = ReadU32(buf, pos);
                    if (attrType == 0xFFFFFFFF) break;
                    uint attrLen = ReadU32(buf, pos + 4);
                    if (attrLen < 16 || (long)pos + attrLen > recordSize) break;
                    byte nonRes = buf[pos + 8];
                    byte nameLen = buf[pos + 9];
                    if (attrType == 0x80 && nameLen == 0 && nonRes != 0 && pos + 40 <= pos + attrLen)
                    {
                        int runOff = ReadU16(buf, pos + 32);
                        int p = pos + runOff;
                        int end = pos + (int)attrLen;
                        long curLcn = 0;
                        var extents = new List<MftExtent>();
                        while (p < end)
                        {
                            byte hdr = buf[p++];
                            if (hdr == 0) break;
                            int lenBytes = hdr & 0x0F;
                            int offBytes = (hdr >> 4) & 0x0F;
                            if (lenBytes == 0 || lenBytes > 8 || offBytes > 8 || p + lenBytes + offBytes > end) break;
                            long count = (long)ReadUnsignedLE(buf, p, lenBytes);
                            p += lenBytes;
                            if (offBytes == 0)
                            {
                                if (count > 0) extents.Add(new MftExtent { Lcn = -1, ClusterCount = count });
                            }
                            else
                            {
                                curLcn += ReadSignedLE(buf, p, offBytes);
                                p += offBytes;
                                if (count > 0) extents.Add(new MftExtent { Lcn = curLcn, ClusterCount = count });
                            }
                        }
                        return extents.Count > 0 ? extents : null;
                    }
                    pos += (int)attrLen;
                }
            }
            catch { }
            return null;
        }

        internal static bool ValidateAndFixupRecord(byte[] buf, int offset, int recordSize)
        {
            if (offset + 48 > buf.Length) return false;
            if (buf[offset] != (byte)'F' || buf[offset + 1] != (byte)'I' || buf[offset + 2] != (byte)'L' || buf[offset + 3] != (byte)'E')
                return false;

            ushort usaOffset = ReadU16(buf, offset + 4);
            ushort usaCount = ReadU16(buf, offset + 6);
            int maxSectors = recordSize / NTFS_USA_STRIDE;
            if (usaCount < 2 || usaOffset < 42 || usaOffset + usaCount * 2 > recordSize || usaCount - 1 > maxSectors)
                return false;

            ushort usn = ReadU16(buf, offset + usaOffset);
            for (int i = 1; i < usaCount; i++)
            {
                int fixPos = offset + i * NTFS_USA_STRIDE - 2;
                if (ReadU16(buf, fixPos) != usn) return false;
                int srcPos = offset + usaOffset + i * 2;
                buf[fixPos] = buf[srcPos];
                buf[fixPos + 1] = buf[srcPos + 1];
            }
            return true;
        }

        static ushort ReadU16(byte[] b, int o) { return (ushort)(b[o] | (b[o + 1] << 8)); }
        static uint ReadU32(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
        static ulong ReadU64(byte[] b, int o) { return ((ulong)ReadU32(b, o + 4) << 32) | ReadU32(b, o); }
        static long ReadI64(byte[] b, int o) { return unchecked((long)ReadU64(b, o)); }
        static void WriteI64(byte[] b, int o, long v)
        {
            ulong u = unchecked((ulong)v);
            for (int i = 0; i < 8; i++) b[o + i] = (byte)((u >> (i * 8)) & 0xFF);
        }
        static ulong ReadUnsignedLE(byte[] b, int o, int len)
        {
            ulong v = 0;
            for (int i = 0; i < len; i++) v |= ((ulong)b[o + i]) << (i * 8);
            return v;
        }
        static long ReadSignedLE(byte[] b, int o, int len)
        {
            ulong v = ReadUnsignedLE(b, o, len);
            if (len > 0 && len < 8 && (b[o + len - 1] & 0x80) != 0)
                v |= ~((1UL << (len * 8)) - 1UL);
            return unchecked((long)v);
        }
    }
}
