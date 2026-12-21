using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class GrowingFolderRow : ObservableObject
    {
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
        public long TotalBytes { get; set; }
        public long RecentBytes { get; set; }
        public long DeltaBytes { get; set; }
        public int FileCount { get; set; }
        public DateTime LatestWrite { get; set; }
        public bool IsNew { get; set; }
        public SafetyInfo Safety { get; set; }
        public string RiskText { get { return Safety != null ? Safety.Label : "Review"; } }
        public string Badge { get { return RiskText; } }
        public string SizeText { get { return TotalBytes >= 0 ? Fmt.Size(TotalBytes) : "—"; } }
        public string RecentText { get { return RecentBytes > 0 ? Fmt.Size(RecentBytes) : "—"; } }

        string _deltaText;
        public string DeltaText
        {
            get
            {
                if (!string.IsNullOrEmpty(_deltaText)) return _deltaText;
                if (DeltaBytes == 0) return "—";
                return (IsNew ? "NEW +" : (DeltaBytes > 0 ? "+" : "")) + Fmt.Size(DeltaBytes);
            }
            set { _deltaText = value; }
        }

        public string LatestText { get { return LatestWrite == DateTime.MinValue ? "—" : LatestWrite.ToString("yyyy-MM-dd HH:mm"); } }
        public string OwnerGuess { get; set; } = "";
        public ItemExplanation Explanation { get; set; }
        public string TooltipTitle { get { return Explanation != null ? Explanation.Title : Name; } }
        public string TooltipWhat { get { return Explanation != null ? Explanation.WhatItDoes : Path; } }
        public string TooltipImpact { get { return Explanation != null ? Explanation.ImpactIfDeleted : (Safety != null ? Safety.Reason : ""); } }
        public string TooltipRecommendation { get { return Explanation != null ? Explanation.Recommendation : ""; } }
        public string TooltipPaths { get { return Explanation != null ? Explanation.PathPreview : Path; } }
        public bool CanRelocate { get { return Safety != null && Safety.CanRelocate; } }
        public bool CanRecycle { get { return Safety != null && Safety.CanRecycle; } }
    }

    public class RecentAppRow
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string InstallDate { get; set; } = "";
        public string InstallLocation { get; set; } = "";
        public string DisplayIcon { get; set; } = "";
        public string Source { get; set; } = "";
        public long SizeBytes { get; set; }
        public string SizeText { get { return SizeBytes > 0 ? Fmt.Size(SizeBytes) : "—"; } }
        public DateTime? DateParsed { get; set; }

        public string RiskText { get { return "Installed"; } }
        public string TooltipTitle { get { return Name; } }
        public string TooltipWhat
        {
            get
            {
                string pub = string.IsNullOrEmpty(Publisher) ? "Installed application" : "Published by " + Publisher;
                return string.IsNullOrEmpty(Version) ? pub + "." : pub + " (v" + Version + ").";
            }
        }
        public string TooltipImpact { get { return "Read-only uninstall registry record (" + Source + "). Uninstall apps via Windows Settings > Apps if no longer needed."; } }
        public string TooltipRecommendation { get { return string.IsNullOrEmpty(InstallLocation) ? "Inspect in Windows Settings > Apps." : "Open install folder to check its disk footprint."; } }
        public string TooltipPaths { get { return string.IsNullOrEmpty(InstallLocation) ? Source : InstallLocation; } }
    }

    public class GrowthReport
    {
        public List<GrowingFolderRow> Folders { get; set; } = new List<GrowingFolderRow>();
        public List<FileRow> RecentFiles { get; set; } = new List<FileRow>();
        public List<RecentAppRow> RecentApps { get; set; } = new List<RecentAppRow>();
        public string Summary { get; set; } = "";
        public int DirsVisited { get; set; }
        public bool TimedOut { get; set; }
    }

    /// <summary>
    /// Fast, reparse-safe single-pass growth scanner answering "what filled my drive recently?"
    /// across logical app/folder depths, recent large files (&gt;= 10 MB), and uninstall registry history.
    /// </summary>
    public static class GrowthAnalyzer
    {
        const long RecentLargeFileMinBytes = 10L * 1024 * 1024;
        const int MaxRecentFiles = 200;
        const int MaxFolders = 200;
        static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(45);

        static readonly HashSet<string> SkipRootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "$recycle.bin", "system volume information", "winsxs",
            "$windows.~bt", "$windows.~ws", "recovery", "$winreagent", "config.msi", "msocache", "$sysreset"
        };

        sealed class Bucket
        {
            public string Path;
            public long TotalBytes;
            public long RecentBytes;
            public int FileCount;
            public DateTime LatestUtc = DateTime.MinValue;
        }

        sealed class ScanRoot
        {
            public string Path;
            public int RollupDepth;
            public HashSet<string> SkipChildren;
            public bool IsDriveRoot;
        }

        public static GrowthReport ScanWindow(IList<string> drives, int windowDays, IProgress<string> prog, CancellationToken ct)
        {
            int days = Math.Max(1, windowDays);
            DateTime cutoffUtc = DateTime.UtcNow.AddDays(-days);
            var report = new GrowthReport();
            var selected = Drives.Resolve(drives, false);
            if (selected.Count == 0) selected.Add(AppInfo.SystemDrive);

            var roots = BuildRoots(selected);
            var buckets = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
            var heap = new SortedList<long, List<FileRow>>();
            int fileHeapCount = 0;
            long minKeptFile = 0;

            var sw = Stopwatch.StartNew();
            var scannedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            uint cutoffSec = VolumeIndex.DateTimeUtcToUnixSec(cutoffUtc);
            bool hasExcl = CleanGuard.HasExclusions;

            // Pre-warm VolumeIndex once per selected drive so switching 24h <-> 7d <-> 30d takes ~10 ms!
            var warmByDrive = new Dictionary<char, VolumeIndex>();
            foreach (var dv in selected)
            {
                if (ct.IsCancellationRequested) break;
                string normDv = VolumeIndexCache.NormalizeRoot(dv);
                if (VolumeIndexCache.IsDriveRoot(normDv))
                {
                    try
                    {
                        var vIdx = VolumeIndexCache.GetOrBuild(normDv, false, prog, ct);
                        if (vIdx != null) warmByDrive[char.ToUpperInvariant(normDv[0])] = vIdx;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }

            foreach (var r in roots)
            {
                if (ct.IsCancellationRequested || report.TimedOut) break;
                string rootPath = r.Path.TrimEnd('\\');
                if (rootPath.Length == 2 && rootPath[1] == ':') rootPath += "\\";
                if (!scannedRoots.Add(rootPath)) continue;
                if (hasExcl && CleanGuard.IsExcluded(rootPath)) continue;

                VolumeIndex vIdx;
                if (rootPath.Length >= 2 && rootPath[1] == ':' && warmByDrive.TryGetValue(char.ToUpperInvariant(rootPath[0]), out vIdx))
                {
                    int startIdx;
                    lock (vIdx.SyncRoot) startIdx = vIdx.ResolvePathToIndex(rootPath);
                    if (startIdx >= 0 && !vIdx.IsReparse(startIdx))
                    {
                        ScanRootFromIndex(vIdx, startIdx, r, cutoffSec, hasExcl, buckets, heap, ref fileHeapCount, ref minKeptFile, report, ct);
                        continue;
                    }
                }

                if (!Directory.Exists(rootPath)) continue;
                try
                {
                    if (CleanOps.IsReparse(new DirectoryInfo(rootPath))) continue;
                }
                catch { continue; }

                string normRoot = rootPath.TrimEnd('\\');
                var stack = new Stack<string>();
                stack.Push(rootPath);

                while (stack.Count > 0)
                {
                    if (ct.IsCancellationRequested) break;
                    if (sw.Elapsed > ScanBudget)
                    {
                        report.TimedOut = true;
                        break;
                    }

                    string cur = stack.Pop();
                    report.DirsVisited++;
                    if ((report.DirsVisited & 255) == 0 && prog != null)
                    {
                        prog.Report("Scanning growth (" + report.DirsVisited.ToString("N0") + " folders): " + Fmt.Mid(cur, 64));
                    }

                    IEnumerable<FileSystemInfo> entries;
                    try { entries = new DirectoryInfo(cur).EnumerateFileSystemInfos(); }
                    catch { continue; }

                    bool atRoot = string.Equals(cur.TrimEnd('\\'), normRoot, StringComparison.OrdinalIgnoreCase);
                    // Compute bucket path ONCE per directory instead of once per file!
                    string bucketPath = RollupPath(normRoot, cur, r.RollupDepth);
                    Bucket b = null;

                    try
                    {
                        foreach (var fi in entries)
                        {
                            try
                            {
                                if (CleanOps.IsReparse(fi)) continue;
                                if ((fi.Attributes & FileAttributes.Directory) != 0)
                                {
                                    if (SkipRootNames.Contains(fi.Name) && (r.IsDriveRoot && atRoot || string.Equals(fi.Name, "WinSxS", StringComparison.OrdinalIgnoreCase)))
                                        continue;
                                    if (atRoot && r.SkipChildren != null && r.SkipChildren.Contains(fi.Name))
                                        continue;
                                    if (hasExcl && CleanGuard.IsExcluded(fi.FullName)) continue;
                                    stack.Push(fi.FullName);
                                }
                                else
                                {
                                    if ((fi.Attributes & FileAttributes.Offline) != 0) continue;
                                    if ((fi.Attributes & FileAttributes.System) != 0) continue;

                                    var f = (FileInfo)fi;
                                    long len = f.Length;
                                    DateTime wtUtc = f.LastWriteTimeUtc;
                                    DateTime ctUtc = f.CreationTimeUtc;
                                    DateTime latestUtc = wtUtc > ctUtc ? wtUtc : ctUtc;

                                    if (b == null && !buckets.TryGetValue(bucketPath, out b))
                                    {
                                        b = new Bucket { Path = bucketPath };
                                        buckets[bucketPath] = b;
                                    }
                                    b.TotalBytes += len;
                                    b.FileCount++;
                                    if (latestUtc > b.LatestUtc) b.LatestUtc = latestUtc;

                                    if (latestUtc >= cutoffUtc)
                                    {
                                        b.RecentBytes += len;
                                        if (len >= RecentLargeFileMinBytes && (fileHeapCount < MaxRecentFiles || len > minKeptFile))
                                        {
                                            List<FileRow> list;
                                            if (!heap.TryGetValue(len, out list)) heap[len] = list = new List<FileRow>();
                                            list.Add(new FileRow
                                            {
                                                Path = f.FullName,
                                                Size = len,
                                                Modified = latestUtc.ToLocalTime()
                                            });
                                            fileHeapCount++;
                                            while (fileHeapCount > MaxRecentFiles)
                                            {
                                                var first = heap.First();
                                                first.Value.RemoveAt(first.Value.Count - 1);
                                                fileHeapCount--;
                                                if (first.Value.Count == 0) heap.Remove(first.Key);
                                            }
                                            minKeptFile = heap.Count > 0 ? heap.Keys[0] : 0;
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }

            report.Folders = buckets.Values
                .Where(b => b.RecentBytes > 0)
                .OrderByDescending(b => b.RecentBytes)
                .ThenByDescending(b => b.TotalBytes)
                .Take(MaxFolders)
                .Select(b =>
                {
                    var safety = SafetyClassifier.Classify(b.Path);
                    string owner = DetectFileOwner(b.Path);
                    return new GrowingFolderRow
                    {
                        Path = b.Path,
                        Name = LeafName(b.Path),
                        TotalBytes = b.TotalBytes,
                        RecentBytes = b.RecentBytes,
                        DeltaBytes = b.RecentBytes,
                        DeltaText = "+" + Fmt.Size(b.RecentBytes),
                        FileCount = b.FileCount,
                        LatestWrite = b.LatestUtc == DateTime.MinValue ? DateTime.MinValue : b.LatestUtc.ToLocalTime(),
                        IsNew = false,
                        Safety = safety,
                        OwnerGuess = owner,
                        Explanation = ExplainFolder(b.Path, b.TotalBytes, b.RecentBytes, false, safety, owner)
                    };
                })
                .ToList();

            var files = new List<FileRow>();
            foreach (var kv in heap) files.AddRange(kv.Value);
            report.RecentFiles = files
                .OrderByDescending(f => f.Size)
                .ThenByDescending(f => f.Modified)
                .ToList();
            foreach (var f in report.RecentFiles)
            {
                var exp = ItemExplainer.ExplainFile(f.Path, f.Size, f.Modified);
                var safety = SafetyClassifier.Classify(f.Path);
                if (safety.Level == SafetyLevel.Protected || string.IsNullOrEmpty(exp.Badge))
                {
                    exp.Badge = safety.Label;
                    if (safety.Level == SafetyLevel.Protected)
                    {
                        exp.ImpactIfDeleted = safety.Reason;
                        exp.Recommendation = "Protected — do not delete or recycle.";
                    }
                }
                else if (safety.Level == SafetyLevel.Safe)
                {
                    exp.Badge = "Safe";
                }
                else if (safety.Level == SafetyLevel.Optional && exp.Badge == "Review")
                {
                    exp.Badge = "Optional";
                }
                f.Explanation = exp;
            }

            if (prog != null) prog.Report("Checking recently installed/updated apps...");
            report.RecentApps = InstalledApps(days);

            string windowLabel = days == 1 ? "last 24 hours" : ("last " + days + " days");
            report.Summary = string.Format(
                "Window: {0} — {1} growing folder(s), {2} recent large file(s) (>= 10 MB), {3} recent app install(s) — {4:N0} folders scanned{5}.",
                windowLabel,
                report.Folders.Count,
                report.RecentFiles.Count,
                report.RecentApps.Count,
                report.DirsVisited,
                report.TimedOut ? " (time limit reached, showing partial results)" : "");

            return report;
        }

        public static List<RecentAppRow> InstalledApps(int? withinDays = null)
        {
            var results = new List<RecentAppRow>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime? cutoff = withinDays.HasValue ? (DateTime?)DateTime.Today.AddDays(-Math.Max(1, withinDays.Value)) : null;

            ReadUninstallHive(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM (64-bit)", cutoff, results, seen);
            ReadUninstallHive(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM (32-bit)", cutoff, results, seen);
            ReadUninstallHive(RegistryHive.CurrentUser, RegistryView.Registry64, "HKCU (64-bit)", cutoff, results, seen);
            ReadUninstallHive(RegistryHive.CurrentUser, RegistryView.Registry32, "HKCU (32-bit)", cutoff, results, seen);

            return results
                .OrderByDescending(a => a.DateParsed.HasValue ? 1 : 0)
                .ThenByDescending(a => a.DateParsed ?? DateTime.MinValue)
                .ThenByDescending(a => a.SizeBytes)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static string DetectFileOwner(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string lower = path.Replace('/', '\\').ToLowerInvariant();

            if (lower.Contains("\\pnpm\\") || lower.Contains("\\pnpm-cache")) return "pnpm";
            if (lower.Contains("\\uv\\cache") || lower.Contains("\\uv\\tools")) return "uv (Python)";
            if (lower.Contains("\\.bun\\") || lower.EndsWith("\\.bun")) return "Bun";
            if (lower.Contains("\\.gradle")) return "Gradle";
            if (lower.Contains("\\.cargo") || lower.Contains("\\.rustup")) return "Rust / Cargo";
            if (lower.Contains("\\go\\pkg")) return "Go";
            if (lower.Contains("\\.venv")) return "Python venv";
            if (lower.Contains("\\node_modules")) return "Node.js";
            if (lower.Contains("\\.t3\\") || lower.Contains("\\t3 code")) return "T3 Code";
            if (lower.Contains("\\.gortex")) return "Gortex";
            if (lower.Contains("\\claude\\") || lower.Contains("\\.claude")) return "Claude";
            if (lower.Contains("\\codex\\") || lower.Contains("\\.codex")) return "Codex";
            if (lower.Contains("\\google\\chrome")) return "Google Chrome";
            if (lower.Contains("\\microsoft\\edge")) return "Microsoft Edge";
            if (lower.Contains("\\mozilla\\firefox")) return "Mozilla Firefox";
            if (lower.Contains("\\bravesoftware")) return "Brave";
            if (lower.Contains("\\adobe")) return "Adobe";
            if (lower.Contains("\\nvidia")) return "NVIDIA";
            if (lower.Contains("\\code\\") || lower.Contains("\\.vscode")) return "VS Code";
            if (lower.Contains("\\cursor")) return "Cursor";
            if (lower.Contains("\\antigravity")) return "Antigravity";
            if (lower.Contains("\\docker") || lower.Contains("\\wsl")) return "Docker / WSL";
            if (lower.Contains("\\windows\\temp")) return "Windows Temp";
            if (lower.Contains("\\appdata\\local\\temp")) return "User Temp";
            if (lower.Contains("\\downloads")) return "Downloads";
            if (lower.Contains("\\onedrive")) return "OneDrive";

            string[] markers = { "\\appdata\\local\\", "\\appdata\\roaming\\", "\\appdata\\locallow\\", "\\programdata\\", "\\program files\\", "\\program files (x86)\\" };
            string norm = path.Replace('/', '\\');
            foreach (var m in markers)
            {
                int idx = lower.IndexOf(m, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    string rest = norm.Substring(idx + m.Length);
                    string first = rest.Split('\\').FirstOrDefault(s => s.Length > 0);
                    if (!string.IsNullOrEmpty(first)) return first;
                }
            }

            return LeafName(norm);
        }

        public static ItemExplanation ExplainFolder(string path, long totalBytes, long deltaBytes, bool isNew, SafetyInfo safety, string ownerGuess = "")
        {
            var s = safety ?? SafetyClassifier.Classify(path);
            string owner = string.IsNullOrEmpty(ownerGuess) ? DetectFileOwner(path) : ownerGuess;
            string growth = (isNew ? "New folder (+" : "+") + Fmt.Size(Math.Max(0, deltaBytes)) + (isNew ? ")" : " recent/delta");
            string rec = s.Level == SafetyLevel.Safe ? "Safe to clean via Cleanup tab."
                : s.Level == SafetyLevel.Optional ? (s.CanRelocate ? "Optional — clean when idle or relocate off C:." : "Optional — safe to clean when the owning tool/project is idle.")
                : s.Level == SafetyLevel.Protected ? "Protected — do NOT delete or recycle."
                : (s.CanRecycle ? "Review contents first; recycle only unused files." : "Review contents manually before removing anything.");

            return new ItemExplanation
            {
                Title = LeafName(path),
                Badge = s.Label,
                Summary = s.Reason,
                WhatItDoes = (string.IsNullOrEmpty(owner) ? "Folder on disk." : "Likely owned by " + owner + ".") + " Total size: " + Fmt.Size(totalBytes) + ", growth: " + growth + ".",
                ImpactIfDeleted = s.Reason,
                Recommendation = rec,
                PathPreview = path
            };
        }

        static List<ScanRoot> BuildRoots(IList<string> selectedDrives)
        {
            var roots = new List<ScanRoot>();
            string sysDrive = AppInfo.SystemDrive;

            if (selectedDrives.Any(d => string.Equals(d, sysDrive, StringComparison.OrdinalIgnoreCase)))
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string localLow = string.IsNullOrEmpty(userProfile) ? "" : Path.Combine(userProfile, "AppData", "LocalLow");
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string winTemp = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? (sysDrive + "\\Windows"), "Temp");

                if (!string.IsNullOrEmpty(localAppData)) roots.Add(new ScanRoot { Path = localAppData, RollupDepth = 2 });
                if (!string.IsNullOrEmpty(roamingAppData)) roots.Add(new ScanRoot { Path = roamingAppData, RollupDepth = 2 });
                if (!string.IsNullOrEmpty(localLow)) roots.Add(new ScanRoot { Path = localLow, RollupDepth = 2 });
                if (!string.IsNullOrEmpty(programData)) roots.Add(new ScanRoot { Path = programData, RollupDepth = 2 });
                if (!string.IsNullOrEmpty(pf)) roots.Add(new ScanRoot { Path = pf, RollupDepth = 1 });
                if (!string.IsNullOrEmpty(pf86)) roots.Add(new ScanRoot { Path = pf86, RollupDepth = 1 });
                if (!string.IsNullOrEmpty(userProfile))
                {
                    roots.Add(new ScanRoot
                    {
                        Path = userProfile,
                        RollupDepth = 2,
                        SkipChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AppData" }
                    });
                }
                if (!string.IsNullOrEmpty(winTemp)) roots.Add(new ScanRoot { Path = winTemp, RollupDepth = 1 });
            }

            foreach (var d in selectedDrives)
            {
                if (string.Equals(d, sysDrive, StringComparison.OrdinalIgnoreCase)) continue;
                string root = d.EndsWith("\\") ? d : d + "\\";
                roots.Add(new ScanRoot { Path = root, RollupDepth = 2, IsDriveRoot = true });
            }

            return roots;
        }

        static void ScanRootFromIndex(
            VolumeIndex idx,
            int rootEntryIdx,
            ScanRoot r,
            uint cutoffSec,
            bool hasExcl,
            Dictionary<string, Bucket> buckets,
            SortedList<long, List<FileRow>> heap,
            ref int fileHeapCount,
            ref long minKeptFile,
            GrowthReport report,
            CancellationToken ct)
        {
            var bucketStats = new Dictionary<int, long[]>(); // bucketDirIdx -> [totalBytes, recentBytes, fileCount, latestSec]
            var stackDir = new Stack<int>(128);
            var stackDepth = new Stack<int>(128);
            var stackBucket = new Stack<int>(128);

            stackDir.Push(rootEntryIdx);
            stackDepth.Push(0);
            stackBucket.Push(rootEntryIdx);

            lock (idx.SyncRoot)
            {
                while (stackDir.Count > 0)
                {
                    if (ct.IsCancellationRequested) break;
                    int cur = stackDir.Pop();
                    int depth = stackDepth.Pop();
                    int curBucket = stackBucket.Pop();
                    report.DirsVisited++;

                    int ch = idx.FirstChild[cur];
                    while (ch >= 0)
                    {
                        byte f = idx.Flags[ch];
                        if ((f & (byte)(VolumeEntryFlags.IsDeleted | VolumeEntryFlags.IsReparse)) == 0)
                        {
                            if ((f & (byte)VolumeEntryFlags.IsDir) != 0)
                            {
                                bool atRoot = depth == 0;
                                string name = idx.GetName(ch);
                                bool skip = SkipRootNames.Contains(name) && ((r.IsDriveRoot && atRoot) || string.Equals(name, "WinSxS", StringComparison.OrdinalIgnoreCase));
                                if (!skip && atRoot && r.SkipChildren != null && r.SkipChildren.Contains(name)) skip = true;
                                if (!skip && (!hasExcl || !CleanGuard.IsExcluded(idx.BuildPath(ch))))
                                {
                                    int nextDepth = depth + 1;
                                    int nextBucket = nextDepth <= r.RollupDepth ? ch : curBucket;
                                    stackDir.Push(ch);
                                    stackDepth.Push(nextDepth);
                                    stackBucket.Push(nextBucket);
                                }
                            }
                            else if ((f & (byte)(VolumeEntryFlags.IsOfflineOrCloud | VolumeEntryFlags.IsSystem)) == 0)
                            {
                                long len = idx.LogicalSize[ch];
                                uint wt = idx.ModTimeSec[ch];
                                uint cr = idx.CreateTimeSec[ch];
                                uint latest = wt > cr ? wt : cr;

                                long[] st;
                                if (!bucketStats.TryGetValue(curBucket, out st))
                                {
                                    st = new long[4];
                                    bucketStats[curBucket] = st;
                                }
                                st[0] += len;
                                st[2]++;
                                if (latest > st[3]) st[3] = latest;

                                if (latest >= cutoffSec)
                                {
                                    st[1] += len;
                                    if (len >= RecentLargeFileMinBytes && (fileHeapCount < MaxRecentFiles || len > minKeptFile))
                                    {
                                        string fp = idx.BuildPath(ch);
                                        if (!hasExcl || !CleanGuard.IsExcluded(fp))
                                        {
                                            List<FileRow> list;
                                            if (!heap.TryGetValue(len, out list)) heap[len] = list = new List<FileRow>();
                                            list.Add(new FileRow
                                            {
                                                Path = fp,
                                                Size = len,
                                                Modified = VolumeIndex.UnixSecToLocalDateTime(latest)
                                            });
                                            fileHeapCount++;
                                            while (fileHeapCount > MaxRecentFiles)
                                            {
                                                var first = heap.First();
                                                first.Value.RemoveAt(first.Value.Count - 1);
                                                fileHeapCount--;
                                                if (first.Value.Count == 0) heap.Remove(first.Key);
                                            }
                                            minKeptFile = heap.Count > 0 ? heap.Keys[0] : 0;
                                        }
                                    }
                                }
                            }
                        }
                        ch = idx.NextSibling[ch];
                    }
                }

                foreach (var kv in bucketStats)
                {
                    string bp = idx.BuildPath(kv.Key);
                    Bucket b;
                    if (!buckets.TryGetValue(bp, out b))
                    {
                        b = new Bucket { Path = bp };
                        buckets[bp] = b;
                    }
                    var st = kv.Value;
                    b.TotalBytes += st[0];
                    b.RecentBytes += st[1];
                    b.FileCount += (int)st[2];
                    DateTime lUtc = VolumeIndex.UnixSecToUtcDateTime((uint)st[3]);
                    if (lUtc > b.LatestUtc) b.LatestUtc = lUtc;
                }
            }
        }

        static string RollupPath(string normRoot, string currentDir, int maxDepth)
        {
            string normCur = currentDir.TrimEnd('\\');
            if (normCur.Length <= normRoot.Length || !normCur.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
            {
                return normRoot.Length == 2 && normRoot[1] == ':' ? normRoot + "\\" : normRoot;
            }
            string rel = normCur.Substring(normRoot.Length).TrimStart('\\');
            if (rel.Length == 0) return normRoot.Length == 2 && normRoot[1] == ':' ? normRoot + "\\" : normRoot;
            string[] parts = rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            int take = Math.Min(Math.Max(1, maxDepth), parts.Length);
            return normRoot + "\\" + string.Join("\\", parts, 0, take);
        }

        static void ReadUninstallHive(
            RegistryHive hive,
            RegistryView view,
            string source,
            DateTime? cutoff,
            List<RecentAppRow> results,
            HashSet<string> seen)
        {
            const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var uninstall = baseKey.OpenSubKey(keyPath, false))
                {
                    if (uninstall == null) return;
                    foreach (var subName in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using (var sub = uninstall.OpenSubKey(subName, false))
                            {
                                if (sub == null) continue;
                                string name = Convert.ToString(sub.GetValue("DisplayName") ?? "").Trim();
                                if (name.Length == 0) continue;

                                object sysComp = sub.GetValue("SystemComponent");
                                if (sysComp is int && (int)sysComp == 1) continue;

                                string relType = Convert.ToString(sub.GetValue("ReleaseType") ?? "").Trim();
                                if (relType.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
                                    relType.Equals("Security Update", StringComparison.OrdinalIgnoreCase) ||
                                    relType.Equals("Hotfix", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                string version = Convert.ToString(sub.GetValue("DisplayVersion") ?? "").Trim();
                                string dedupeKey = name + "|" + version;
                                if (!seen.Add(dedupeKey)) continue;

                                string rawDate = Convert.ToString(sub.GetValue("InstallDate") ?? "").Trim();
                                DateTime parsed;
                                DateTime? dateParsed = null;
                                string dateDisplay = "";
                                if (rawDate.Length == 8 &&
                                    DateTime.TryParseExact(rawDate, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                                {
                                    dateParsed = parsed;
                                    dateDisplay = parsed.ToString("yyyy-MM-dd");
                                }

                                if (cutoff.HasValue && (!dateParsed.HasValue || dateParsed.Value < cutoff.Value))
                                    continue;

                                long sizeBytes = 0;
                                object est = sub.GetValue("EstimatedSize");
                                if (est != null)
                                {
                                    long kb;
                                    if (long.TryParse(Convert.ToString(est, CultureInfo.InvariantCulture), out kb) && kb > 0)
                                        sizeBytes = kb * 1024L;
                                }

                                results.Add(new RecentAppRow
                                {
                                    Name = name,
                                    Version = version,
                                    Publisher = Convert.ToString(sub.GetValue("Publisher") ?? "").Trim(),
                                    InstallDate = dateDisplay,
                                    InstallLocation = Convert.ToString(sub.GetValue("InstallLocation") ?? "").Trim(),
                                    DisplayIcon = Convert.ToString(sub.GetValue("DisplayIcon") ?? "").Trim(),
                                    Source = source,
                                    SizeBytes = sizeBytes,
                                    DateParsed = dateParsed
                                });
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static string LeafName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string trimmed = path.TrimEnd('\\');
            if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
            try
            {
                string n = System.IO.Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(n) ? trimmed : n;
            }
            catch { return trimmed; }
        }
    }
}
