using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    public class StaleProject : ObservableObject, ITickable
    {
        public string Path { get; set; }              // the regenerable folder itself
        public string Project { get; set; }           // project folder
        public string Kind { get; set; }              // node_modules, target, .venv, ...
        public long Size { get; set; }
        public string SizeText { get { return Fmt.Size(Size); } }
        public DateTime LastActive { get; set; }
        public string LastActiveText { get { return LastActive.ToString("yyyy-MM-dd"); } }
        public int IdleDays { get; set; }
        bool _c; public bool IsChecked { get { return _c; } set { Set(ref _c, value); } }
        string _st = ""; public string Status { get { return _st; } set { Set(ref _st, value); } }
        public ItemExplanation Explanation { get; set; }
        public string RiskText { get { return Explanation != null ? Explanation.Badge : "Optional"; } }
        public string TooltipTitle { get { return Explanation != null ? Explanation.Title : Kind; } }
        public string TooltipWhat { get { return Explanation != null ? Explanation.WhatItDoes : Project; } }
        public string TooltipImpact { get { return Explanation != null ? Explanation.ImpactIfDeleted : "Can be regenerated from source."; } }
        public string TooltipRecommendation { get { return Explanation != null ? Explanation.Recommendation : "Safe if project is inactive."; } }
        public string TooltipPaths { get { return Explanation != null ? Explanation.PathPreview : Path; } }
    }

    /// <summary>
    /// Finds regenerable dev folders (node_modules, Rust target, .venv, __pycache__, .gradle, build) whose project has not been
    /// touched for N days. Only regenerable artifact folders are ever listed; they start UNTICKED.
    /// </summary>
    public static class StaleProjectScanner
    {
        static readonly HashSet<string> Skip = new HashSet<string>(new[] {
            "windows", "program files", "program files (x86)", "programdata", "system volume information", "$recycle.bin", "recovery", "boot", "efi",
            "winsxs", "installer", "$winreagent", "config.msi", "msocache", "appdata", "$windows.~bt", "$windows.~ws", "windowsapps", ".git", "$sysreset",
            "onedrive", "steamapps", "saved games", "my games", "site-packages" });
        public static readonly HashSet<string> ArtifactNames = new HashSet<string>(
            new[] { "node_modules", "target", ".venv", "venv", "__pycache__", ".gradle", "build" }, StringComparer.OrdinalIgnoreCase);

        static bool Has(string dir, params string[] files)
        {
            foreach (var f in files) { try { if (File.Exists(Path.Combine(dir, f))) return true; } catch { } }
            return false;
        }

        /// <summary>Decides whether folder name `name` under `parent` is a regenerable artifact of a recognisable project.</summary>
        public static string Classify(string parent, string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "node_modules": return Has(parent, "package.json") ? "node_modules" : null;
                case "target": return Has(parent, "Cargo.toml") ? "Rust target" : (Has(parent, "pom.xml") ? "Maven target" : null);
                case ".venv": case "venv": return File.Exists(Path.Combine(parent, name, "pyvenv.cfg")) ? "Python venv" : null;
                case "__pycache__": return "__pycache__";
                case ".gradle": return Has(parent, "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts") ? "Gradle project cache" : null;
                case "build": return Has(parent, "build.gradle", "build.gradle.kts", "CMakeLists.txt", "setup.py", "pyproject.toml") ? "build output" : null;
            }
            return null;
        }

        static DateTime LastActivity(string project, string artifactPath)
        {
            DateTime best = DateTime.MinValue;
            try
            {
                foreach (var fi in new DirectoryInfo(project).EnumerateFileSystemInfos())
                {
                    if (fi.FullName.Equals(artifactPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ArtifactNames.Contains(fi.Name) && (fi.Attributes & FileAttributes.Directory) != 0) continue;
                    if (fi.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var g in new[] { "index", "HEAD", "FETCH_HEAD" })
                        { try { var gf = new FileInfo(Path.Combine(fi.FullName, g)); if (gf.Exists && gf.LastWriteTime > best) best = gf.LastWriteTime; } catch { } }
                        continue;
                    }
                    if (fi.LastWriteTime > best) best = fi.LastWriteTime;
                }
            }
            catch { }
            return best == DateTime.MinValue ? Directory.GetLastWriteTime(artifactPath) : best;
        }

        public static List<StaleProject> Scan(IList<string> roots, int staleDays, IProgress<string> prog, CancellationToken ct)
        {
            var res = new List<StaleProject>();
            DateTime cut = DateTime.Now.AddDays(-staleDays);
            uint cutSec = VolumeIndex.DateTimeUtcToUnixSec(cut.ToUniversalTime());
            bool hasExcl = CleanGuard.HasExclusions;
            int dirs = 0;

            foreach (var root in roots)
            {
                if (ct.IsCancellationRequested) return res;
                string norm = VolumeIndexCache.NormalizeRoot(root);
                if (VolumeIndexCache.IsDriveRoot(norm))
                {
                    VolumeIndex idx = null;
                    try { idx = VolumeIndexCache.GetOrBuild(norm, false, prog, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                    if (idx != null)
                    {
                        if (prog != null) prog.Report("Dev projects on " + norm + " (from index)...");
                        ScanFromIndex(idx, cutSec, hasExcl, res, ct);
                        continue;
                    }
                }

                var st = new Stack<string>(); st.Push(root);
                while (st.Count > 0)
                {
                    if (ct.IsCancellationRequested) return res;
                    string cur = st.Pop();
                    if ((++dirs & 127) == 0 && prog != null) prog.Report("Dev projects: " + Fmt.Mid(cur, 70));
                    IEnumerable<DirectoryInfo> en;
                    try { en = new DirectoryInfo(cur).EnumerateDirectories(); } catch { continue; }
                    try
                    {
                        foreach (var d in en)
                        {
                            try
                            {
                                if (CleanOps.IsReparse(d)) continue;
                                string ln = d.Name.ToLowerInvariant();
                                if (ArtifactNames.Contains(ln))
                                {
                                    string kind = Classify(cur, d.Name);
                                    if (kind != null && (!hasExcl || !CleanGuard.IsExcluded(d.FullName)))
                                    {
                                        string why;
                                        if (!CleanGuard.Check(d.FullName, true, out why)) continue;
                                        DateTime last = LastActivity(cur, d.FullName);
                                        if (last < cut)
                                        {
                                            long size = CleanOps.DirSize(d.FullName, ct, null);
                                            if (size > 0) res.Add(new StaleProject { Path = d.FullName, Project = cur, Kind = kind, Size = size, LastActive = last, IdleDays = (int)(DateTime.Now - last).TotalDays });
                                        }
                                    }
                                    continue;     // never descend into artifact folders
                                }
                                if (Skip.Contains(ln) || (hasExcl && CleanGuard.IsExcluded(d.FullName))) continue;
                                st.Push(d.FullName);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            return res.OrderByDescending(r => r.Size).ToList();
        }

        static bool HasChildFile(VolumeIndex idx, int dirIdx, string fileName)
        {
            int ch = idx.FirstChild[dirIdx];
            while (ch >= 0)
            {
                if (!idx.IsDeleted(ch) && !idx.IsDir(ch) && idx.NameEqualsIgnoreCase(ch, fileName))
                    return true;
                ch = idx.NextSibling[ch];
            }
            return false;
        }

        static string ClassifyFromIndex(VolumeIndex idx, int parentIdx, int artIdx, string lowerName)
        {
            switch (lowerName)
            {
                case "node_modules": return HasChildFile(idx, parentIdx, "package.json") ? "node_modules" : null;
                case "target": return HasChildFile(idx, parentIdx, "Cargo.toml") ? "Rust target" : (HasChildFile(idx, parentIdx, "pom.xml") ? "Maven target" : null);
                case ".venv": case "venv": return HasChildFile(idx, artIdx, "pyvenv.cfg") ? "Python venv" : null;
                case "__pycache__": return "__pycache__";
                case ".gradle":
                    return (HasChildFile(idx, parentIdx, "build.gradle") || HasChildFile(idx, parentIdx, "build.gradle.kts") ||
                            HasChildFile(idx, parentIdx, "settings.gradle") || HasChildFile(idx, parentIdx, "settings.gradle.kts"))
                        ? "Gradle project cache" : null;
                case "build":
                    return (HasChildFile(idx, parentIdx, "build.gradle") || HasChildFile(idx, parentIdx, "build.gradle.kts") ||
                            HasChildFile(idx, parentIdx, "CMakeLists.txt") || HasChildFile(idx, parentIdx, "setup.py") ||
                            HasChildFile(idx, parentIdx, "pyproject.toml"))
                        ? "build output" : null;
            }
            return null;
        }

        static uint LastActivitySecFromIndex(VolumeIndex idx, int projectIdx, int artIdx)
        {
            uint best = 0;
            int ch = idx.FirstChild[projectIdx];
            while (ch >= 0)
            {
                if (ch != artIdx && !idx.IsDeleted(ch))
                {
                    if (idx.IsDir(ch))
                    {
                        string name = idx.GetName(ch);
                        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                        {
                            int gch = idx.FirstChild[ch];
                            while (gch >= 0)
                            {
                                if (!idx.IsDeleted(gch) && !idx.IsDir(gch))
                                {
                                    if (idx.NameEqualsIgnoreCase(gch, "index") || idx.NameEqualsIgnoreCase(gch, "HEAD") || idx.NameEqualsIgnoreCase(gch, "FETCH_HEAD"))
                                    {
                                        if (idx.ModTimeSec[gch] > best) best = idx.ModTimeSec[gch];
                                    }
                                }
                                gch = idx.NextSibling[gch];
                            }
                        }
                        else if (!ArtifactNames.Contains(name))
                        {
                            if (idx.ModTimeSec[ch] > best) best = idx.ModTimeSec[ch];
                        }
                    }
                    else
                    {
                        if (idx.ModTimeSec[ch] > best) best = idx.ModTimeSec[ch];
                    }
                }
                ch = idx.NextSibling[ch];
            }
            return best == 0 ? idx.ModTimeSec[artIdx] : best;
        }

        static void ScanFromIndex(VolumeIndex idx, uint cutSec, bool hasExcl, List<StaleProject> res, CancellationToken ct)
        {
            lock (idx.SyncRoot)
            {
                var stack = new Stack<int>(128);
                stack.Push(idx.RootIdx);
                while (stack.Count > 0)
                {
                    if (ct.IsCancellationRequested) return;
                    int cur = stack.Pop();
                    int ch = idx.FirstChild[cur];
                    while (ch >= 0)
                    {
                        byte f = idx.Flags[ch];
                        if ((f & (byte)VolumeEntryFlags.IsDir) != 0 && (f & (byte)(VolumeEntryFlags.IsDeleted | VolumeEntryFlags.IsReparse)) == 0)
                        {
                            string name = idx.GetName(ch);
                            string ln = name.ToLowerInvariant();
                            if (ArtifactNames.Contains(ln))
                            {
                                string kind = ClassifyFromIndex(idx, cur, ch, ln);
                                if (kind != null)
                                {
                                    long size = idx.LogicalSize[ch];
                                    if (size > 0)
                                    {
                                        uint lastSec = LastActivitySecFromIndex(idx, cur, ch);
                                        if (lastSec > 0 && lastSec < cutSec)
                                        {
                                            string artPath = idx.BuildPath(ch);
                                            string why;
                                            if ((!hasExcl || !CleanGuard.IsExcluded(artPath)) && CleanGuard.Check(artPath, true, out why))
                                            {
                                                DateTime lastLocal = VolumeIndex.UnixSecToLocalDateTime(lastSec);
                                                res.Add(new StaleProject
                                                {
                                                    Path = artPath,
                                                    Project = idx.BuildPath(cur),
                                                    Kind = kind,
                                                    Size = size,
                                                    LastActive = lastLocal,
                                                    IdleDays = (int)Math.Max(0, (DateTime.Now - lastLocal).TotalDays)
                                                });
                                            }
                                        }
                                    }
                                }
                            }
                            else if (!Skip.Contains(ln) && (!hasExcl || !CleanGuard.IsExcluded(idx.BuildPath(ch))))
                            {
                                stack.Push(ch);
                            }
                        }
                        ch = idx.NextSibling[ch];
                    }
                }
            }
        }
    }
}
