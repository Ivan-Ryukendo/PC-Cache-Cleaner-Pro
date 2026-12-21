using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace CleanPC.Pro
{
    /// <summary>
    /// Future-proof, pattern-based bloat detectors (Electron updaters, Squirrel packages/old versions, dev caches,
    /// IDE caches/orphaned extensions, AI agent temp/staging/old binaries, Adobe telemetry, closed-app old autosaves,
    /// and read-only diagnostics for large AI DBs & EdgeUpdate). Respects Settings toggles and never follows reparse points.
    /// </summary>
    public static class BloatDetectors
    {
        static readonly Regex UuidDotRx = new Regex(@"^\.[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase);
        static readonly Regex NpmTmpRx = new Regex(@"^\.[^\.].*-[A-Za-z0-9]{8}$");
        static readonly Regex SquirrelVerRx = new Regex(@"^app-(?<ver>\d+\.\d+(?:\.\d+)?(?:\.\d+)?)", RegexOptions.IgnoreCase);

        static string Env(string n) { return Environment.GetEnvironmentVariable(n) ?? ""; }

        static HashSet<string> RunningNamesLower()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string norm = Regex.Replace(p.ProcessName.ToLowerInvariant(), @"[^a-z0-9]", "");
                        if (norm.Length >= 4) s.Add(norm);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return s;
        }

        static HashSet<string> RunningExeDirs()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string path = ProcessGuard.ImagePath(p.Id);
                        if (!string.IsNullOrEmpty(path))
                        {
                            string d = Path.GetDirectoryName(path);
                            if (!string.IsNullOrEmpty(d)) s.Add(d.TrimEnd('\\'));
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return s;
        }

        static bool IsRunningMatch(string token, HashSet<string> runningNames)
        {
            if (string.IsNullOrEmpty(token)) return false;
            string norm = Regex.Replace(token.ToLowerInvariant(), @"[^a-z0-9]", "");
            if (norm.Length < 4) return false;
            if (runningNames.Contains(norm)) return true;
            foreach (var rn in runningNames)
            {
                if (rn.Contains(norm) || norm.Contains(rn)) return true;
            }
            return false;
        }

        public static void AddAll(
            string sys,
            Settings settings,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, bool> addS,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, long, bool> addPre,
            Action<string, IEnumerable<string>, string, long> addRep,
            CancellationToken ct)
        {
            string L = Env("LOCALAPPDATA"), R = Env("APPDATA"), U = Env("USERPROFILE"), PD = Env("ProgramData");
            string LL = string.IsNullOrEmpty(U) ? "" : Path.Combine(U, "AppData", "LocalLow");
            var runNames = RunningNamesLower();
            var runDirs = RunningExeDirs();

            if (settings.ScanElectronUpdaters && !string.IsNullOrEmpty(L) && Directory.Exists(L))
                ScanElectronUpdaters(L, sys, addPre, ct);

            if (settings.ScanSquirrelPackages && !string.IsNullOrEmpty(L) && Directory.Exists(L))
                ScanSquirrelApps(L, sys, runDirs, addS, addPre, ct);

            if (settings.ScanDevPackageCaches)
                ScanDevCaches(L, R, U, sys, addS, addRep, ct);

            if (settings.ScanIdeExtensionCaches)
                ScanIdeCachesAndOrphans(U, R, sys, runNames, addS, ct);

            if (settings.ScanAiAgentCaches)
                ScanAiAgentBloat(U, R, sys, runNames, addS, addPre, ct);

            if (settings.ScanAdobeTelemetry)
            {
                string dunamis = Path.Combine(R, "com.adobe.dunamis");
                if (Directory.Exists(dunamis))
                    addS("Adobe Dunamis telemetry logs", "Telemetry/Optional", new[] { dunamis }, TargetKind.Contents, false,
                        "Telemetry event queues; safe to clear (locked files skipped while Adobe services run)", sys, false);
                if (!string.IsNullOrEmpty(LL))
                {
                    string growth = Path.Combine(LL, @"Adobe\GrowthSDK");
                    if (Directory.Exists(growth))
                        addS("Adobe GrowthSDK promo DBs", "Telemetry/Optional", new[] { growth }, TargetKind.Contents, false,
                            "In-app promotional/tip campaign databases; safe to clear", sys, false);
                }
            }

            if (settings.ScanClosedAppAutosaves)
                ScanClosedAppAutosaves(new[] { R, L, PD }, sys, Math.Max(1, settings.AutosaveMinAgeDays), runNames, addPre, ct);

            // Report-only diagnostics for large AI SQLite DBs & EdgeUpdate caches
            AddAiDatabaseReports(U, R, addRep);
            AddEdgeUpdateReport(addRep, ct);
        }

        public static void ScanElectronUpdaters(string localAppData, string sys,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, long, bool> addPre, CancellationToken ct)
        {
            var smallFiles = new List<string>();
            long smallBytes = 0;
            int smallApps = 0;
            DateTime cutoff = DateTime.UtcNow.AddHours(-24);
            try
            {
                foreach (var d in new DirectoryInfo(localAppData).EnumerateDirectories("*-updater"))
                {
                    if (ct.IsCancellationRequested) break;
                    if (CleanOps.IsReparse(d)) continue;
                    var files = new List<string>();
                    long total = 0;
                    try
                    {
                        string pending = Path.Combine(d.FullName, "pending");
                        if (Directory.Exists(pending) && !CleanOps.IsReparse(new DirectoryInfo(pending)))
                        {
                            var pFiles = new DirectoryInfo(pending).EnumerateFiles().Where(f => !CleanOps.IsReparse(f)).ToList();
                            if (pFiles.Count > 0 && pFiles.Max(f => f.LastWriteTimeUtc) < cutoff)
                                foreach (var pf in pFiles) { files.Add(pf.FullName); total += pf.Length; }
                        }
                        foreach (var f in d.EnumerateFiles())
                        {
                            if (CleanOps.IsReparse(f)) continue;
                            string ext = f.Extension.ToLowerInvariant();
                            if ((ext == ".exe" || ext == ".blockmap" || ext == ".msi" || ext == ".7z") && f.LastWriteTimeUtc < cutoff)
                            { files.Add(f.FullName); total += f.Length; }
                        }
                    }
                    catch { continue; }
                    if (files.Count == 0 || total <= 0) continue;
                    if (total >= 150L * 1024 * 1024)
                    {
                        string appLabel = d.Name;
                        if (appLabel.EndsWith("-updater", StringComparison.OrdinalIgnoreCase))
                            appLabel = appLabel.Substring(0, appLabel.Length - "-updater".Length);
                        addPre("Electron updater: " + appLabel, "Updaters", files, TargetKind.Files, true,
                            "Cached setup installer(s) >24h old", sys, total, false);
                    }
                    else
                    {
                        smallFiles.AddRange(files);
                        smallBytes += total;
                        smallApps++;
                    }
                }
            }
            catch { }
            if (smallFiles.Count > 0 && smallBytes > 0)
                addPre("Electron app updater installers (" + smallApps + " apps)", "Updaters", smallFiles, TargetKind.Files, true,
                    "Cached setup installers & blockmaps >24h old", sys, smallBytes, false);
        }

        public static void ScanSquirrelApps(string localAppData, string sys, HashSet<string> runningExeDirs,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, bool> addS,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, long, bool> addPre, CancellationToken ct)
        {
            var supersededNupkg = new List<string>();
            long supBytes = 0;
            var currentNupkg = new List<string>();
            long curBytes = 0;
            try
            {
                foreach (var appDir in new DirectoryInfo(localAppData).EnumerateDirectories())
                {
                    if (ct.IsCancellationRequested) break;
                    if (CleanOps.IsReparse(appDir)) continue;
                    string upd = Path.Combine(appDir.FullName, "Update.exe");
                    string pkgDir = Path.Combine(appDir.FullName, "packages");
                    string releasesFile = Path.Combine(pkgDir, "RELEASES");
                    bool isSquirrel = (File.Exists(upd) || File.Exists(Path.Combine(appDir.FullName, "Squirrel.exe"))) && Directory.Exists(pkgDir);
                    if (!isSquirrel) continue;

                    // 1) Superseded vs current .nupkg
                    string latestFullName = null;
                    try
                    {
                        if (File.Exists(releasesFile))
                        {
                            var relLines = File.ReadAllLines(releasesFile).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                            if (relLines.Count > 0)
                            {
                                var parts = relLines.Last().Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2 && parts[1].EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
                                    latestFullName = parts[1];
                            }
                        }
                        foreach (var nf in new DirectoryInfo(pkgDir).EnumerateFiles("*.nupkg"))
                        {
                            if (CleanOps.IsReparse(nf)) continue;
                            bool isCurrent = latestFullName != null && string.Equals(nf.Name, latestFullName, StringComparison.OrdinalIgnoreCase);
                            if (isCurrent) { currentNupkg.Add(nf.FullName); curBytes += nf.Length; }
                            else { supersededNupkg.Add(nf.FullName); supBytes += nf.Length; }
                        }
                    }
                    catch { }

                    // 2) Old app-<ver> folders (when >= 2 exist)
                    try
                    {
                        var appVers = appDir.EnumerateDirectories("app-*").Where(x => !CleanOps.IsReparse(x)).ToList();
                        if (appVers.Count >= 2)
                        {
                            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            keep.Add(appVers.OrderByDescending(v => v.LastWriteTimeUtc).First().FullName);
                            Version bestV = null; DirectoryInfo bestD = null;
                            foreach (var v in appVers)
                            {
                                var m = SquirrelVerRx.Match(v.Name);
                                Version pv;
                                if (m.Success && Version.TryParse(m.Groups["ver"].Value, out pv) && (bestV == null || pv > bestV)) { bestV = pv; bestD = v; }
                                if (runningExeDirs.Any(rd => rd.Equals(v.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || rd.StartsWith(v.FullName.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                                    keep.Add(v.FullName);
                            }
                            if (bestD != null) keep.Add(bestD.FullName);
                            var oldDirs = appVers.Where(v => !keep.Contains(v.FullName)).Select(v => v.FullName).ToList();
                            if (oldDirs.Count > 0)
                                addS("Squirrel old app versions (" + appDir.Name + ")", "Updaters", oldDirs, TargetKind.RemoveDirs, false,
                                    "RISKY: removes old app-* folders; keeps " + string.Join(", ", keep.Select(k => Path.GetFileName(k))), sys, false);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            if (supersededNupkg.Count > 0 && supBytes > 0)
                addPre("Squirrel superseded update packages (.nupkg)", "Updaters", supersededNupkg, TargetKind.Files, true,
                    "Old delta/full installers left after updates", sys, supBytes, false);
            if (currentNupkg.Count > 0 && curBytes > 0)
                addPre("Squirrel current cached installers (.nupkg)", "Updaters", currentNupkg, TargetKind.Files, false,
                    "Latest cached full installer per app (optional)", sys, curBytes, false);
        }

        static void ScanDevCaches(string L, string R, string U, string sys,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, bool> addS,
            Action<string, IEnumerable<string>, string, long> addRep, CancellationToken ct)
        {
            // pnpm caches
            string pnpmCache = Path.Combine(L, "pnpm-cache");
            if (Directory.Exists(pnpmCache))
                addS("pnpm cache (dlx & metadata)", "Dev", new[] { pnpmCache }, TargetKind.Contents, true,
                    "safe when no pnpm command is running", sys, false);

            string pnpmStore = Path.Combine(L, @"pnpm\store");
            if (Directory.Exists(pnpmStore))
                addS("pnpm local store (C:)", "Dev", new[] { pnpmStore }, TargetKind.Contents, false,
                    "Optional; safe when no agent/install is running (hardlink-aware)", sys, true);

            // Bun install cache
            string bunCache = Path.Combine(U, @".bun\install\cache");
            if (Directory.Exists(bunCache))
                addS("Bun install cache", "Dev", new[] { bunCache }, TargetKind.Contents, true, "", sys, false);

            // Go module download cache
            string gopath = Env("GOPATH");
            var goModCaches = new List<string>();
            if (!string.IsNullOrEmpty(gopath)) goModCaches.Add(Path.Combine(gopath, @"pkg\mod\cache"));
            if (!string.IsNullOrEmpty(U)) goModCaches.Add(Path.Combine(U, @"go\pkg\mod\cache"));
            addS("Go module download cache", "Dev", goModCaches, TargetKind.Contents, false,
                "re-downloaded on next 'go build'", sys, false);

            // Scoop old app versions (fail-closed if 'current' junction cannot be resolved)
            string scoopRoot = !string.IsNullOrEmpty(Env("SCOOP")) ? Env("SCOOP") : Path.Combine(U, "scoop");
            string scoopApps = Path.Combine(scoopRoot, "apps");
            if (Directory.Exists(scoopApps))
            {
                var oldScoopDirs = new List<string>();
                try
                {
                    foreach (var app in new DirectoryInfo(scoopApps).EnumerateDirectories())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (CleanOps.IsReparse(app)) continue;
                        string cur = Path.Combine(app.FullName, "current");
                        if (!Directory.Exists(cur)) continue;
                        string curTarget = Native.FinalPath(cur);
                        if (string.IsNullOrEmpty(curTarget)) continue;   // fail-closed
                        curTarget = curTarget.TrimEnd('\\');
                        foreach (var ver in app.EnumerateDirectories())
                        {
                            if (ver.Name.Equals("current", StringComparison.OrdinalIgnoreCase) || CleanOps.IsReparse(ver)) continue;
                            if (!string.Equals(ver.FullName.TrimEnd('\\'), curTarget, StringComparison.OrdinalIgnoreCase))
                                oldScoopDirs.Add(ver.FullName);
                        }
                    }
                }
                catch { }
                if (oldScoopDirs.Count > 0)
                    addS("Scoop old app versions", "Dev", oldScoopDirs, TargetKind.RemoveDirs, false,
                        "keeps active 'current' versions; equivalent to 'scoop cleanup *'", sys, false);
            }

            // Failed npm temp folders inside fnm node_modules (e.g. .opencode-ai-VbvjzjEY)
            var failedNpm = new List<string>();
            string fnmDir = !string.IsNullOrEmpty(Env("FNM_DIR")) ? Env("FNM_DIR") : Path.Combine(R, "fnm");
            string fnmVers = Path.Combine(fnmDir, "node-versions");
            if (Directory.Exists(fnmVers))
            {
                try
                {
                    foreach (var v in new DirectoryInfo(fnmVers).EnumerateDirectories())
                    {
                        string nm = Path.Combine(v.FullName, @"installation\node_modules");
                        if (!Directory.Exists(nm)) continue;
                        foreach (var d in new DirectoryInfo(nm).EnumerateDirectories())
                            if (!CleanOps.IsReparse(d) && NpmTmpRx.IsMatch(d.Name)) failedNpm.Add(d.FullName);
                    }
                }
                catch { }
            }
            if (failedNpm.Count > 0)
                addS("Failed npm temp folders (fnm)", "Dev", failedNpm, TargetKind.RemoveDirs, false,
                    "aborted global 'npm install -g' temp directories", sys, false);
        }

        public static void ScanIdeCachesAndOrphans(string userProfile, string roamingAppData, string sys, HashSet<string> runNames,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, bool> addS, CancellationToken ct)
        {
            // Editor caches in %APPDATA%
            var editors = new[] {
                new { Name = "VS Code", Roam = "Code", ExtDir = ".vscode", Proc = "code" },
                new { Name = "VS Code Insiders", Roam = "Code - Insiders", ExtDir = ".vscode-insiders", Proc = "code-insiders" },
                new { Name = "Cursor", Roam = "Cursor", ExtDir = ".cursor", Proc = "cursor" },
                new { Name = "Windsurf", Roam = "Windsurf", ExtDir = ".windsurf", Proc = "windsurf" },
                new { Name = "Antigravity", Roam = "Antigravity", ExtDir = ".antigravity", Proc = "antigravity" },
            };
            foreach (var ed in editors)
            {
                if (ct.IsCancellationRequested) break;
                string edRoam = Path.Combine(roamingAppData, ed.Roam);
                if (Directory.Exists(edRoam))
                {
                    var cachePaths = new[] {
                        Path.Combine(edRoam, "CachedExtensionVSIXs"),
                        Path.Combine(edRoam, "CachedData"),
                        Path.Combine(edRoam, "Crashpad")
                    };
                    addS(ed.Name + " caches & Crashpad", "Dev", cachePaths, TargetKind.Contents, true,
                        "VSIX installers, cached bytecode & crash dumps", sys, false);
                }

                // Extension folder checks (.obsolete, .uuid temp dirs, orphaned versions)
                string extRoot = Path.Combine(userProfile, ed.ExtDir + @"\extensions");
                if (!Directory.Exists(extRoot)) continue;
                bool editorRunning = runNames.Contains(ed.Proc);
                var obsoleteDirs = new List<string>();
                var orphanDirs = new List<string>();
                var obsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                DateTime uuidCut = DateTime.UtcNow.AddHours(-24);

                try
                {
                    string obsFile = Path.Combine(extRoot, ".obsolete");
                    if (File.Exists(obsFile))
                    {
                        var jss = new JavaScriptSerializer();
                        var map = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(obsFile));
                        if (map != null) foreach (var kv in map) if (Convert.ToBoolean(kv.Value)) obsSet.Add(kv.Key);
                    }
                }
                catch { }

                // Fail-closed: only compute orphans when extensions.json exists and parses cleanly
                HashSet<string> activeRefs = null;
                try
                {
                    string ej = Path.Combine(extRoot, "extensions.json");
                    if (File.Exists(ej))
                    {
                        var jss = new JavaScriptSerializer();
                        var arr = jss.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(ej));
                        if (arr != null && arr.Count > 0)
                        {
                            activeRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var obj in arr)
                            {
                                object rel;
                                if (obj.TryGetValue("relativeLocation", out rel) && rel != null)
                                    activeRefs.Add(rel.ToString());
                            }
                        }
                    }
                }
                catch { activeRefs = null; }

                try
                {
                    foreach (var d in new DirectoryInfo(extRoot).EnumerateDirectories())
                    {
                        if (CleanOps.IsReparse(d)) continue;
                        if ((obsSet.Contains(d.Name) && (activeRefs == null || !activeRefs.Contains(d.Name))) || (UuidDotRx.IsMatch(d.Name) && d.LastWriteTimeUtc < uuidCut))
                            obsoleteDirs.Add(d.FullName);
                        else if (activeRefs != null && !activeRefs.Contains(d.Name) && !d.Name.StartsWith("."))
                            orphanDirs.Add(d.FullName);
                    }
                }
                catch { }

                if (obsoleteDirs.Count > 0)
                    addS(ed.Name + " obsolete / failed-install extensions", "Dev", obsoleteDirs, TargetKind.RemoveDirs, !editorRunning,
                        editorRunning ? "close " + ed.Name + " first (temp/obsolete extension dirs)" : "temp .uuid / .obsolete extension folders", sys, false);
                if (orphanDirs.Count > 0)
                    addS(ed.Name + " orphaned old extensions", "Dev", orphanDirs, TargetKind.RemoveDirs, false,
                        "RISKY: not listed in extensions.json; review with " + ed.Name + " closed", sys, false);
            }
        }

        static void ScanAiAgentBloat(string U, string R, string sys, HashSet<string> runNames,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, bool> addS,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, long, bool> addPre, CancellationToken ct)
        {
            // Codex temp, cache & plugin staging (NEVER touches sessions / sqlite DBs / skills)
            addS("Codex temp (.tmp)", "Dev", new[] { Path.Combine(U, @".codex\.tmp") }, TargetKind.Contents, true, "temporary Codex files", sys, false);
            addS("Codex cache", "Dev", new[] { Path.Combine(U, @".codex\cache") }, TargetKind.Contents, true, "regenerable Codex cache", sys, false);
            var codexStaging = new List<string>();
            string codexPlugins = Path.Combine(U, @".codex\plugins");
            if (Directory.Exists(codexPlugins))
            {
                try
                {
                    foreach (var d in new DirectoryInfo(codexPlugins).EnumerateDirectories())
                        if (!CleanOps.IsReparse(d) && (d.Name.Contains(".staging-") || d.Name.Equals(".marketplace-plugin-source-staging", StringComparison.OrdinalIgnoreCase)))
                            codexStaging.Add(d.FullName);
                }
                catch { }
            }
            if (codexStaging.Count > 0)
                addS("Codex aborted plugin staging", "Dev", codexStaging, TargetKind.RemoveDirs, false, "interrupted plugin staging folders", sys, false);

            // Claude Code old native binaries (.local\share\claude\versions & .local\bin\claude.exe.old.*)
            string claudeVers = Path.Combine(U, @".local\share\claude\versions");
            if (Directory.Exists(claudeVers))
            {
                try
                {
                    var files = new DirectoryInfo(claudeVers).EnumerateFiles().Where(f => !CleanOps.IsReparse(f)).ToList();
                    if (files.Count >= 2)
                    {
                        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        keep.Add(files.OrderByDescending(f => f.LastWriteTimeUtc).First().FullName);
                        Version bestV = null; FileInfo bestF = null;
                        foreach (var f in files)
                        {
                            Version pv;
                            if (Version.TryParse(f.Name.Split('-')[0], out pv) && (bestV == null || pv > bestV)) { bestV = pv; bestF = f; }
                        }
                        if (bestF != null) keep.Add(bestF.FullName);
                        var old = files.Where(f => !keep.Contains(f.FullName)).Select(f => f.FullName).ToList();
                        if (old.Count > 0)
                            addS("Claude Code old update versions", "Dev", old, TargetKind.Files, false,
                                "keeps newest: " + string.Join(", ", keep.Select(Path.GetFileName)), sys, true);
                    }
                }
                catch { }
            }
            string localBin = Path.Combine(U, @".local\bin");
            if (Directory.Exists(localBin))
            {
                try
                {
                    var oldBins = new DirectoryInfo(localBin).EnumerateFiles("claude.exe.old.*").Where(f => !CleanOps.IsReparse(f)).Select(f => f.FullName).ToList();
                    if (oldBins.Count > 0)
                        addS("Claude Code old binary backups (claude.exe.old.*)", "Dev", oldBins, TargetKind.Files, true,
                            "leftover backup executable from auto-update", sys, true);
                }
                catch { }
            }
            string claudeVm = Path.Combine(R, @"Claude\claude-code-vm");
            if (Directory.Exists(claudeVm))
                addS("Claude Code VM cache (claude-code-vm)", "Optional", new[] { claudeVm }, TargetKind.Contents, false,
                    "Close Claude Desktop first to free it fully", sys, false);

            // T3 Code rotated trace logs (NEVER touches statev2.sqlite, state.sqlite, providers, attachments)
            string t3Logs = Path.Combine(U, @".t3\userdata\logs");
            if (Directory.Exists(t3Logs))
                addS("T3 Code rotated trace logs", "Dev", new[] { t3Logs }, TargetKind.Contents, false,
                    "diagnostic logs only; never touches threads or SQLite DBs", sys, false);
        }

        public static void ScanClosedAppAutosaves(string[] roots, string sys, int minAgeDays, HashSet<string> runNames,
            Action<string, string, IEnumerable<string>, TargetKind, bool, string, string, long, bool> addPre, CancellationToken ct)
        {
            var autoNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "autosaved", "autosave", "crashrecovery" };
            DateTime cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                var st = new Stack<KeyValuePair<string, int>>();
                st.Push(new KeyValuePair<string, int>(root, 0));
                while (st.Count > 0)
                {
                    if (ct.IsCancellationRequested) return;
                    var cur = st.Pop();
                    IEnumerable<DirectoryInfo> kids;
                    try { kids = new DirectoryInfo(cur.Key).EnumerateDirectories(); } catch { continue; }
                    foreach (var d in kids)
                    {
                        if (CleanOps.IsReparse(d)) continue;
                        if (autoNames.Contains(d.Name))
                        {
                            // Infer owning app name from parent folder
                            string owner = Path.GetFileName(cur.Key) ?? d.Name;
                            string ownerClean = Regex.Replace(owner, @"^com\.[^.]+\.", "", RegexOptions.IgnoreCase);
                            string ownerToken = ownerClean.Split('.', '_', '-', ' ').OrderByDescending(p => p.Length).FirstOrDefault() ?? ownerClean;
                            if (IsRunningMatch(ownerToken, runNames)) continue;   // skip completely if app is running

                            var oldFiles = new List<string>();
                            long oldBytes = 0;
                            try
                            {
                                var fStack = new Stack<string>();
                                fStack.Push(d.FullName);
                                while (fStack.Count > 0)
                                {
                                    string fd = fStack.Pop();
                                    foreach (var fi in new DirectoryInfo(fd).EnumerateFileSystemInfos())
                                    {
                                        if (CleanOps.IsReparse(fi)) continue;
                                        if ((fi.Attributes & FileAttributes.Directory) != 0) fStack.Push(fi.FullName);
                                        else
                                        {
                                            var ff = (FileInfo)fi;
                                            if (ff.LastWriteTimeUtc < cutoff) { oldFiles.Add(ff.FullName); oldBytes += ff.Length; }
                                        }
                                    }
                                }
                            }
                            catch { }
                            if (oldFiles.Count > 0 && oldBytes > 1024 * 1024)
                            {
                                string label = ownerClean.Replace('_', ' ');
                                addPre("Old autosaved files: " + label + " (" + minAgeDays + "+ days)", "Autosaves", oldFiles, TargetKind.Files, false,
                                    "RISKY: review dates — recovery backups of a closed app (" + oldFiles.Count + " files)", sys, oldBytes, false);
                            }
                            continue;
                        }
                        if (cur.Value + 1 <= 2)
                            st.Push(new KeyValuePair<string, int>(d.FullName, cur.Value + 1));
                    }
                }
            }
        }

        static void AddAiDatabaseReports(string U, string R, Action<string, IEnumerable<string>, string, long> addRep)
        {
            const long MinDbBytes = 250L * 1024 * 1024;
            var candidates = new[] {
                new { Label = "T3 Code active database", Path = Path.Combine(U, @".t3\userdata\statev2.sqlite"), Note = "REPORT ONLY - active thread/chat database. Never delete." },
                new { Label = "T3 Code legacy v1 database", Path = Path.Combine(U, @".t3\userdata\state.sqlite"), Note = "REPORT ONLY - legacy v1 database (check last modified date before touching manually)." },
                new { Label = "Gortex MCP code index database", Path = Path.Combine(U, @".gortex\store\store.sqlite"), Note = "REPORT ONLY - active token-saving code index. Keep." },
                new { Label = "Codex thread history database", Path = Path.Combine(U, @".codex\thread_history_1.sqlite"), Note = "REPORT ONLY - Codex conversation/thread history database." },
                new { Label = "VS Code extension state DB (Cline/claude-dev)", Path = Path.Combine(R, @"Code\User\globalStorage\saoudrizwan.claude-dev"), Note = "REPORT ONLY - VS Code extension history storage." },
            };
            foreach (var c in candidates)
            {
                try
                {
                    if (File.Exists(c.Path))
                    {
                        var fi = new FileInfo(c.Path);
                        if (fi.Length >= MinDbBytes)
                            addRep("AI database: " + c.Label, new[] { fi.FullName }, c.Note + " Last modified: " + fi.LastWriteTime.ToString("yyyy-MM-dd") + ".", fi.Length);
                    }
                    else if (Directory.Exists(c.Path))
                    {
                        long sz = CleanOps.DirSize(c.Path, CancellationToken.None, null);
                        if (sz >= MinDbBytes)
                            addRep("AI database: " + c.Label, new[] { c.Path }, c.Note, sz);
                    }
                }
                catch { }
            }
        }

        static void AddEdgeUpdateReport(Action<string, IEnumerable<string>, string, long> addRep, CancellationToken ct)
        {
            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
            string eu = Path.Combine(pf86, @"Microsoft\EdgeUpdate");
            var dirs = new[] { Path.Combine(eu, "Download"), Path.Combine(eu, "Install") }.Where(Directory.Exists).ToList();
            if (dirs.Count == 0) return;
            var stats = CleanOps.MultiSizeEx(dirs, true, ct, null);
            if (stats.UniqueBytes >= 100L * 1024 * 1024)
            {
                addRep("Microsoft EdgeUpdate staged downloads", dirs,
                    "REPORT ONLY (inside Program Files) - real unique size " + Fmt.Size(stats.UniqueBytes) +
                    " (logical " + Fmt.Size(stats.LogicalBytes) + " due to hardlinks). " +
                    "EdgeCore/EdgeWebView is shared by WebView2 apps; NEVER raw-delete EdgeWebView/EdgeCore. " +
                    "Once C: has free space, let WebView2 finish updating or uninstall unused Copilot via Settings > Apps.",
                    stats.UniqueBytes);
            }
        }
    }
}
