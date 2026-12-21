using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace CleanPC.Pro
{
    public class AppSnapshotItem
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string InstallDate { get; set; } = "";
        public string InstallLocation { get; set; } = "";
    }

    public class FolderSnapshot
    {
        public string Id { get; set; } = "";
        public string TimeUtc { get; set; } = "";
        public string Trigger { get; set; } = "manual";
        public Dictionary<string, long> DriveFree { get; set; } = new Dictionary<string, long>();
        public Dictionary<string, long> FolderSizes { get; set; } = new Dictionary<string, long>();
        public List<AppSnapshotItem> InstalledApps { get; set; } = new List<AppSnapshotItem>();

        [ScriptIgnore]
        public string DisplayLabel
        {
            get
            {
                DateTime dt;
                string ts = TimeUtc;
                if (DateTime.TryParse(TimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                {
                    ts = dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
                string trig = string.IsNullOrEmpty(Trigger) ? "manual" : Trigger;
                return ts + " (" + trig + ", " + (FolderSizes != null ? FolderSizes.Count : 0) + " folders)";
            }
        }
    }

    public class SnapshotDiffItem
    {
        public string Path { get; set; } = "";
        public string DeltaText { get; set; } = "";
        public long OlderBytes { get; set; }
        public long NewerBytes { get; set; }
        public long DeltaBytes { get; set; }
        public bool IsNew { get; set; }
        public SafetyInfo Safety { get; set; }
        public ItemExplanation Explanation { get; set; }
    }

    public class SnapshotDiffResult
    {
        public string OlderTime { get; set; } = "";
        public string NewerTime { get; set; } = "";
        public List<SnapshotDiffItem> GrownFolders { get; set; } = new List<SnapshotDiffItem>();
        public List<AppSnapshotItem> NewApps { get; set; } = new List<AppSnapshotItem>();
        public List<AppSnapshotItem> UpdatedApps { get; set; } = new List<AppSnapshotItem>();
    }

    public class SnapshotStoreContainer
    {
        public List<FolderSnapshot> Snapshots { get; set; } = new List<FolderSnapshot>();
    }

    /// <summary>
    /// Captures and compares depth-capped, reparse-safe folder-size snapshots stored in %APPDATA%\CleanPC-Pro\snapshots.json.
    /// </summary>
    public static class FolderSnapshotStore
    {
        const long MinStoredFolderBytes = 1024L * 1024L; // 1 MB keeps snapshot files compact while catching meaningful growth.
        const int MaxDiffItems = 250;

        static readonly object Gate = new object();

        static readonly HashSet<string> SkipRootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "$recycle.bin", "system volume information", "winsxs",
            "$windows.~bt", "$windows.~ws", "recovery", "$winreagent", "config.msi", "msocache", "$sysreset"
        };

        public static string FilePath
        {
            get { return Path.Combine(AppInfo.DataDir, "snapshots.json"); }
        }

        public static List<FolderSnapshot> LoadAll()
        {
            return LoadAll(FilePath);
        }

        public static List<FolderSnapshot> LoadAll(string filePath)
        {
            lock (Gate)
            {
                var store = Json.Load<SnapshotStoreContainer>(filePath);
                var list = store != null && store.Snapshots != null ? store.Snapshots : new List<FolderSnapshot>();
                foreach (var snap in list)
                {
                    if (snap.DriveFree == null) snap.DriveFree = new Dictionary<string, long>();
                    if (snap.FolderSizes == null) snap.FolderSizes = new Dictionary<string, long>();
                    if (snap.InstalledApps == null) snap.InstalledApps = new List<AppSnapshotItem>();
                }
                return list.OrderBy(s => s.TimeUtc ?? "", StringComparer.Ordinal).ToList();
            }
        }

        public static bool SaveSnapshot(FolderSnapshot snap, int maxRetain = 14)
        {
            return SaveSnapshot(snap, maxRetain, FilePath);
        }

        public static bool SaveSnapshot(FolderSnapshot snap, int maxRetain, string filePath)
        {
            if (snap == null) return false;
            if (string.IsNullOrEmpty(snap.Id)) snap.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            if (string.IsNullOrEmpty(snap.TimeUtc)) snap.TimeUtc = DateTime.UtcNow.ToString("o");
            if (string.IsNullOrEmpty(snap.Trigger)) snap.Trigger = "manual";
            if (snap.DriveFree == null) snap.DriveFree = new Dictionary<string, long>();
            if (snap.FolderSizes == null) snap.FolderSizes = new Dictionary<string, long>();
            if (snap.InstalledApps == null) snap.InstalledApps = new List<AppSnapshotItem>();

            int keep = Math.Max(1, maxRetain);
            lock (Gate)
            {
                var store = Json.Load<SnapshotStoreContainer>(filePath);
                if (store.Snapshots == null) store.Snapshots = new List<FolderSnapshot>();
                store.Snapshots.RemoveAll(s => s != null && !string.IsNullOrEmpty(s.Id) && s.Id == snap.Id);
                store.Snapshots.Add(snap);
                store.Snapshots = store.Snapshots
                    .Where(s => s != null)
                    .OrderBy(s => s.TimeUtc ?? "", StringComparer.Ordinal)
                    .ToList();
                if (store.Snapshots.Count > keep)
                {
                    store.Snapshots = store.Snapshots.Skip(store.Snapshots.Count - keep).ToList();
                }
                return Json.Save(filePath, store);
            }
        }

        public static FolderSnapshot Capture(IList<string> drives, string trigger, CancellationToken ct, IProgress<string> prog)
        {
            var snap = new FolderSnapshot
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                TimeUtc = DateTime.UtcNow.ToString("o"),
                Trigger = string.IsNullOrWhiteSpace(trigger) ? "manual" : trigger.Trim().ToLowerInvariant()
            };

            var selected = NormalizeDrives(drives);
            foreach (var d in Drives.Fixed())
            {
                if (selected.Contains(d.Letter, StringComparer.OrdinalIgnoreCase))
                {
                    snap.DriveFree[d.Letter] = d.Free;
                }
            }

            string sysDrive = AppInfo.SystemDrive;
            var measuredRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (selected.Contains(sysDrive, StringComparer.OrdinalIgnoreCase))
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string localLow = string.IsNullOrEmpty(userProfile) ? "" : Path.Combine(userProfile, "AppData", "LocalLow");
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string winTemp = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? (sysDrive + "\\Windows"), "Temp");

                MeasureContainer(localAppData, 2, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(roamingAppData, 2, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(localLow, 2, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(programData, 2, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(pf, 1, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(pf86, 1, snap.FolderSizes, measuredRoots, ct, prog);
                MeasureContainer(userProfile, 2, snap.FolderSizes, measuredRoots, ct, prog, new[] { "AppData" });

                if (!ct.IsCancellationRequested && Directory.Exists(winTemp) && !CleanGuard.IsExcluded(winTemp))
                {
                    long sz = CleanOps.DirSize(winTemp, ct, null);
                    if (sz >= MinStoredFolderBytes) snap.FolderSizes[winTemp] = sz;
                }
            }

            foreach (string drive in selected)
            {
                if (ct.IsCancellationRequested) break;
                if (string.Equals(drive, sysDrive, StringComparison.OrdinalIgnoreCase)) continue;
                string root = drive.EndsWith("\\") ? drive : drive + "\\";
                MeasureContainer(root, 2, snap.FolderSizes, measuredRoots, ct, prog, null, isDriveRoot: true);
            }

            if (!ct.IsCancellationRequested)
            {
                if (prog != null) prog.Report("Capturing installed app inventory...");
                try
                {
                    var apps = GrowthAnalyzer.InstalledApps(null);
                    snap.InstalledApps = apps.Select(a => new AppSnapshotItem
                    {
                        Name = a.Name ?? "",
                        Version = a.Version ?? "",
                        InstallDate = a.InstallDate ?? "",
                        InstallLocation = a.InstallLocation ?? ""
                    }).ToList();
                }
                catch (Exception e) { Log.Error("snapshot apps", e); }
            }

            return snap;
        }

        public static SnapshotDiffResult Diff(FolderSnapshot older, FolderSnapshot newer)
        {
            var res = new SnapshotDiffResult
            {
                OlderTime = older != null ? (older.TimeUtc ?? "") : "",
                NewerTime = newer != null ? (newer.TimeUtc ?? "") : ""
            };

            if (newer == null) return res;

            var oldMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (older != null && older.FolderSizes != null)
            {
                foreach (var kv in older.FolderSizes)
                {
                    if (!string.IsNullOrEmpty(kv.Key)) oldMap[kv.Key.TrimEnd('\\')] = kv.Value;
                }
            }

            if (newer.FolderSizes != null)
            {
                var items = new List<SnapshotDiffItem>();
                foreach (var kv in newer.FolderSizes)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    string path = kv.Key.TrimEnd('\\');
                    long newBytes = kv.Value;
                    long oldBytes;
                    bool existed = oldMap.TryGetValue(path, out oldBytes);
                    bool isNew = !existed;
                    long delta = newBytes - (existed ? oldBytes : 0L);
                    if (delta <= 0) continue;

                    var safety = SafetyClassifier.Classify(path);
                    string owner = GrowthAnalyzer.DetectFileOwner(path);
                    items.Add(new SnapshotDiffItem
                    {
                        Path = path,
                        OlderBytes = existed ? oldBytes : 0L,
                        NewerBytes = newBytes,
                        DeltaBytes = delta,
                        IsNew = isNew,
                        DeltaText = (isNew ? "NEW +" : "+") + Fmt.Size(delta),
                        Safety = safety,
                        Explanation = GrowthAnalyzer.ExplainFolder(path, newBytes, delta, isNew, safety, owner)
                    });
                }

                res.GrownFolders = items
                    .OrderByDescending(i => i.DeltaBytes)
                    .ThenByDescending(i => i.NewerBytes)
                    .Take(MaxDiffItems)
                    .ToList();
            }

            var oldApps = new Dictionary<string, AppSnapshotItem>(StringComparer.OrdinalIgnoreCase);
            if (older != null && older.InstalledApps != null)
            {
                foreach (var a in older.InstalledApps)
                {
                    if (a == null || string.IsNullOrWhiteSpace(a.Name)) continue;
                    string key = AppKey(a);
                    if (!oldApps.ContainsKey(key)) oldApps[key] = a;
                }
            }

            if (newer.InstalledApps != null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in newer.InstalledApps)
                {
                    if (a == null || string.IsNullOrWhiteSpace(a.Name)) continue;
                    string key = AppKey(a);
                    if (!seen.Add(key)) continue;

                    AppSnapshotItem prev;
                    if (!oldApps.TryGetValue(key, out prev))
                    {
                        res.NewApps.Add(a);
                    }
                    else if (!string.Equals(prev.Version ?? "", a.Version ?? "", StringComparison.OrdinalIgnoreCase))
                    {
                        res.UpdatedApps.Add(a);
                    }
                }
            }

            return res;
        }

        public static FolderSnapshot MaybeCaptureAutoDaily(IList<string> drives, int maxRetain, CancellationToken ct)
        {
            return MaybeCaptureAutoDaily(drives, maxRetain, FilePath, ct);
        }

        public static FolderSnapshot MaybeCaptureAutoDaily(IList<string> drives, int maxRetain, string filePath, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return null;
            var existing = LoadAll(filePath);
            DateTime todayUtc = DateTime.UtcNow.Date;
            foreach (var snap in existing)
            {
                DateTime dt;
                if (DateTime.TryParse(snap.TimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                {
                    var utc = dt.ToUniversalTime();
                    if (utc.Date == todayUtc || (DateTime.UtcNow - utc).TotalHours < 24.0)
                    {
                        return null;
                    }
                }
            }

            var captured = Capture(drives, "auto", ct, null);
            if (ct.IsCancellationRequested) return null;
            SaveSnapshot(captured, maxRetain, filePath);
            return captured;
        }

        static void MeasureContainer(
            string rootPath,
            int maxDepth,
            Dictionary<string, long> sizes,
            HashSet<string> measuredRoots,
            CancellationToken ct,
            IProgress<string> prog,
            string[] skipChildNames = null,
            bool isDriveRoot = false)
        {
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(rootPath)) return;
            string cleanRoot = rootPath.TrimEnd('\\');
            if (cleanRoot.Length == 2 && cleanRoot[1] == ':') cleanRoot += "\\";
            if (CleanGuard.IsExcluded(cleanRoot)) return;
            if (!measuredRoots.Add(cleanRoot)) return;

            var skipSet = skipChildNames != null
                ? new HashSet<string>(skipChildNames, StringComparer.OrdinalIgnoreCase)
                : null;

            // Fast path: read pre-aggregated depth-1 / depth-2 sizes straight from warm VolumeIndex (~5 ms total!)
            var warm = VolumeIndexCache.TryGetWarmForPath(cleanRoot);
            if (warm == null && cleanRoot.Length >= 2 && cleanRoot[1] == ':')
            {
                string drvRoot = char.ToUpperInvariant(cleanRoot[0]) + @":\";
                try { warm = VolumeIndexCache.GetOrBuild(drvRoot, false, prog, ct); }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            if (warm != null && !CleanGuard.HasExclusions)
            {
                lock (warm.SyncRoot)
                {
                    int rIdx = warm.ResolvePathToIndex(cleanRoot);
                    if (rIdx >= 0 && !warm.IsReparse(rIdx))
                    {
                        int ch = warm.FirstChild[rIdx];
                        while (ch >= 0)
                        {
                            if (!ct.IsCancellationRequested && warm.IsDir(ch) && !warm.IsDeleted(ch) && !warm.IsReparse(ch))
                            {
                                string cname = warm.GetName(ch);
                                bool skip = (isDriveRoot && SkipRootNames.Contains(cname)) || (skipSet != null && skipSet.Contains(cname));
                                if (!skip)
                                {
                                    long sz = warm.LogicalSize[ch];
                                    if (sz >= MinStoredFolderBytes)
                                        sizes[warm.BuildPath(ch).TrimEnd('\\')] = sz;
                                    if (maxDepth > 1)
                                    {
                                        int sub = warm.FirstChild[ch];
                                        while (sub >= 0)
                                        {
                                            if (warm.IsDir(sub) && !warm.IsDeleted(sub) && !warm.IsReparse(sub))
                                            {
                                                long subSz = warm.LogicalSize[sub];
                                                if (subSz >= MinStoredFolderBytes)
                                                    sizes[warm.BuildPath(sub).TrimEnd('\\')] = subSz;
                                            }
                                            sub = warm.NextSibling[sub];
                                        }
                                    }
                                }
                            }
                            ch = warm.NextSibling[ch];
                        }
                        return;
                    }
                }
            }

            if (!Directory.Exists(cleanRoot)) return;
            DirectoryInfo rootDi;
            try
            {
                rootDi = new DirectoryInfo(cleanRoot);
                if (CleanOps.IsReparse(rootDi)) return;
            }
            catch { return; }

            var children = new List<DirectoryInfo>();
            try
            {
                foreach (var d in rootDi.EnumerateDirectories())
                {
                    try
                    {
                        if (CleanOps.IsReparse(d)) continue;
                        if (isDriveRoot && SkipRootNames.Contains(d.Name)) continue;
                        if (skipSet != null && skipSet.Contains(d.Name)) continue;
                        if (CleanGuard.IsExcluded(d.FullName)) continue;
                        children.Add(d);
                    }
                    catch { }
                }
            }
            catch { return; }

            foreach (var child in children)
            {
                if (ct.IsCancellationRequested) break;
                if (prog != null) prog.Report("Snapshotting " + Fmt.Mid(child.FullName, 70));

                if (maxDepth <= 1)
                {
                    long sz = CleanOps.DirSize(child.FullName, ct, null);
                    if (sz >= MinStoredFolderBytes) sizes[child.FullName.TrimEnd('\\')] = sz;
                }
                else
                {
                    // Walk depth-2 children once and sum into the depth-1 parent so no folder tree is measured twice.
                    long parentTotal = SumDirectFiles(child, ct);
                    bool anySubDir = false;
                    try
                    {
                        foreach (var sub in child.EnumerateDirectories())
                        {
                            if (ct.IsCancellationRequested) break;
                            try
                            {
                                if (CleanOps.IsReparse(sub)) continue;
                                if (CleanGuard.IsExcluded(sub.FullName)) continue;
                                anySubDir = true;
                                long subSize = CleanOps.DirSize(sub.FullName, ct, null);
                                parentTotal += subSize;
                                if (subSize >= MinStoredFolderBytes) sizes[sub.FullName.TrimEnd('\\')] = subSize;
                            }
                            catch { }
                        }
                    }
                    catch { }

                    if (!anySubDir && parentTotal == 0)
                    {
                        parentTotal = CleanOps.DirSize(child.FullName, ct, null);
                    }
                    if (parentTotal >= MinStoredFolderBytes) sizes[child.FullName.TrimEnd('\\')] = parentTotal;
                }
            }
        }

        static long SumDirectFiles(DirectoryInfo di, CancellationToken ct)
        {
            long sum = 0;
            try
            {
                foreach (var fi in di.EnumerateFiles())
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if (CleanOps.IsReparse(fi)) continue;
                        sum += fi.Length;
                    }
                    catch { }
                }
            }
            catch { }
            return sum;
        }

        static List<string> NormalizeDrives(IList<string> drives)
        {
            var resolved = Drives.Resolve(drives, false);
            if (resolved.Count == 0) resolved.Add(AppInfo.SystemDrive);
            return resolved;
        }

        static string AppKey(AppSnapshotItem a)
        {
            string name = (a.Name ?? "").Trim();
            string loc = (a.InstallLocation ?? "").Trim();
            return string.IsNullOrEmpty(loc) ? name : (name + "|" + loc);
        }
    }
}
