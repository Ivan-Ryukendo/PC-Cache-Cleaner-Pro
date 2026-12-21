using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace CleanPC.Pro
{
    public struct SizeStats
    {
        public long LogicalBytes;
        public long UniqueBytes;
        public long ReclaimableBytes;
        public long SharedExternalBytes;
        public int HardlinkedFiles;
    }

    /// <summary>
    /// Reparse-point-safe sizing and deleting. Every delete entry point re-runs CleanGuard. Locked/denied entries are
    /// skipped and reported as "SKIP path: reason"; reparse points (junctions/symlinks) are never followed.
    /// </summary>
    public static class CleanOps
    {
        public static bool IsReparse(FileSystemInfo fi) { return (fi.Attributes & FileAttributes.ReparsePoint) != 0; }

        /// <summary>Size of a file or folder tree; never follows junctions/symlinks; skips user exclusions.</summary>
        public static long DirSize(string path, CancellationToken ct, Action<string> current)
        {
            return DirSizeEx(path, false, ct, current).LogicalBytes;
        }

        /// <summary>
        /// Reparse-safe folder/file size with optional NTFS hardlink accounting.
        /// When checkHardlinks is true, files sharing an inode inside the tree are counted once, and files whose
        /// total link count exceeds the links seen inside the tree are classified as SharedExternalBytes (0 freed by deleting here).
        /// </summary>
        public static SizeStats DirSizeEx(string path, bool checkHardlinks, CancellationToken ct, Action<string> current)
        {
            var warm = VolumeIndexCache.TryGetWarmForPath(path);
            if (warm != null)
            {
                bool allResolved;
                var fast = warm.MeasurePaths(new[] { path }, checkHardlinks, ct, out allResolved);
                if (allResolved) return fast;
            }
            var stats = new SizeStats();
            Dictionary<string, long[]> inodes = checkHardlinks ? new Dictionary<string, long[]>(StringComparer.Ordinal) : null;
            try
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    if (IsReparse(fi)) return stats;
                    long len = fi.Length;
                    stats.LogicalBytes = len;
                    stats.UniqueBytes = len;
                    if (checkHardlinks)
                    {
                        var info = Native.GetFileLinkInfo(path);
                        if (info.Valid && info.LinkCount > 1)
                        {
                            stats.HardlinkedFiles = 1;
                            stats.SharedExternalBytes = len;
                            return stats;
                        }
                    }
                    stats.ReclaimableBytes = len;
                    return stats;
                }
                if (!Directory.Exists(path)) return stats;
                if (IsReparse(new DirectoryInfo(path))) return stats;
                var st = new Stack<string>();
                st.Push(path);
                while (st.Count > 0)
                {
                    if (ct.IsCancellationRequested) break;
                    string d = st.Pop();
                    if (current != null) current(d);
                    try
                    {
                        foreach (FileSystemInfo fi in new DirectoryInfo(d).EnumerateFileSystemInfos())
                        {
                            try
                            {
                                if (IsReparse(fi)) continue;
                                if ((fi.Attributes & FileAttributes.Directory) != 0)
                                {
                                    if (!CleanGuard.IsExcluded(fi.FullName)) st.Push(fi.FullName);
                                }
                                else
                                {
                                    long len = ((FileInfo)fi).Length;
                                    stats.LogicalBytes += len;
                                    if (inodes != null)
                                    {
                                        var info = Native.GetFileLinkInfo(fi.FullName);
                                        if (info.Valid)
                                        {
                                            string key = info.VolumeSerial.ToString("X8") + ":" + info.FileIndex.ToString("X16");
                                            long[] rec;
                                            if (!inodes.TryGetValue(key, out rec))
                                            {
                                                inodes[key] = new long[] { info.FileSize > 0 ? info.FileSize : len, info.LinkCount, 1 };
                                                stats.UniqueBytes += info.FileSize > 0 ? info.FileSize : len;
                                            }
                                            else
                                            {
                                                rec[2]++;
                                                if (info.LinkCount > rec[1]) rec[1] = info.LinkCount;
                                            }
                                        }
                                        else
                                        {
                                            stats.UniqueBytes += len;
                                            stats.ReclaimableBytes += len;
                                        }
                                    }
                                    else
                                    {
                                        stats.UniqueBytes += len;
                                        stats.ReclaimableBytes += len;
                                    }
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    catch (Exception) { }
                }
                if (inodes != null)
                {
                    foreach (var rec in inodes.Values)
                    {
                        long sz = rec[0], totalLinks = rec[1], seen = rec[2];
                        if (totalLinks > 1) stats.HardlinkedFiles++;
                        if (totalLinks <= 1 || seen >= totalLinks) stats.ReclaimableBytes += sz;
                        else stats.SharedExternalBytes += sz;
                    }
                }
            }
            catch (Exception) { }
            return stats;
        }

        /// <summary>Measures multiple paths together so hardlinks spanning sibling paths of one target are counted accurately.</summary>
        public static SizeStats MultiSizeEx(IEnumerable<string> paths, bool checkHardlinks, CancellationToken ct, Action<string> current)
        {
            var pathList = paths as IList<string> ?? new List<string>(paths);
            if (pathList.Count == 0) return new SizeStats();
            if (pathList.Count > 0 && pathList[0] != null && pathList[0].Length >= 2 && pathList[0][1] == ':')
            {
                char drv = char.ToUpperInvariant(pathList[0][0]);
                bool sameDrive = true;
                for (int i = 1; i < pathList.Count; i++)
                {
                    if (string.IsNullOrEmpty(pathList[i]) || pathList[i].Length < 2 || pathList[i][1] != ':' || char.ToUpperInvariant(pathList[i][0]) != drv)
                    {
                        sameDrive = false;
                        break;
                    }
                }
                if (sameDrive)
                {
                    var warm = VolumeIndexCache.TryGetWarm(drv);
                    if (warm != null)
                    {
                        bool allResolved;
                        var fast = warm.MeasurePaths(pathList, checkHardlinks, ct, out allResolved);
                        if (allResolved) return fast;
                    }
                }
            }

            if (!checkHardlinks)
            {
                var tot = new SizeStats();
                foreach (var p in pathList)
                {
                    var s = DirSizeEx(p, false, ct, current);
                    tot.LogicalBytes += s.LogicalBytes;
                    tot.UniqueBytes += s.UniqueBytes;
                    tot.ReclaimableBytes += s.ReclaimableBytes;
                }
                return tot;
            }
            var stats = new SizeStats();
            var inodes = new Dictionary<string, long[]>(StringComparer.Ordinal);
            foreach (var p in pathList)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    if (File.Exists(p))
                    {
                        var fi = new FileInfo(p);
                        if (IsReparse(fi)) continue;
                        AddInodeFile(fi.FullName, fi.Length, inodes, ref stats);
                        continue;
                    }
                    if (!Directory.Exists(p) || IsReparse(new DirectoryInfo(p))) continue;
                    var st = new Stack<string>();
                    st.Push(p);
                    while (st.Count > 0)
                    {
                        if (ct.IsCancellationRequested) break;
                        string d = st.Pop();
                        if (current != null) current(d);
                        try
                        {
                            foreach (var fi in new DirectoryInfo(d).EnumerateFileSystemInfos())
                            {
                                try
                                {
                                    if (IsReparse(fi)) continue;
                                    if ((fi.Attributes & FileAttributes.Directory) != 0)
                                    {
                                        if (!CleanGuard.IsExcluded(fi.FullName)) st.Push(fi.FullName);
                                    }
                                    else AddInodeFile(fi.FullName, ((FileInfo)fi).Length, inodes, ref stats);
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            foreach (var rec in inodes.Values)
            {
                long sz = rec[0], totalLinks = rec[1], seen = rec[2];
                if (totalLinks > 1) stats.HardlinkedFiles++;
                if (totalLinks <= 1 || seen >= totalLinks) stats.ReclaimableBytes += sz;
                else stats.SharedExternalBytes += sz;
            }
            return stats;
        }

        static void AddInodeFile(string fullPath, long len, Dictionary<string, long[]> inodes, ref SizeStats stats)
        {
            stats.LogicalBytes += len;
            var info = Native.GetFileLinkInfo(fullPath);
            if (!info.Valid) { stats.UniqueBytes += len; stats.ReclaimableBytes += len; return; }
            string key = info.VolumeSerial.ToString("X8") + ":" + info.FileIndex.ToString("X16");
            long[] rec;
            long sz = info.FileSize > 0 ? info.FileSize : len;
            if (!inodes.TryGetValue(key, out rec)) { inodes[key] = new long[] { sz, info.LinkCount, 1 }; stats.UniqueBytes += sz; }
            else { rec[2]++; if (info.LinkCount > rec[1]) rec[1] = info.LinkCount; }
        }

        /// <summary>Deletes the CONTENTS of a folder and keeps the folder.</summary>
        public static long DeleteContents(string root, List<string> skips, bool checkHardlinks = false)
        {
            string why;
            if (!CleanGuard.Check(root, true, out why)) { skips.Add("BLOCKED " + root + ": " + why); return 0; }
            long freed = 0;
            try
            {
                var di = new DirectoryInfo(root);
                if (!di.Exists) return 0;
                if (IsReparse(di)) { skips.Add("SKIP " + root + ": reparse point (not followed)"); return 0; }
                foreach (FileSystemInfo k in di.GetFileSystemInfos()) freed += DeleteEntry(k, skips, checkHardlinks);
            }
            catch (Exception e) { skips.Add("SKIP " + root + ": " + e.Message); }
            VolumeIndexCache.MarkDirty(root);
            return freed;
        }

        /// <summary>Deletes one whole folder tree (old release folders, stale dev artifact folders).</summary>
        public static long DeleteTree(string path, List<string> skips, bool checkHardlinks = false)
        {
            string why;
            if (!CleanGuard.Check(path, true, out why)) { skips.Add("BLOCKED " + path + ": " + why); return 0; }
            long freed = DeleteContents(path, skips, checkHardlinks);
            try
            {
                var di = new DirectoryInfo(path);
                if (di.Exists && !IsReparse(di)) di.Delete(false);
            }
            catch (Exception e) { skips.Add("SKIP " + path + ": " + e.Message); }
            VolumeIndexCache.MarkDirty(path);
            return freed;
        }

        public static long DeleteFiles(IEnumerable<string> paths, List<string> skips, bool checkHardlinks = false)
        {
            long freed = 0;
            foreach (string p in paths)
            {
                string why;
                if (!CleanGuard.Check(p, false, out why)) { skips.Add("BLOCKED " + p + ": " + why); continue; }
                long len = 0;
                try
                {
                    var fi = new FileInfo(p);
                    if (!fi.Exists) continue;
                    if (IsReparse(fi)) { skips.Add("SKIP " + p + ": reparse point"); continue; }
                    len = fi.Length;
                    bool freesSpace = true;
                    if (checkHardlinks)
                    {
                        var info = Native.GetFileLinkInfo(p);
                        if (info.Valid && info.LinkCount > 1) freesSpace = false;
                    }
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes = FileAttributes.Normal;
                    fi.Delete();
                    VolumeIndexCache.MarkDirty(p);
                    if (freesSpace) freed += len;
                }
                catch (Exception e) { Skip.File(skips, p, e, len); }
            }
            return freed;
        }

        static long DeleteEntry(FileSystemInfo fi, List<string> skips, bool checkHardlinks)
        {
            long freed = 0;
            try
            {
                if (CleanGuard.IsExcluded(fi.FullName)) { skips.Add("SKIP " + fi.FullName + ": excluded by the user"); return 0; }
                if (IsReparse(fi))   // remove the link itself, never follow it
                {
                    if ((fi.Attributes & FileAttributes.Directory) != 0) ((DirectoryInfo)fi).Delete(false); else fi.Delete();
                    return 0;
                }
                if ((fi.Attributes & FileAttributes.Directory) != 0)
                {
                    var di = (DirectoryInfo)fi;
                    int before = skips.Count;
                    foreach (FileSystemInfo k in di.GetFileSystemInfos()) freed += DeleteEntry(k, skips, checkHardlinks);
                    try { di.Delete(false); } catch (Exception e) { if (skips.Count == before) skips.Add("SKIP " + fi.FullName + ": " + e.Message); }
                }
                else
                {
                    var f = (FileInfo)fi;
                    long len = 0;
                    try
                    {
                        len = f.Length;
                        bool freesSpace = true;
                        if (checkHardlinks)
                        {
                            var info = Native.GetFileLinkInfo(f.FullName);
                            if (info.Valid && info.LinkCount > 1) freesSpace = false;
                        }
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes = FileAttributes.Normal;
                        f.Delete();
                        if (freesSpace) freed += len;
                    }
                    catch (Exception e) { Skip.File(skips, fi.FullName, e, len); }
                }
            }
            catch (Exception e)
            {
                if (fi is DirectoryInfo) skips.Add("SKIP " + fi.FullName + ": " + e.Message);
                else Skip.File(skips, fi.FullName, e, 0);
            }
            return freed;
        }

        /// <summary>User-picked files (Large files / Duplicates): Recycle Bin ONLY, never permanent.</summary>
        public static string RecycleUserFile(string path)
        {
            string why;
            if (!CleanGuard.CheckUserFile(path, out why)) return "BLOCKED: " + why;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return "file no longer exists";
                if (IsReparse(fi)) return "reparse point (not touched)";
            }
            catch (Exception e) { return e.Message; }
            string err = Native.RecycleOne(path);
            if (err == null) VolumeIndexCache.MarkDirty(path);
            return err;
        }
    }
}
