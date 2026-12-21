using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;

namespace CleanPC.Pro
{
    /// <summary>
    /// Bounded, zero-disk-storage singleton cache of compact VolumeIndex instances ("Scan Once, Query Everywhere").
    /// Coalesces concurrent builds per drive, keeps at most 2 drives / ~150 MB soft cap (LRU),
    /// evicts idle unpinned drives after 10 minutes, and trims working set on release.
    /// </summary>
    public static class VolumeIndexCache
    {
        const int MaxCachedVolumes = 2;
        const long SoftMemoryCapBytes = 150L * 1024 * 1024;
        static readonly TimeSpan IdleTtl = TimeSpan.FromMinutes(10);
        static readonly TimeSpan NonUsnStaleTtl = TimeSpan.FromMinutes(5);

        static readonly object Gate = new object();
        static readonly Dictionary<char, VolumeIndex> Cache = new Dictionary<char, VolumeIndex>();
        static readonly Dictionary<char, Task<VolumeIndex>> InFlight = new Dictionary<char, Task<VolumeIndex>>();
        static readonly HashSet<char> Pinned = new HashSet<char>();
        static readonly Timer EvictionTimer = new Timer(OnEvictionTick, null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));

        public static int CachedCount
        {
            get { lock (Gate) return Cache.Count; }
        }

        public static long TotalEstimatedBytes
        {
            get
            {
                lock (Gate)
                {
                    long sum = 0;
                    foreach (var idx in Cache.Values) sum += idx.EstimateMemoryBytes();
                    return sum;
                }
            }
        }

        public static void PinDrive(char driveLetter)
        {
            if (driveLetter == '\0') return;
            lock (Gate) Pinned.Add(char.ToUpperInvariant(driveLetter));
        }

        public static void UnpinDrive(char driveLetter)
        {
            if (driveLetter == '\0') return;
            lock (Gate) Pinned.Remove(char.ToUpperInvariant(driveLetter));
        }

        public static void UnpinAll()
        {
            lock (Gate) Pinned.Clear();
        }

        public static VolumeIndex TryGetWarm(char driveLetter)
        {
            if (driveLetter == '\0') return null;
            char key = char.ToUpperInvariant(driveLetter);
            lock (Gate)
            {
                VolumeIndex idx;
                if (Cache.TryGetValue(key, out idx))
                {
                    idx.LastAccessedUtc = DateTime.UtcNow;
                    return idx;
                }
                return null;
            }
        }

