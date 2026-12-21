using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    public static class DiskBenchGuard
    {
        const long SafetyHeadroomBytes = 2L << 30; // 2 GiB

        public static bool CheckDrive(string driveLetter, long testSizeBytes, out string why)
        {
            why = "";
            if (testSizeBytes <= 0)
            {
                why = "Test size must be greater than zero.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(driveLetter))
            {
                why = "Select a local fixed drive first.";
                return false;
            }

            string clean = driveLetter.Trim();
            char ch = char.ToUpperInvariant(clean[0]);
            if (ch < 'A' || ch > 'Z')
            {
                why = "Invalid drive letter: " + driveLetter;
                return false;
            }
            string root = ch + @":\";

            try
            {
                var info = new DriveInfo(root);
                if (!info.IsReady)
                {
                    why = "Drive " + ch + ": is not ready.";
                    return false;
                }
                if (info.DriveType != DriveType.Fixed)
                {
                    why = "Only fixed local drives can be benchmarked (" + ch + ": is " + info.DriveType + ").";
                    return false;
                }
                if (testSizeBytes > (long.MaxValue - SafetyHeadroomBytes) / 3L)
                {
                    why = "Requested test size is too large.";
                    return false;
                }

                long required = testSizeBytes * 3L + SafetyHeadroomBytes;
                long avail = info.AvailableFreeSpace;
                if (avail < required)
                {
                    why = "Not enough free space on " + ch + ":. Requires at least " + Fmt.Size(required) +
                          " free (3x test size + 2 GB safety buffer); " + Fmt.Size(avail) + " available.";
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                why = "Cannot inspect drive " + ch + ": (" + e.Message + ").";
                return false;
            }
        }
    }

    public class BenchRow : ObservableObject
    {
        public string TestName { get; set; }
        public string Description { get; set; }
        public double ReadMBs { get; set; }
        public double WriteMBs { get; set; }
        public double ReadIops { get; set; }
        public double WriteIops { get; set; }
        public string ReadText { get; set; }
        public string WriteText { get; set; }
        public string ReadIopsText { get; set; }
        public string WriteIopsText { get; set; }

        double _readBarPct;
        public double ReadBarPct { get { return _readBarPct; } set { Set(ref _readBarPct, value); } }

        double _writeBarPct;
        public double WriteBarPct { get { return _writeBarPct; } set { Set(ref _writeBarPct, value); } }

        public BenchRow()
        {
            TestName = "";
            Description = "";
            ReadText = "—";
            WriteText = "—";
            ReadIopsText = "—";
            WriteIopsText = "—";
        }
    }

    /// <summary>CrystalDiskMark-style unbuffered Win32 disk benchmark. Always cleans up its temporary file.</summary>
    public static class DiskBenchmark
    {
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint CREATE_ALWAYS = 2;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
        const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        const int ERROR_IO_PENDING = 997;
        const uint WAIT_OBJECT_0 = 0;
        const uint WAIT_TIMEOUT = 258;
        const int PageAlign = 4096;

        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct OVERLAPPED
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public uint OffsetLow;
            public uint OffsetHigh;
            public IntPtr hEvent;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(
            IntPtr hFile,
            IntPtr lpBuffer,
            uint nNumberOfBytesToWrite,
            out uint lpNumberOfBytesWritten,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(
            IntPtr hFile,
            IntPtr lpBuffer,
            uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(
            IntPtr hFile,
            long liDistanceToMove,
            out long lpNewFilePointer,
            uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateEvent(
            IntPtr lpEventAttributes,
            bool bManualReset,
            bool bInitialState,
            string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ResetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForMultipleObjects(
            uint nCount,
            IntPtr[] lpHandles,
            bool bWaitAll,
            uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetOverlappedResult(
            IntPtr hFile,
            IntPtr lpOverlapped,
            out uint lpNumberOfBytesTransferred,
            bool bWait);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CancelIo(IntPtr hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        class AlignedBuffer : IDisposable
        {
            public IntPtr Raw { get; private set; }
            public IntPtr Ptr { get; private set; }
            public int Size { get; private set; }

            public AlignedBuffer(int size)
            {
                Size = size;
                Raw = Marshal.AllocHGlobal(size + PageAlign);
                long aligned = (Raw.ToInt64() + (PageAlign - 1)) & ~(long)(PageAlign - 1);
                Ptr = new IntPtr(aligned);
            }

            public void FillPseudoRandom(uint seed)
            {
                byte[] tmp = new byte[Size];
                uint x = seed == 0 ? 0x9E3779B9u : seed;
                for (int i = 0; i < Size; i += 4)
                {
                    x ^= x << 13;
                    x ^= x >> 17;
                    x ^= x << 5;
                    uint v = x == 0 ? 0xA5A55A5Au : x;
                    int rem = Size - i;
                    if (rem >= 4)
                    {
                        tmp[i] = (byte)v;
                        tmp[i + 1] = (byte)(v >> 8);
                        tmp[i + 2] = (byte)(v >> 16);
                        tmp[i + 3] = (byte)(v >> 24);
                    }
                    else
                    {
                        for (int j = 0; j < rem; j++) tmp[i + j] = (byte)(v >> (j * 8));
                    }
                }
                Marshal.Copy(tmp, 0, Ptr, Size);
            }

            public void Dispose()
            {
                if (Raw != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(Raw);
                    Raw = IntPtr.Zero;
                    Ptr = IntPtr.Zero;
                }
            }
        }

        struct PhaseMetric
        {
            public double MBs;
            public double Iops;
        }

        public static List<BenchRow> RunOnDrive(string driveLetter, long testSizeBytes, int passes, IProgress<string> prog, CancellationToken ct)
        {
            string why;
            if (!DiskBenchGuard.CheckDrive(driveLetter, testSizeBytes, out why))
                throw new InvalidOperationException(why);

            string root = char.ToUpperInvariant(driveLetter.Trim()[0]) + @":\";
            return RunInFolder(root, testSizeBytes, passes, false, prog, ct);
        }

        public static List<BenchRow> RunInFolder(string folder, long testSizeBytes, int passes, bool bypassSpaceGuard, IProgress<string> prog, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Target folder is empty.", "folder");
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

            if (!bypassSpaceGuard)
            {
                string root = Path.GetPathRoot(Path.GetFullPath(folder));
                string why;
                if (!DiskBenchGuard.CheckDrive(root, testSizeBytes, out why))
                    throw new InvalidOperationException(why);
            }

            passes = Math.Max(1, Math.Min(10, passes));
            long alignedTotal = AlignTotalSize(testSizeBytes);
            int seqBlock = (int)Math.Min(1024 * 1024, alignedTotal);
            seqBlock = Math.Max(PageAlign, (seqBlock / PageAlign) * PageAlign);
            alignedTotal = Math.Max(seqBlock, (alignedTotal / seqBlock) * seqBlock);
            long numSeqBlocks = alignedTotal / seqBlock;
            long num4kBlocks = alignedTotal / PageAlign;

            int seqQ8 = (int)Math.Max(1, Math.Min(8, numSeqBlocks));
            int rndQ32 = (int)Math.Max(1, Math.Min(32, num4kBlocks));
            long rndQ32Ops = Math.Max(1, Math.Min(num4kBlocks, 2048));
            long rndQ1Ops = Math.Max(1, Math.Min(num4kBlocks, 1024));

            string tempPath = Path.Combine(folder, "CleanPC-Pro-Bench-" + Guid.NewGuid().ToString("N") + ".tmp");
            var rng = new Random(Environment.TickCount ^ 0x51A7BEEF);

            double[] rdMB = new double[4];
            double[] wrMB = new double[4];
            double[] rdIo = new double[4];
            double[] wrIo = new double[4];

            try
            {
                using (var seqWriteBuf = new AlignedBuffer(seqBlock))
                using (var seqReadBuf = new AlignedBuffer(seqBlock))
                using (var rndWriteBuf = new AlignedBuffer(PageAlign))
                using (var rndReadBuf = new AlignedBuffer(PageAlign))
                {
                    seqWriteBuf.FillPseudoRandom(0x13579BDFu);
                    rndWriteBuf.FillPseudoRandom(0x2468ACE1u);

                    long[] seqOffsets = new long[numSeqBlocks];
                    for (long i = 0; i < numSeqBlocks; i++) seqOffsets[i] = i * seqBlock;

                    for (int p = 1; p <= passes; p++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string pfx = passes > 1 ? ("Pass " + p + "/" + passes + ": ") : "";

                        // 1. SEQ1M Q8T1 (also creates/populates temp file for subsequent reads)
                        Report(prog, pfx + "SEQ1M Q8T1 write...");
                        var s8w = RunOverlapped(tempPath, true, seqBlock, seqOffsets, seqQ8, seqWriteBuf.Ptr, p == 1, 0, ct);
                        ct.ThrowIfCancellationRequested();

                        Report(prog, pfx + "SEQ1M Q8T1 read...");
                        var s8r = RunOverlapped(tempPath, false, seqBlock, seqOffsets, seqQ8, IntPtr.Zero, false, 0, ct);
                        ct.ThrowIfCancellationRequested();

                        wrMB[0] += s8w.MBs; wrIo[0] += s8w.Iops;
                        rdMB[0] += s8r.MBs; rdIo[0] += s8r.Iops;

                        // 2. SEQ1M Q1T1
                        Report(prog, pfx + "SEQ1M Q1T1 write...");
                        var s1w = RunSync(tempPath, true, seqBlock, seqOffsets, seqWriteBuf.Ptr, 0, ct);
                        ct.ThrowIfCancellationRequested();

                        Report(prog, pfx + "SEQ1M Q1T1 read...");
                        var s1r = RunSync(tempPath, false, seqBlock, seqOffsets, seqReadBuf.Ptr, 0, ct);
                        ct.ThrowIfCancellationRequested();

                        wrMB[1] += s1w.MBs; wrIo[1] += s1w.Iops;
                        rdMB[1] += s1r.MBs; rdIo[1] += s1r.Iops;

                        // Precompute 4K-aligned random offsets
                        long[] rnd32Offsets = BuildRandomOffsets(num4kBlocks, rndQ32Ops, rng);
                        long[] rnd1Offsets = BuildRandomOffsets(num4kBlocks, rndQ1Ops, rng);

                        // 3. RND4K Q32T1
                        Report(prog, pfx + "RND4K Q32T1 write...");
                        var r32w = RunOverlapped(tempPath, true, PageAlign, rnd32Offsets, rndQ32, rndWriteBuf.Ptr, false, 15000, ct);
                        ct.ThrowIfCancellationRequested();

                        Report(prog, pfx + "RND4K Q32T1 read...");
                        var r32r = RunOverlapped(tempPath, false, PageAlign, rnd32Offsets, rndQ32, IntPtr.Zero, false, 15000, ct);
                        ct.ThrowIfCancellationRequested();

                        wrMB[2] += r32w.MBs; wrIo[2] += r32w.Iops;
                        rdMB[2] += r32r.MBs; rdIo[2] += r32r.Iops;

                        // 4. RND4K Q1T1
                        Report(prog, pfx + "RND4K Q1T1 write...");
                        var r1w = RunSync(tempPath, true, PageAlign, rnd1Offsets, rndWriteBuf.Ptr, 15000, ct);
                        ct.ThrowIfCancellationRequested();

                        Report(prog, pfx + "RND4K Q1T1 read...");
                        var r1r = RunSync(tempPath, false, PageAlign, rnd1Offsets, rndReadBuf.Ptr, 15000, ct);
                        ct.ThrowIfCancellationRequested();

                        wrMB[3] += r1w.MBs; wrIo[3] += r1w.Iops;
                        rdMB[3] += r1r.MBs; rdIo[3] += r1r.Iops;
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception e) { Log.Error("DiskBenchmark cleanup " + tempPath, e); }
            }

            var ci = CultureInfo.CurrentCulture;
            string[] names = { "SEQ1M Q8T1", "SEQ1M Q1T1", "RND4K Q32T1", "RND4K Q1T1" };
            string[] descs =
            {
                "Sequential 1 MB blocks, queue depth " + seqQ8 + " (large copies & game loads)",
                "Sequential 1 MB blocks, queue depth 1 (single-stream throughput)",
                "Random 4 KB blocks, queue depth " + rndQ32 + " (multitasking & NVMe latency scaling)",
                "Random 4 KB blocks, queue depth 1 (OS boot & app responsiveness)"
            };

            var rows = new List<BenchRow>(4);
            double maxMB = 0.0;
            for (int i = 0; i < 4; i++)
            {
                double rMb = rdMB[i] / passes;
                double wMb = wrMB[i] / passes;
                double rIo = rdIo[i] / passes;
                double wIo = wrIo[i] / passes;
                if (rMb > maxMB) maxMB = rMb;
                if (wMb > maxMB) maxMB = wMb;

                rows.Add(new BenchRow
                {
                    TestName = names[i],
                    Description = descs[i],
                    ReadMBs = rMb,
                    WriteMBs = wMb,
                    ReadIops = rIo,
                    WriteIops = wIo,
                    ReadText = rMb.ToString("N1", ci) + " MB/s",
                    WriteText = wMb.ToString("N1", ci) + " MB/s",
                    ReadIopsText = rIo.ToString("N0", ci) + " IOPS",
                    WriteIopsText = wIo.ToString("N0", ci) + " IOPS"
                });
            }

            if (maxMB > 0)
            {
                foreach (var r in rows)
                {
                    r.ReadBarPct = r.ReadMBs > 0 ? Math.Max(2.0, Math.Min(100.0, (r.ReadMBs / maxMB) * 100.0)) : 0.0;
                    r.WriteBarPct = r.WriteMBs > 0 ? Math.Max(2.0, Math.Min(100.0, (r.WriteMBs / maxMB) * 100.0)) : 0.0;
                }
            }

            Report(prog, "Benchmark complete. Temporary file deleted.");
            return rows;
        }

        public static string FormatSummaryText(string driveLabel, long testSizeBytes, int passes, IList<BenchRow> rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine(AppInfo.Name + " — Disk Speed Benchmark");
            sb.AppendLine("Drive: " + (driveLabel ?? "—") + "   Test Size: " + Fmt.Size(testSizeBytes) + "   Passes: " + passes);
            sb.AppendLine("Date: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "   Mode: Unbuffered Direct I/O");
            sb.AppendLine(new string('-', 76));
            sb.AppendFormat("{0,-14} {1,14} {2,14} {3,14} {4,14}", "Test", "Read MB/s", "Write MB/s", "Read IOPS", "Write IOPS");
            sb.AppendLine();
            sb.AppendLine(new string('-', 76));
            if (rows != null)
            {
                foreach (var r in rows)
                {
                    sb.AppendFormat("{0,-14} {1,14} {2,14} {3,14} {4,14}",
                        r.TestName, r.ReadText, r.WriteText, r.ReadIopsText, r.WriteIopsText);
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        static PhaseMetric RunSync(string path, bool isWrite, int blockSize, long[] offsets, IntPtr buffer, long softTimeLimitMs, CancellationToken ct)
        {
            uint access = isWrite ? GENERIC_WRITE : GENERIC_READ;
            uint flags = FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH;
            IntPtr h = CreateFile(path, access, 0, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
            if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to open benchmark file for sync I/O.");

            try
            {
                long completed = 0;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < offsets.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    long newPos;
                    if (!SetFilePointerEx(h, offsets[i], out newPos, 0))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetFilePointerEx failed.");

                    uint xfer;
                    bool ok = isWrite
                        ? WriteFile(h, buffer, (uint)blockSize, out xfer, IntPtr.Zero)
                        : ReadFile(h, buffer, (uint)blockSize, out xfer, IntPtr.Zero);
                    if (!ok || xfer != (uint)blockSize)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), (isWrite ? "WriteFile" : "ReadFile") + " failed.");

                    completed++;
                    if (softTimeLimitMs > 0 && completed >= 128 && sw.ElapsedMilliseconds >= softTimeLimitMs) break;
                }
                sw.Stop();
                return ComputeMetric(completed, blockSize, sw.Elapsed.TotalSeconds);
            }
            finally
            {
                CloseHandle(h);
            }
        }

        static PhaseMetric RunOverlapped(
            string path,
            bool isWrite,
            int blockSize,
            long[] offsets,
            int queueDepth,
            IntPtr sharedWritePtr,
            bool createNew,
            long softTimeLimitMs,
            CancellationToken ct)
        {
            int q = Math.Max(1, Math.Min(queueDepth, offsets.Length));
            uint access = isWrite ? GENERIC_WRITE : GENERIC_READ;
            uint disposition = createNew ? CREATE_ALWAYS : OPEN_EXISTING;
            uint flags = FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH | FILE_FLAG_OVERLAPPED;

            IntPtr h = CreateFile(path, access, 0, IntPtr.Zero, disposition, flags, IntPtr.Zero);
            if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to open benchmark file for overlapped I/O.");

            int ovSize = Marshal.SizeOf(typeof(OVERLAPPED));
            IntPtr ovBase = Marshal.AllocHGlobal(ovSize * q);
            var events = new IntPtr[q];
            var readBufs = isWrite ? null : new AlignedBuffer[q];
            var inFlight = new bool[q];
            var activeEvents = new IntPtr[q];
            var activeSlots = new int[q];
            bool cancelled = false;
            Exception pendingErr = null;
            long completed = 0;
            var sw = new Stopwatch();

            try
            {
                byte[] zero = new byte[ovSize * q];
                Marshal.Copy(zero, 0, ovBase, zero.Length);

                for (int i = 0; i < q; i++)
                {
                    events[i] = CreateEvent(IntPtr.Zero, true, false, null);
                    if (events[i] == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateEvent failed.");
                    if (!isWrite) readBufs[i] = new AlignedBuffer(blockSize);
                }

                int nextIndex = 0;
                sw.Start();

                // Fill queue initially
                for (int slot = 0; slot < q && nextIndex < offsets.Length; slot++)
                {
                    if (SubmitOverlapped(h, isWrite, slot, offsets[nextIndex++], blockSize,
                        isWrite ? sharedWritePtr : readBufs[slot].Ptr, ovBase, ovSize, events[slot]))
                    {
                        inFlight[slot] = true;
                    }
                    else
                    {
                        completed++;
                    }
                }

                while (true)
                {
                    bool stopSubmitting = (softTimeLimitMs > 0 && completed >= 256 && sw.ElapsedMilliseconds >= softTimeLimitMs);
                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    // Keep queue topped up with any free slots
                    if (!stopSubmitting)
                    {
                        for (int slot = 0; slot < q && nextIndex < offsets.Length; slot++)
                        {
                            if (inFlight[slot]) continue;
                            if (SubmitOverlapped(h, isWrite, slot, offsets[nextIndex++], blockSize,
                                isWrite ? sharedWritePtr : readBufs[slot].Ptr, ovBase, ovSize, events[slot]))
                            {
                                inFlight[slot] = true;
                            }
                            else
                            {
                                completed++;
                            }
                        }
                    }

                    int activeCount = 0;
                    for (int slot = 0; slot < q; slot++)
                    {
                        if (!inFlight[slot]) continue;
                        activeEvents[activeCount] = events[slot];
                        activeSlots[activeCount] = slot;
                        activeCount++;
                    }

                    if (activeCount == 0)
                    {
                        if (stopSubmitting || nextIndex >= offsets.Length) break;
                        continue;
                    }

                    uint wait = WaitForMultipleObjects((uint)activeCount, activeEvents, false, 1000);
                    if (wait == WAIT_TIMEOUT)
                    {
                        if (ct.IsCancellationRequested) { cancelled = true; break; }
                        continue;
                    }
                    if (wait >= WAIT_OBJECT_0 && wait < WAIT_OBJECT_0 + (uint)activeCount)
                    {
                        int doneSlot = activeSlots[(int)(wait - WAIT_OBJECT_0)];
                        IntPtr ovPtr = new IntPtr(ovBase.ToInt64() + (doneSlot * ovSize));
                        uint xfer;
                        if (!GetOverlappedResult(h, ovPtr, out xfer, true) || xfer != (uint)blockSize)
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetOverlappedResult failed.");

                        ResetEvent(events[doneSlot]);
                        inFlight[doneSlot] = false;
                        completed++;
                    }
                    else
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForMultipleObjects failed.");
                    }
                }

                sw.Stop();
            }
            catch (Exception ex)
            {
                pendingErr = ex;
            }
            finally
            {
                // Always drain any pending kernel I/O BEFORE freeing unmanaged OVERLAPPED or buffer memory.
                bool anyPending = false;
                for (int i = 0; i < q; i++) { if (inFlight[i]) { anyPending = true; break; } }
                if (anyPending)
                {
                    try { CancelIo(h); } catch { }
                    for (int i = 0; i < q; i++)
                    {
                        if (!inFlight[i]) continue;
                        try
                        {
                            IntPtr ovPtr = new IntPtr(ovBase.ToInt64() + (i * ovSize));
                            uint xfer;
                            GetOverlappedResult(h, ovPtr, out xfer, true);
                        }
                        catch { }
                        inFlight[i] = false;
                    }
                }

                CloseHandle(h);
                for (int i = 0; i < q; i++)
                {
                    if (events[i] != IntPtr.Zero) CloseHandle(events[i]);
                    if (readBufs != null && readBufs[i] != null) readBufs[i].Dispose();
                }
                Marshal.FreeHGlobal(ovBase);
            }

            if (cancelled) ct.ThrowIfCancellationRequested();
            if (pendingErr != null) throw pendingErr;
            return ComputeMetric(completed, blockSize, sw.Elapsed.TotalSeconds);
        }

        static bool SubmitOverlapped(IntPtr h, bool isWrite, int slot, long offset, int blockSize, IntPtr buffer, IntPtr ovBase, int ovSize, IntPtr hEvent)
        {
            ResetEvent(hEvent);
            IntPtr ovPtr = new IntPtr(ovBase.ToInt64() + (slot * ovSize));
            var ov = new OVERLAPPED
            {
                OffsetLow = (uint)((ulong)offset & 0xFFFFFFFFUL),
                OffsetHigh = (uint)((ulong)offset >> 32),
                hEvent = hEvent
            };
            Marshal.StructureToPtr(ov, ovPtr, false);

            uint dummy;
            bool ok = isWrite
                ? WriteFile(h, buffer, (uint)blockSize, out dummy, ovPtr)
                : ReadFile(h, buffer, (uint)blockSize, out dummy, ovPtr);
            if (ok) return false; // Completed synchronously

            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_IO_PENDING) return true; // In flight asynchronously
            throw new Win32Exception(err, (isWrite ? "Overlapped WriteFile" : "Overlapped ReadFile") + " failed.");
        }

        static long AlignTotalSize(long requested)
        {
            if (requested < PageAlign) return PageAlign;
            return (requested / PageAlign) * PageAlign;
        }

        static long[] BuildRandomOffsets(long num4kBlocks, long count, Random rng)
        {
            var offsets = new long[count];
            for (long i = 0; i < count; i++)
            {
                long blockIdx = (long)(rng.NextDouble() * num4kBlocks);
                if (blockIdx >= num4kBlocks) blockIdx = num4kBlocks - 1;
                offsets[i] = blockIdx * PageAlign;
            }
            return offsets;
        }

        static PhaseMetric ComputeMetric(long ops, int blockSize, double seconds)
        {
            if (seconds <= 0.00001) seconds = 0.00001;
            double totalBytes = (double)ops * blockSize;
            return new PhaseMetric
            {
                MBs = (totalBytes / 1048576.0) / seconds,
                Iops = ops / seconds
            };
        }

        static void Report(IProgress<string> prog, string msg)
        {
            if (prog != null) prog.Report(msg);
        }
    }
}
