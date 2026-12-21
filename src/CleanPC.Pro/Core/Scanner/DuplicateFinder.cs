using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CleanPC.Pro
{
    /// <summary>
    /// Finds duplicate files: group by size (via shared VolumeIndex when available), drop NTFS hardlinks
    /// (zero syscalls on MFT-backed indexes!), then parallel pooled partial hash (first+last 64 KB) + full SHA-256.
    /// Skips cloud-only/offline placeholders. Never selects anything.
    /// </summary>
    public static class DuplicateFinder
    {
        static readonly HashSet<string> Skip = new HashSet<string>(new[] {
            "windows", "program files", "program files (x86)", "programdata", "system volume information", "$recycle.bin", "recovery", "boot", "efi",
            "winsxs", "installer", "$winreagent", "config.msi", "msocache", "appdata", "$windows.~bt", "$windows.~ws", "windowsapps", ".git",
            "node_modules", "site-packages", "$sysreset", "steamapps", "saved games", "my games" }, StringComparer.OrdinalIgnoreCase);
        const int Chunk = 64 * 1024;
        const int FullBufSize = 256 * 1024;

        [ThreadStatic] static SHA256 _tlsSha;
        [ThreadStatic] static byte[] _tlsBuf;

        static SHA256 GetSha() { if (_tlsSha == null) _tlsSha = SHA256.Create(); _tlsSha.Initialize(); return _tlsSha; }
        static byte[] GetBuf(int size) { if (_tlsBuf == null || _tlsBuf.Length < size) _tlsBuf = new byte[size]; return _tlsBuf; }

        struct Candidate
        {
            public string Path;
            public char DriveLetter;
            public uint MftRecNum;
            public bool HasMftRec;
        }

        public static List<List<string>> Find(IList<string> drives, long minBytes, IProgress<string> prog, CancellationToken ct)
        {
            var roots = drives.Select(d => d + "\\").ToList();
            return FindIn(roots, minBytes, prog, ct);
        }

        /// <summary>Phase 1 only (read-only benchmark helper): returns count of size-collision groups.</summary>
        internal static int CountSizeCollisionGroups(IList<string> roots, long minBytes, CancellationToken ct)
        {
            var bySize = CollectCandidates(roots, minBytes, null, ct);
            int groups = 0;
            foreach (var kv in bySize) if (kv.Value.Count > 1) groups++;
            return groups;
        }

        static Dictionary<long, List<Candidate>> CollectCandidates(IList<string> roots, long minBytes, IProgress<string> prog, CancellationToken ct)
        {
            var bySize = new Dictionary<long, List<Candidate>>();
            bool hasExcl = CleanGuard.HasExclusions;
            int dirs = 0;

            foreach (var root in roots)
            {
                if (ct.IsCancellationRequested) return bySize;
                string norm = VolumeIndexCache.NormalizeRoot(root);
                if (VolumeIndexCache.IsDriveRoot(norm))
                {
                    VolumeIndex idx = null;
                    try { idx = VolumeIndexCache.GetOrBuild(norm, false, prog, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                    if (idx != null)
                    {
                        if (prog != null) prog.Report("Listing candidates on " + norm + " (from index)...");
                        CollectFromIndex(idx, minBytes, hasExcl, bySize, ct);
                        continue;
                    }
                }

                var st = new Stack<string>();
                st.Push(root);
                while (st.Count > 0)
                {
                    if (ct.IsCancellationRequested) return bySize;
                    string cur = st.Pop();
                    if ((++dirs & 255) == 0 && prog != null) prog.Report("Listing files: " + Fmt.Mid(cur, 70));
                    IEnumerable<FileSystemInfo> en;
                    try { en = new DirectoryInfo(cur).EnumerateFileSystemInfos(); } catch { continue; }
                    try
                    {
                        foreach (var fi in en)
                        {
                            try
                            {
                                if (CleanOps.IsReparse(fi)) continue;
                                if ((fi.Attributes & FileAttributes.Directory) != 0)
                                {
                                    if (Skip.Contains(fi.Name) || (hasExcl && CleanGuard.IsExcluded(fi.FullName))) continue;
                                    st.Push(fi.FullName);
                                }
                                else
                                {
                                    if ((fi.Attributes & (FileAttributes.System | FileAttributes.Offline)) != 0) continue;
                                    long len = ((FileInfo)fi).Length;
                                    if (len < minBytes || len == 0) continue;
                                    List<Candidate> l;
                                    if (!bySize.TryGetValue(len, out l)) bySize[len] = l = new List<Candidate>();
                                    l.Add(new Candidate { Path = fi.FullName });
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            return bySize;
        }

        static void CollectFromIndex(VolumeIndex idx, long minBytes, bool hasExcl, Dictionary<long, List<Candidate>> bySize, CancellationToken ct)
        {
            lock (idx.SyncRoot)
            {
                var stack = new Stack<int>(128);
                stack.Push(idx.RootIdx);
                bool hasMft = idx.IsMftBacked;
                char drv = idx.DriveLetter;

                while (stack.Count > 0)
                {
                    if (ct.IsCancellationRequested) return;
                    int d = stack.Pop();
                    int ch = idx.FirstChild[d];
                    while (ch >= 0)
                    {
                        byte f = idx.Flags[ch];
                        if ((f & (byte)(VolumeEntryFlags.IsDeleted | VolumeEntryFlags.IsReparse)) == 0)
                        {
                            if ((f & (byte)VolumeEntryFlags.IsDir) != 0)
                            {
                                if (!Skip.Contains(idx.GetName(ch)) && (!hasExcl || !CleanGuard.IsExcluded(idx.BuildPath(ch))))
                                    stack.Push(ch);
                            }
                            else if ((f & (byte)(VolumeEntryFlags.IsSystem | VolumeEntryFlags.IsOfflineOrCloud)) == 0)
                            {
                                long len = idx.LogicalSize[ch];
                                if (len >= minBytes && len > 0)
                                {
                                    string p = idx.BuildPath(ch);
                                    if (!hasExcl || !CleanGuard.IsExcluded(p))
                                    {
                                        List<Candidate> l;
                                        if (!bySize.TryGetValue(len, out l)) bySize[len] = l = new List<Candidate>(2);
                                        l.Add(new Candidate { Path = p, DriveLetter = drv, MftRecNum = idx.MftRecNum[ch], HasMftRec = hasMft });
                                    }
                                }
                            }
                        }
                        ch = idx.NextSibling[ch];
                    }
                }
            }
        }

        public static List<List<string>> FindIn(IList<string> roots, long minBytes, IProgress<string> prog, CancellationToken ct)
        {
            var bySize = CollectCandidates(roots, minBytes, prog, ct);
            if (ct.IsCancellationRequested) return new List<List<string>>();

            var collisionGroups = bySize.Where(k => k.Value.Count > 1).OrderByDescending(k => k.Key).ToList();
            var result = new ConcurrentBag<List<string>>();
            int total = collisionGroups.Count;
            int done = 0;

            var po = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 4)),
                CancellationToken = ct
            };

            try
            {
                Parallel.ForEach(collisionGroups, po, kv =>
                {
                    if (ct.IsCancellationRequested) return;
                    int n = Interlocked.Increment(ref done);
                    if (prog != null && (n % 5 == 0 || n == 1))
                        prog.Report("Comparing candidates " + n + "/" + total + " (" + Fmt.Size(kv.Key) + " each)");

                    // 1b) drop NTFS hardlinks pointing to the exact same inode (zero syscalls on MFT-backed indexes!)
                    var unique = new List<string>(kv.Value.Count);
                    var seenMft = new HashSet<ulong>();
                    var seenInodes = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < kv.Value.Count; i++)
                    {
                        var c = kv.Value[i];
                        if (c.HasMftRec && c.MftRecNum != 0)
                        {
                            ulong key = ((ulong)c.DriveLetter << 48) | c.MftRecNum;
                            if (!seenMft.Add(key)) continue;
                            unique.Add(c.Path);
                        }
                        else
                        {
                            var li = Native.GetFileLinkInfo(c.Path);
                            if (li.Valid)
                            {
                                string ik = li.VolumeSerial.ToString("X8") + ":" + li.FileIndex.ToString("X16");
                                if (!seenInodes.Add(ik)) continue;
                            }
                            unique.Add(c.Path);
                        }
                    }
                    if (unique.Count < 2) return;

                    // 2) partial hash (first + last 64 KB)
                    var byPart = new Dictionary<string, List<string>>();
                    for (int i = 0; i < unique.Count; i++)
                    {
                        if (ct.IsCancellationRequested) return;
                        string h = HashPartial(unique[i], kv.Key);
                        if (h == null) continue;
                        List<string> l;
                        if (!byPart.TryGetValue(h, out l)) byPart[h] = l = new List<string>(2);
                        l.Add(unique[i]);
                    }

                    // 3) full SHA-256
                    foreach (var pg in byPart.Values)
                    {
                        if (pg.Count < 2) continue;
                        var byFull = new Dictionary<string, List<string>>();
                        for (int i = 0; i < pg.Count; i++)
                        {
                            if (ct.IsCancellationRequested) return;
                            string h = HashFull(pg[i], ct);
                            if (h == null) continue;
                            List<string> l;
                            if (!byFull.TryGetValue(h, out l)) byFull[h] = l = new List<string>(2);
                            l.Add(pg[i]);
                        }
                        foreach (var g in byFull.Values)
                        {
                            if (g.Count > 1) result.Add(g);
                        }
                    }
                });
            }
            catch (OperationCanceledException) { }

            return result.ToList();
        }

        static string HashPartial(string p, long len)
        {
            try
            {
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk, FileOptions.SequentialScan))
                {
                    var sha = GetSha();
                    var buf = GetBuf(Chunk);
                    int r = fs.Read(buf, 0, Chunk);
                    if (r > 0) sha.TransformBlock(buf, 0, r, null, 0);
                    if (len > Chunk * 2)
                    {
                        fs.Seek(-Chunk, SeekOrigin.End);
                        r = fs.Read(buf, 0, Chunk);
                        if (r > 0) sha.TransformBlock(buf, 0, r, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return BitConverter.ToString(sha.Hash);
                }
            }
            catch { return null; }
        }

        public static string HashFull(string p, CancellationToken ct)
        {
            try
            {
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FullBufSize, FileOptions.SequentialScan))
                {
                    var sha = GetSha();
                    var buf = GetBuf(FullBufSize);
                    int r;
                    while ((r = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (ct.IsCancellationRequested) return null;
                        sha.TransformBlock(buf, 0, r, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            catch { return null; }
        }
    }
}