        public static VolumeIndex TryGetWarmForPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':') return null;
            return TryGetWarm(char.ToUpperInvariant(path[0]));
        }

        public static void MarkDirty(string pathOrDrive)
        {
            if (string.IsNullOrEmpty(pathOrDrive) || pathOrDrive.Length < 2 || pathOrDrive[1] != ':') return;
            char key = char.ToUpperInvariant(pathOrDrive[0]);
            lock (Gate)
            {
                VolumeIndex idx;
                if (Cache.TryGetValue(key, out idx)) idx.IsDirty = true;
            }
        }

        public static bool IsDriveRoot(string p)
        {
            return p != null && p.Length == 3 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z')) && p[1] == ':' && p[2] == '\\';
        }

        public static bool IsFixedNtfsDrive(char letter)
        {
            try
            {
                var di = new DriveInfo(letter.ToString());
                return di.IsReady && di.DriveType == DriveType.Fixed &&
                       string.Equals(di.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string NormalizeRoot(string p)
        {
            string s = (p ?? "").Trim().Replace('/', '\\');
            if (s.Length == 2 && s[1] == ':') return char.ToUpperInvariant(s[0]) + @":\";
            if (s.Length == 3 && s[1] == ':' && s[2] == '\\') return char.ToUpperInvariant(s[0]) + @":\";
            try { s = Path.GetFullPath(s).TrimEnd('\\'); } catch { s = s.TrimEnd('\\'); }
            if (s.Length == 2 && s[1] == ':') return s + "\\";
            return s;
        }

        /// <summary>
        /// Gets a cached VolumeIndex (syncing via USN if MFT-backed) or builds it once (coalescing concurrent callers).
        /// For non-drive custom folders, builds a fresh uncached VolumeIndex via Win32IndexBuilder.
        /// </summary>
        public static VolumeIndex GetOrBuild(string driveOrRoot, bool forceFullRebuild, IProgress<string> prog, CancellationToken ct)
        {
            string norm = NormalizeRoot(driveOrRoot);
            if (!IsDriveRoot(norm))
                return Win32IndexBuilder.Build(norm, prog, ct);

            char key = char.ToUpperInvariant(norm[0]);
            VolumeIndex existing = null;
            Task<VolumeIndex> running = null;

            lock (Gate)
            {
                if (!forceFullRebuild && Cache.TryGetValue(key, out existing))
                {
                    existing.LastAccessedUtc = DateTime.UtcNow;
                }
                else if (InFlight.TryGetValue(key, out running))
                {
                    // Another caller is already building this drive — await it!
                }
            }

            if (existing != null)
            {
                if (existing.IsUsnSynced)
                {
                    var sync = UsnJournalSync.SyncDelta(existing, ct);
                    if (sync != UsnSyncResult.NeedsFullRebuild) return existing;
                }
                else if (!existing.IsDirty && (DateTime.UtcNow - existing.BuiltUtc) < NonUsnStaleTtl)
                {
                    return existing;
                }
                // Fall through to rebuild
            }

            if (running != null && !forceFullRebuild)
            {
                try { return running.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            TaskCompletionSource<VolumeIndex> tcs = null;
            lock (Gate)
            {
                if (!forceFullRebuild && InFlight.TryGetValue(key, out running))
                {
                    // Race lost — reuse
                }
                else
                {
                    tcs = new TaskCompletionSource<VolumeIndex>();
                    InFlight[key] = tcs.Task;
                }
            }

            if (tcs == null)
                return running.GetAwaiter().GetResult();

            try
            {
                VolumeIndex built = null;
                if (AppInfo.IsAdmin && IsFixedNtfsDrive(key))
                {
                    if (prog != null) prog.Report("Reading NTFS Master File Table on " + key + ": ...");
                    built = MftIndexBuilder.Build(key, prog, ct);
                    if (built == null && prog != null)
                        prog.Report("MFT unavailable; falling back to fast Win32 scan on " + norm + " ...");
                }
                if (built == null)
                    built = Win32IndexBuilder.Build(norm, prog, ct);

                built.LastAccessedUtc = DateTime.UtcNow;
                lock (Gate)
                {
                    Cache[key] = built;
                    EnforceBoundsLocked(key);
                }
                tcs.SetResult(built);
                return built;
            }
            catch (Exception e)
            {
                tcs.SetException(e);
                throw;
            }
            finally
            {
                lock (Gate)
                {
                    Task<VolumeIndex> cur;
                    if (InFlight.TryGetValue(key, out cur) && cur == tcs.Task)
                        InFlight.Remove(key);
                }
            }
        }

        public static void ReleaseDrive(char driveLetter, bool trimMemory = true)
        {
            char key = char.ToUpperInvariant(driveLetter);
            bool removed;
            lock (Gate)
            {
                Pinned.Remove(key);
                removed = Cache.Remove(key);
            }
            if (removed && trimMemory) ForceMemoryTrim();
        }

        public static event Action Released;

        public static void ReleaseAll(bool trimMemory = true)
        {
            lock (Gate)
            {
                Pinned.Clear();
                Cache.Clear();
            }
            var h = Released;
            if (h != null) { try { h(); } catch { } }
            if (trimMemory) ForceMemoryTrim();
        }

        public static void ForceMemoryTrim()
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                Native.TrimWorkingSet();
            }
            catch { }
        }

        public static string GetStatusSummary()
        {
            lock (Gate)
            {
                if (Cache.Count == 0) return "No cached drive index";
                long bytes = 0;
                bool anyUsn = false;
                foreach (var idx in Cache.Values)
                {
                    bytes += idx.EstimateMemoryBytes();
                    if (idx.IsUsnSynced) anyUsn = true;
                }
                return string.Format("{0} drive{1} • {2}{3}",
                    Cache.Count,
                    Cache.Count == 1 ? "" : "s",
                    Fmt.Size(bytes),
                    anyUsn ? " • Live USN" : "");
            }
        }

        static void EnforceBoundsLocked(char keepKey)
        {
            // Evict least-recently-used unpinned entries while over count or soft RAM cap
            while (Cache.Count > MaxCachedVolumes || (Cache.Count > 1 && TotalEstimatedBytesLocked() > SoftMemoryCapBytes))
            {
                char victim = '\0';
                DateTime oldest = DateTime.MaxValue;
                foreach (var kv in Cache)
                {
                    if (kv.Key == keepKey || Pinned.Contains(kv.Key)) continue;
                    if (kv.Value.LastAccessedUtc < oldest)
                    {
                        oldest = kv.Value.LastAccessedUtc;
                        victim = kv.Key;
                    }
                }
                if (victim == '\0') break;
                Cache.Remove(victim);
            }
        }

        static long TotalEstimatedBytesLocked()
        {
            long sum = 0;
            foreach (var idx in Cache.Values) sum += idx.EstimateMemoryBytes();
            return sum;
        }

        static void OnEvictionTick(object state)
        {
            bool evicted = false;
            DateTime cutoff = DateTime.UtcNow - IdleTtl;
            lock (Gate)
            {
                var drop = Cache.Where(kv => !Pinned.Contains(kv.Key) && kv.Value.LastAccessedUtc < cutoff).Select(kv => kv.Key).ToList();
                foreach (var k in drop)
                {
                    Cache.Remove(k);
                    evicted = true;
                }
            }
            if (evicted) ForceMemoryTrim();
        }
    }
}
