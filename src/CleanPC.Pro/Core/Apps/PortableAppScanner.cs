using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class PortableAppItem : ObservableObject
    {
        public string Name { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string Version { get; set; } = "";
        public string MainExePath { get; set; } = "";
        public string FolderPath { get; set; } = "";
        public bool IsStandaloneExe { get; set; }
        public long FolderSizeBytes { get; set; }
        public string FolderSizeText { get { return Fmt.Size(FolderSizeBytes); } }
        public string DiscoverySource { get; set; } = "";
        public List<string> ShortcutPaths { get; set; } = new List<string>();
        public int ShortcutCount { get { return ShortcutPaths != null ? ShortcutPaths.Count : 0; } }
        public bool IsRunning { get; set; }
        public string RunningText { get { return IsRunning ? "Running" : ""; } }
        public string RiskText { get { return "Optional"; } }

        public string TooltipTitle
        {
            get
            {
                if (!string.IsNullOrEmpty(Name)) return Name;
                if (!string.IsNullOrEmpty(MainExePath)) return Path.GetFileName(MainExePath);
                return FolderPath ?? "";
            }
        }

        public string TooltipWhat
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append(IsStandaloneExe
                    ? "Standalone portable executable inside a shared folder."
                    : "Portable application folder (not registered in Windows Uninstall).");
                if (!string.IsNullOrEmpty(DiscoverySource)) sb.Append(" Source: ").Append(DiscoverySource).Append(".");
                if (!string.IsNullOrEmpty(Publisher)) sb.Append(" Publisher: ").Append(Publisher).Append(".");
                if (!string.IsNullOrEmpty(Version)) sb.Append(" Version: ").Append(Version).Append(".");
                if (ShortcutCount > 0) sb.Append(" Shortcuts found: ").Append(ShortcutCount).Append(".");
                if (IsRunning) sb.Append(" Currently running — close it before removing traces.");
                return sb.ToString();
            }
        }

        public string TooltipImpact
        {
            get
            {
                return IsStandaloneExe
                    ? "Because this executable sits in a shared folder, CleanPC Pro will never suggest deleting the parent folder. Only the executable (when allowed by LeftoverGuard), matching shortcuts, and related traces are surfaced for review."
                    : "Scanning traces finds the portable folder (when allowed by LeftoverGuard), matching shortcuts, AppData/ProgramData leftovers, dot-folders, updater folders, and registry history. Nothing is auto-selected; files go to the Recycle Bin only and registry items are backed up first.";
            }
        }

        public string TooltipRecommendation
        {
            get
            {
                if (IsRunning) return "Close the running portable app before removing its folder or traces.";
                return "Optional — scan traces and review each item carefully before cleaning.";
            }
        }

        public string TooltipPaths
        {
            get
            {
                var lines = new List<string>();
                if (!string.IsNullOrEmpty(MainExePath)) lines.Add(MainExePath);
                if (!IsStandaloneExe && !string.IsNullOrEmpty(FolderPath) &&
                    !string.Equals(FolderPath, MainExePath, StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add(FolderPath);
                }
                if (ShortcutPaths != null)
                {
                    int limit = Math.Min(ShortcutPaths.Count, 5);
                    for (int i = 0; i < limit; i++)
                    {
                        if (!string.IsNullOrEmpty(ShortcutPaths[i]))
                            lines.Add("Shortcut: " + ShortcutPaths[i]);
                    }
                    if (ShortcutPaths.Count > limit)
                        lines.Add("... +" + (ShortcutPaths.Count - limit) + " more shortcut(s)");
                }
                return string.Join(Environment.NewLine, lines);
            }
        }
    }

    /// <summary>Discovers, inspects, and scans C: traces for unregistered portable applications.</summary>
    public static class PortableAppScanner
    {
        const string MuiCacheSubKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        const string AppCompatStoreSubKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
        const string ApplicationsSubKey = @"Software\Classes\Applications";
        const string FirewallRulesSubKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

        static readonly HashSet<string> SharedUserChildNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop", "downloads", "documents", "pictures", "videos", "music",
            "onedrive", "appdata", "temp", "tmp", "programs"
        };

        static readonly HashSet<string> SharedOneDriveChildNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop", "downloads", "documents", "pictures", "videos", "music"
        };

        static readonly HashSet<string> SharedTopLevelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "users", "program files", "program files (x86)", "programdata", "windows",
            "temp", "tmp", "onedrive", "downloads", "desktop", "documents", "pictures", "videos", "music"
        };

        static readonly HashSet<string> ExcludedDotFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ssh", ".gnupg", ".aws", ".git", ".vscode", ".t3", ".gortex", ".codex",
            ".claude", ".npm", ".cargo", ".rustup", ".gradle", ".m2", ".nuget", ".cache",
            ".local", ".config", ".dotnet", ".azure", ".kube", ".docker", ".pnpm", ".bun",
            ".gemini", ".opencode", ".lmstudio"
        };

        static readonly Lazy<HashSet<string>> KnownSharedFolders = new Lazy<HashSet<string>>(BuildKnownSharedFolders, true);

        static HashSet<string> BuildKnownSharedFolders()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = p =>
            {
                string norm;
                if (TryNormalizePath(p, out norm))
                    set.Add(norm);
            };

            string userProfile = SafeGetFolder(Environment.SpecialFolder.UserProfile);
            add(userProfile);
            if (!string.IsNullOrEmpty(userProfile))
            {
                try
                {
                    string usersDir = Path.GetDirectoryName(userProfile.TrimEnd('\\'));
                    add(usersDir);
                }
                catch { }
                add(Path.Combine(userProfile, "Downloads"));
                add(Path.Combine(userProfile, "OneDrive"));
                add(Path.Combine(userProfile, "AppData"));
                add(Path.Combine(userProfile, "AppData", "Local"));
                add(Path.Combine(userProfile, "AppData", "Roaming"));
                add(Path.Combine(userProfile, "AppData", "LocalLow"));
                add(Path.Combine(userProfile, "AppData", "Local", "Programs"));
                add(Path.Combine(userProfile, "AppData", "Local", "Temp"));
            }

            add(SafeGetFolder(Environment.SpecialFolder.DesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.CommonDesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.MyDocuments));
            add(SafeGetFolder(Environment.SpecialFolder.CommonDocuments));
            add(SafeGetFolder(Environment.SpecialFolder.MyPictures));
            add(SafeGetFolder(Environment.SpecialFolder.CommonPictures));
            add(SafeGetFolder(Environment.SpecialFolder.MyVideos));
            add(SafeGetFolder(Environment.SpecialFolder.CommonVideos));
            add(SafeGetFolder(Environment.SpecialFolder.MyMusic));
            add(SafeGetFolder(Environment.SpecialFolder.CommonMusic));
            add(SafeGetFolder(Environment.SpecialFolder.Programs));
            add(SafeGetFolder(Environment.SpecialFolder.CommonPrograms));
            add(SafeGetFolder(Environment.SpecialFolder.StartMenu));
            add(SafeGetFolder(Environment.SpecialFolder.CommonStartMenu));
            add(SafeGetFolder(Environment.SpecialFolder.ProgramFiles));
            add(SafeGetFolder(Environment.SpecialFolder.ProgramFilesX86));
            add(Environment.GetEnvironmentVariable("ProgramW6432"));
            add(SafeGetFolder(Environment.SpecialFolder.CommonApplicationData));
            add(SafeGetFolder(Environment.SpecialFolder.Windows));
            add(SafeGetFolder(Environment.SpecialFolder.System));
            add(SafeGetFolder(Environment.SpecialFolder.SystemX86));
            add(SafeGetFolder(Environment.SpecialFolder.LocalApplicationData));
            add(SafeGetFolder(Environment.SpecialFolder.ApplicationData));

            string localAppData = SafeGetFolder(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                add(Path.Combine(localAppData, "Programs"));
                add(Path.Combine(localAppData, "Temp"));
            }

            try { add(Path.GetTempPath()); } catch { }
            add(Environment.GetEnvironmentVariable("TEMP"));
            add(Environment.GetEnvironmentVariable("TMP"));
            add(Environment.GetEnvironmentVariable("OneDrive"));
            add(Environment.GetEnvironmentVariable("OneDriveConsumer"));
            add(Environment.GetEnvironmentVariable("OneDriveCommercial"));

            return set;
        }

        public static bool IsSharedContainerFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return true;

            string norm;
            if (!TryNormalizePath(folderPath, out norm)) return true;

            // Drive root (e.g. "C:" or "C:\")
            if (norm.Length <= 3) return true;

            if (KnownSharedFolders.Value.Contains(norm)) return true;

            string rest = norm.Substring(3);
            if (rest.Length == 0) return true;
            string[] segs = rest.Split('\\');

            if (segs.Length == 1)
            {
                if (SharedTopLevelNames.Contains(segs[0])) return true;
                return false;
            }

            if (segs.Length == 2 && segs[0].Equals("users", StringComparison.OrdinalIgnoreCase))
                return true;

            if (segs.Length == 2 && segs[0].Equals("windows", StringComparison.OrdinalIgnoreCase) &&
                (segs[1].Equals("system32", StringComparison.OrdinalIgnoreCase) ||
                 segs[1].Equals("syswow64", StringComparison.OrdinalIgnoreCase) ||
                 segs[1].Equals("temp", StringComparison.OrdinalIgnoreCase)))
                return true;

            if (segs.Length == 3 && segs[0].Equals("users", StringComparison.OrdinalIgnoreCase))
            {
                if (SharedUserChildNames.Contains(segs[2])) return true;
                if (segs[2].StartsWith("onedrive - ", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            if (segs.Length == 4 && segs[0].Equals("users", StringComparison.OrdinalIgnoreCase))
            {
                if (segs[2].Equals("appdata", StringComparison.OrdinalIgnoreCase) &&
                    (segs[3].Equals("local", StringComparison.OrdinalIgnoreCase) ||
                     segs[3].Equals("roaming", StringComparison.OrdinalIgnoreCase) ||
                     segs[3].Equals("locallow", StringComparison.OrdinalIgnoreCase) ||
                     segs[3].Equals("temp", StringComparison.OrdinalIgnoreCase) ||
                     segs[3].Equals("tmp", StringComparison.OrdinalIgnoreCase)))
                    return true;

                if ((segs[2].Equals("onedrive", StringComparison.OrdinalIgnoreCase) ||
                     segs[2].StartsWith("onedrive - ", StringComparison.OrdinalIgnoreCase)) &&
                    SharedOneDriveChildNames.Contains(segs[3]))
                    return true;

                return false;
            }

            if (segs.Length == 5 && segs[0].Equals("users", StringComparison.OrdinalIgnoreCase) &&
                segs[2].Equals("appdata", StringComparison.OrdinalIgnoreCase) &&
                segs[3].Equals("local", StringComparison.OrdinalIgnoreCase) &&
                (segs[4].Equals("programs", StringComparison.OrdinalIgnoreCase) ||
                 segs[4].Equals("temp", StringComparison.OrdinalIgnoreCase) ||
                 segs[4].Equals("tmp", StringComparison.OrdinalIgnoreCase)))
                return true;

            return false;
        }

        public static PortableAppItem InspectPortableFolder(
            string folderOrExePath,
            string preferredExePath = null,
            string source = "Manual Pick")
        {
            return InspectPortableFolderInternal(folderOrExePath, preferredExePath, source, null, CancellationToken.None);
        }

        static PortableAppItem InspectPortableFolderInternal(
            string folderOrExePath,
            string preferredExePath,
            string source,
            List<KeyValuePair<string, string>> shortcutIndex,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folderOrExePath)) return null;

            string normInput;
            if (!TryNormalizePath(folderOrExePath, out normInput)) return null;

            string folderPath = "";
            string exePath = "";

            try
            {
                if (File.Exists(normInput))
                {
                    if (!normInput.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
                    var fi = new FileInfo(normInput);
                    if (CleanGuard.IsReparse(fi)) return null;
                    exePath = normInput;
                    string parent = Path.GetDirectoryName(normInput);
                    if (!TryNormalizePath(parent, out folderPath)) return null;
                }
                else if (Directory.Exists(normInput))
                {
                    var di = new DirectoryInfo(normInput);
                    if (CleanGuard.IsReparse(di)) return null;
                    folderPath = normInput;

                    if (!string.IsNullOrWhiteSpace(preferredExePath))
                    {
                        string normPref;
                        if (TryNormalizePath(preferredExePath, out normPref) &&
                            normPref.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                            File.Exists(normPref) &&
                            !CleanGuard.IsReparse(new FileInfo(normPref)) &&
                            IsInsideFolder(normPref, folderPath))
                        {
                            exePath = normPref;
                        }
                    }

                    if (string.IsNullOrEmpty(exePath))
                    {
                        if (IsSharedContainerFolder(folderPath)) return null;
                        exePath = PickPrimaryExe(folderPath);
                    }

                    if (string.IsNullOrEmpty(exePath)) return null;
                }
                else
                {
                    return null;
                }
            }
            catch
            {
                return null;
            }

            bool isStandalone = IsSharedContainerFolder(folderPath);

            string productName, companyName, version, originalFilename, fileDescription;
            ReadVersionInfo(exePath, out productName, out companyName, out version, out originalFilename, out fileDescription);

            string exeStem = "";
            try { exeStem = Path.GetFileNameWithoutExtension(exePath) ?? ""; } catch { }
            string folderLeaf = "";
            if (!isStandalone)
            {
                try { folderLeaf = Path.GetFileName(folderPath.TrimEnd('\\')) ?? ""; } catch { }
            }

            string displayName = FirstNonEmpty(productName, fileDescription, exeStem, folderLeaf);

            long sizeBytes = 0;
            try
            {
                if (isStandalone)
                    sizeBytes = new FileInfo(exePath).Length;
                else
                    sizeBytes = CleanOps.DirSize(folderPath, ct, null);
            }
            catch { }

            bool isRunning = CheckIsRunning(folderPath, exePath, isStandalone);

            var shortcuts = FindMatchingShortcuts(exePath, folderPath, isStandalone, shortcutIndex, ct);

            return new PortableAppItem
            {
                Name = displayName,
                Publisher = companyName,
                Version = version,
                MainExePath = exePath,
                FolderPath = folderPath,
                IsStandaloneExe = isStandalone,
                FolderSizeBytes = sizeBytes,
                DiscoverySource = string.IsNullOrWhiteSpace(source) ? "Manual Pick" : source,
                ShortcutPaths = shortcuts,
                IsRunning = isRunning
            };
        }

        public static List<PortableAppItem> DiscoverPortableApps(
            IList<InstalledApp> installedCatalog,
            IEnumerable<string> customSearchDirs,
            CancellationToken ct)
        {
            var fixedDrives = GetReadyFixedDrives();
            var windowsDirPrefix = GetWindowsDirPrefix();
            var tempPrefixes = GetTempPrefixes();

            var installedDirs = new List<string>();
            var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (installedCatalog != null)
            {
                foreach (var app in installedCatalog)
                {
                    if (app == null) continue;
                    string normLoc;
                    if (TryNormalizePath(app.InstallLocation, out normLoc) && !IsSharedContainerFolder(normLoc))
                        installedDirs.Add(normLoc + "\\");

                    if (app.IsSystemComponent && !string.IsNullOrWhiteSpace(app.Name))
                    {
                        string n = InstalledAppCatalog.NormalizeToken(app.Name);
                        if (n.Length >= 4) protectedNames.Add(n);
                        string c = InstalledAppCatalog.CompactToken(app.Name);
                        if (c.Length >= 4) protectedNames.Add(c);
                    }
                }
            }

            // Collect candidate executables in priority order (preserving first-seen discovery source).
            var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var candidateFolderHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string> addCandidateWithHint = (rawPath, src, folderHint) =>
            {
                if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(rawPath)) return;
                string normExe;
                if (!TryNormalizePath(rawPath, out normExe)) return;
                if (!normExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
                if (candidates.ContainsKey(normExe)) return;
                if (!IsOnReadyFixedDrive(normExe, fixedDrives)) return;
                if (IsFilteredDiscoveryPath(normExe, windowsDirPrefix, tempPrefixes, installedDirs)) return;
                if (!SafeFileExistsNoReparse(normExe)) return;
                if (protectedNames.Count > 0 && MatchesProtectedComponent(normExe, protectedNames)) return;
                candidates[normExe] = src;
                if (!string.IsNullOrWhiteSpace(folderHint))
                {
                    string normHint;
                    if (TryNormalizePath(folderHint, out normHint) && !IsSharedContainerFolder(normHint) && IsInsideFolder(normExe, normHint))
                        candidateFolderHints[normExe] = normHint;
                }
            };
            Action<string, string> addCandidate = (rawPath, src) => addCandidateWithHint(rawPath, src, null);

            // 1. MuiCache
            ScanMuiCacheCandidates(addCandidate, ct);

            // 2. AppCompat Compatibility Assistant Store
            ScanAppCompatStoreCandidates(addCandidate, ct);

            // 3. Shortcut index (also reused for populating ShortcutPaths during inspection)
            var shortcutIndex = CollectShortcutTargets(ct);
            var discoveryShortcutRoots = GetDiscoveryShortcutRootPrefixes();
            for (int i = 0; i < shortcutIndex.Count && !ct.IsCancellationRequested; i++)
            {
                string lnkPath = shortcutIndex[i].Key;
                string target = shortcutIndex[i].Value;
                if (IsUnderAnyPrefix(lnkPath, discoveryShortcutRoots))
                    addCandidate(target, "Shortcut Link");
            }

            // 4. Custom search directories (top 2 directory levels looking for .exe files)
            if (customSearchDirs != null)
            {
                foreach (var rawDir in customSearchDirs)
                {
                    if (ct.IsCancellationRequested) break;
                    ScanCustomSearchDir(rawDir, addCandidateWithHint, ct);
                }
            }

            // Deduplicate by FolderPath (or by MainExePath when IsStandaloneExe == true)
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<PortableAppItem>();

            foreach (var kv in candidates)
            {
                if (ct.IsCancellationRequested) break;
                string exePath = kv.Key;
                string source = kv.Value;

                string folderPath;
                if (!candidateFolderHints.TryGetValue(exePath, out folderPath))
                {
                    try
                    {
                        if (!TryNormalizePath(Path.GetDirectoryName(exePath), out folderPath)) continue;
                    }
                    catch { continue; }
                }

                bool isStandalone = IsSharedContainerFolder(folderPath);
                string dedupKey = isStandalone ? exePath : folderPath;
                if (!seenKeys.Add(dedupKey)) continue;

                PortableAppItem item;
                if (isStandalone)
                {
                    item = InspectPortableFolderInternal(exePath, exePath, source, shortcutIndex, ct);
                }
                else
                {
                    // Prefer the folder's primary exe over a stray secondary executable discovered first.
                    item = InspectPortableFolderInternal(folderPath, null, source, shortcutIndex, ct);
                    if (item == null)
                        item = InspectPortableFolderInternal(folderPath, exePath, source, shortcutIndex, ct);
                }

                if (item == null) continue;
                if (protectedNames.Count > 0 && MatchesProtectedComponentName(item.Name, protectedNames)) continue;
                results.Add(item);
            }

            results.Sort((a, b) =>
            {
                int cmp = b.FolderSizeBytes.CompareTo(a.FolderSizeBytes);
                if (cmp != 0) return cmp;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return results;
        }

        public static UninstallAnchor BuildPortableAnchor(PortableAppItem item)
        {
            if (item == null) return new UninstallAnchor();

            string folderPath = (item.FolderPath ?? "").Trim().Trim('"');
            bool isShared = item.IsStandaloneExe || IsSharedContainerFolder(folderPath);

            return BuildAnchorCore(
                item.Name,
                item.Publisher,
                isShared ? "" : folderPath,
                item.MainExePath,
                isShared);
        }

        public static UninstallAnchor EnrichAnchorFromFolder(string appName, string folderPath)
        {
            string cleanName = (appName ?? "").Trim();
            string cleanInput = (folderPath ?? "").Trim().Trim('"');

            string cleanDir = "";
            string exePath = "";

            string normInput;
            if (TryNormalizePath(cleanInput, out normInput))
            {
                try
                {
                    if (File.Exists(normInput) && normInput.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exePath = normInput;
                        TryNormalizePath(Path.GetDirectoryName(normInput), out cleanDir);
                    }
                    else
                    {
                        cleanDir = normInput;
                        if (Directory.Exists(cleanDir) && !IsSharedContainerFolder(cleanDir))
                            exePath = PickPrimaryExe(cleanDir);
                    }
                }
                catch
                {
                    cleanDir = normInput;
                }
            }
            else
            {
                cleanDir = cleanInput;
            }

            bool isShared = IsSharedContainerFolder(cleanDir);
            return BuildAnchorCore(cleanName, "", isShared ? "" : cleanDir, exePath, isShared);
        }

        static UninstallAnchor BuildAnchorCore(
            string suppliedName,
            string suppliedPublisher,
            string installLocation,
            string exePath,
            bool isShared)
        {
            string productName = "";
            string companyName = "";
            string version = "";
            string originalFilename = "";
            string fileDescription = "";
            if (!string.IsNullOrWhiteSpace(exePath) && SafeFileExists(exePath))
                ReadVersionInfo(exePath, out productName, out companyName, out version, out originalFilename, out fileDescription);

            string exeStem = "";
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try { exeStem = Path.GetFileNameWithoutExtension(exePath) ?? ""; } catch { }
            }

            string origStem = "";
            if (!string.IsNullOrWhiteSpace(originalFilename))
            {
                try { origStem = Path.GetFileNameWithoutExtension(originalFilename) ?? ""; } catch { }
            }

            string folderLeaf = "";
            if (!isShared && !string.IsNullOrWhiteSpace(installLocation))
            {
                try { folderLeaf = Path.GetFileName(installLocation.TrimEnd('\\')) ?? ""; } catch { }
            }

            string finalName = FirstNonEmpty(suppliedName, productName, fileDescription, exeStem, folderLeaf);
            string finalPublisher = FirstNonEmpty(suppliedPublisher, companyName);

            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddTokens(tokens, finalName);
            AddTokens(tokens, productName);
            AddTokens(tokens, origStem);
            AddTokens(tokens, exeStem);
            if (!isShared) AddTokens(tokens, folderLeaf);

            return new UninstallAnchor
            {
                Name = finalName,
                Publisher = finalPublisher,
                InstallLocation = isShared ? "" : installLocation,
                Tokens = tokens.ToList()
            };
        }

        public static List<LeftoverItem> ScanPortableTraces(
            PortableAppItem item,
            IList<InstalledApp> installedCatalog,
            LeftoverScanMode mode,
            CancellationToken ct)
        {
            var results = new List<LeftoverItem>();
            if (item == null) return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string normFolder = "";
            string normExe = "";
            TryNormalizePath(item.FolderPath, out normFolder);
            TryNormalizePath(item.MainExePath, out normExe);

            bool isStandalone = item.IsStandaloneExe || IsSharedContainerFolder(normFolder);
            string appName = string.IsNullOrWhiteSpace(item.Name)
                ? (!string.IsNullOrEmpty(normExe) ? Path.GetFileNameWithoutExtension(normExe) : Path.GetFileName(normFolder))
                : item.Name;

            // 1. Primary portable folder (if not shared) or standalone exe file
            if (!isStandalone)
            {
                if (!string.IsNullOrEmpty(normFolder) && Directory.Exists(normFolder))
                {
                    string why;
                    if (LeftoverGuard.Check(normFolder, out why) && seen.Add(normFolder))
                    {
                        long sz = CleanOps.DirSize(normFolder, ct, null);
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Name = Path.GetFileName(normFolder.TrimEnd('\\')),
                            Path = normFolder,
                            SizeBytes = sz,
                            Confidence = "High",
                            LastModified = GetLastWriteSafe(normFolder),
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Portable application folder for '" + appName + "'."
                        });
                    }
                }
            }
            else if (!string.IsNullOrEmpty(normExe) && File.Exists(normExe))
            {
                string why;
                if (LeftoverGuard.Check(normExe, out why) && seen.Add(normExe))
                {
                    long sz = 0;
                    DateTime lw = DateTime.MinValue;
                    try
                    {
                        var fi = new FileInfo(normExe);
                        sz = fi.Length;
                        lw = fi.LastWriteTimeUtc;
                    }
                    catch { }
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "File",
                        Name = Path.GetFileName(normExe),
                        Path = normExe,
                        SizeBytes = sz,
                        Confidence = "High",
                        LastModified = lw,
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "Standalone portable executable for '" + appName + "' (parent shared folder is never touched)."
                    });
                }
            }

            // 2. Matching .lnk shortcuts
            if (item.ShortcutPaths != null)
            {
                foreach (var rawLnk in item.ShortcutPaths)
                {
                    if (ct.IsCancellationRequested) break;
                    string lnk;
                    if (!TryNormalizePath(rawLnk, out lnk) || !File.Exists(lnk)) continue;
                    string why;
                    if (!LeftoverGuard.CheckShortcutFile(lnk, out why) || !seen.Add(lnk)) continue;
                    long sz = 0;
                    DateTime lw = DateTime.MinValue;
                    try
                    {
                        var fi = new FileInfo(lnk);
                        sz = fi.Length;
                        lw = fi.LastWriteTimeUtc;
                    }
                    catch { }
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "Shortcut",
                        Name = Path.GetFileName(lnk),
                        Path = lnk,
                        SizeBytes = sz,
                        Confidence = "High",
                        LastModified = lw,
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "Shortcut linking to portable app '" + appName + "'."
                    });
                }
            }

            // 3. Standard leftover scan using enriched anchor
            var anchor = BuildPortableAnchor(item);
            if (isStandalone) anchor.InstallLocation = "";
            var orphanHits = OrphanLeftoverScanner.ScanAfterUninstall(new[] { anchor }, installedCatalog, mode, ct);
            foreach (var hit in orphanHits)
            {
                if (hit == null) continue;
                hit.IsChecked = false;
                hit.RiskText = "Review";
                string key = LeftoverDedupKey(hit);
                if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
                results.Add(hit);
            }

            // 4. Portable-specific C: traces
            var installedTokens = BuildInstalledTokens(installedCatalog);
            var appTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (anchor.Tokens != null)
            {
                foreach (var t in anchor.Tokens)
                {
                    if (string.IsNullOrWhiteSpace(t)) continue;
                    string trimmed = t.Trim();
                    if (trimmed.Length >= 4 && !installedTokens.Contains(trimmed))
                        appTokens.Add(trimmed);
                    string compact = InstalledAppCatalog.CompactToken(trimmed);
                    if (compact.Length >= 4 && !installedTokens.Contains(compact))
                        appTokens.Add(compact);
                }
            }

            // 4a. %USERPROFILE%\.<token> dot-folders (strict exclusion list + LeftoverGuard.Check)
            if (appTokens.Count > 0 && !ct.IsCancellationRequested)
                ScanUserDotFolders(appName, appTokens, installedTokens, seen, results, ct);

            // 4b. %LOCALAPPDATA%\<token>-updater folders
            if (appTokens.Count > 0 && !ct.IsCancellationRequested)
                ScanLocalUpdaterFolders(appName, appTokens, installedTokens, seen, results, ct);

            // 4c-f. Executable-specific registry traces
            if (!string.IsNullOrEmpty(normExe) && !ct.IsCancellationRequested)
            {
                string exeName = Path.GetFileName(normExe);
                ScanApplicationsKey(appName, exeName, seen, results);
                ScanMuiCacheTraces(appName, normExe, seen, results, ct);
                ScanAppCompatStoreTraces(appName, normExe, seen, results, ct);
                ScanFirewallRuleTraces(appName, normExe, seen, results, ct);
            }

            results.Sort((a, b) =>
            {
                int cmp = ConfidenceRank(a.Confidence).CompareTo(ConfidenceRank(b.Confidence));
                if (cmp != 0) return cmp;
                return b.SizeBytes.CompareTo(a.SizeBytes);
            });
            return results;
        }

        static void ScanMuiCacheCandidates(Action<string, string> addCandidate, CancellationToken ct)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
                using (var k = baseKey.OpenSubKey(MuiCacheSubKey, false))
                {
                    if (k == null) return;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) break;
                        string exe = StripMuiCacheSuffix(valName);
                        if (!string.IsNullOrEmpty(exe))
                            addCandidate(exe, "Windows Launch History");
                    }
                }
            }
            catch { }
        }

        static void ScanAppCompatStoreCandidates(Action<string, string> addCandidate, CancellationToken ct)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
                using (var k = baseKey.OpenSubKey(AppCompatStoreSubKey, false))
                {
                    if (k == null) return;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (string.IsNullOrWhiteSpace(valName)) continue;
                        if (valName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            addCandidate(valName, "Windows Launch History");
                    }
                }
            }
            catch { }
        }

        static void ScanCustomSearchDir(string rawDir, Action<string, string, string> addCandidate, CancellationToken ct)
        {
            string normDir;
            if (!TryNormalizePath(rawDir, out normDir) || !Directory.Exists(normDir)) return;
            try
            {
                var rootDi = new DirectoryInfo(normDir);
                if (CleanGuard.IsReparse(rootDi)) return;

                // Level 0: .exe files directly in rawDir
                try
                {
                    foreach (var fi in rootDi.EnumerateFiles("*.exe"))
                    {
                        if (ct.IsCancellationRequested) return;
                        if (!CleanGuard.IsReparse(fi))
                            addCandidate(fi.FullName, "Custom Folder", null);
                    }
                }
                catch { }

                // Level 1: .exe files in immediate subdirectories (and primary exe 1 level deeper if subfolder has no top-level exe)
                try
                {
                    foreach (var sub in rootDi.EnumerateDirectories())
                    {
                        if (ct.IsCancellationRequested) return;
                        if (CleanGuard.IsReparse(sub)) continue;

                        bool foundDirect = false;
                        try
                        {
                            foreach (var fi in sub.EnumerateFiles("*.exe"))
                            {
                                if (ct.IsCancellationRequested) return;
                                if (!CleanGuard.IsReparse(fi))
                                {
                                    addCandidate(fi.FullName, "Custom Folder", null);
                                    foundDirect = true;
                                }
                            }
                        }
                        catch { }

                        if (!foundDirect && !IsSharedContainerFolder(sub.FullName))
                        {
                            string nested = PickPrimaryExe(sub.FullName);
                            if (!string.IsNullOrEmpty(nested))
                                addCandidate(nested, "Custom Folder", sub.FullName);
                        }
                    }
                }
                catch { }
            }
            catch { }
        }

        static void ScanUserDotFolders(
            string appName,
            HashSet<string> appTokens,
            HashSet<string> installedTokens,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string userProfile = SafeGetFolder(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(userProfile) || !Directory.Exists(userProfile)) return;

            try
            {
                foreach (var di in new DirectoryInfo(userProfile).EnumerateDirectories())
                {
                    if (ct.IsCancellationRequested) break;
                    if (CleanGuard.IsReparse(di)) continue;
                    if (!di.Name.StartsWith(".", StringComparison.Ordinal) || di.Name.Length < 5) continue;
                    if (ExcludedDotFolders.Contains(di.Name)) continue;

                    string stem = di.Name.Substring(1);
                    if (!MatchesAppToken(stem, appTokens, installedTokens)) continue;

                    string norm;
                    if (!TryNormalizePath(di.FullName, out norm)) continue;
                    string why;
                    if (!LeftoverGuard.Check(norm, out why) || !seen.Add(norm)) continue;

                    long sz = CleanOps.DirSize(norm, ct, null);
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "Folder",
                        Name = di.Name,
                        Path = norm,
                        SizeBytes = sz,
                        Confidence = "Medium",
                        LastModified = GetLastWriteSafe(norm),
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "User profile dot-folder matched portable app '" + appName + "'."
                    });
                }
            }
            catch { }
        }

        static void ScanLocalUpdaterFolders(
            string appName,
            HashSet<string> appTokens,
            HashSet<string> installedTokens,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string localAppData = SafeGetFolder(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localAppData) || !Directory.Exists(localAppData)) return;

            try
            {
                foreach (var di in new DirectoryInfo(localAppData).EnumerateDirectories())
                {
                    if (ct.IsCancellationRequested) break;
                    if (CleanGuard.IsReparse(di)) continue;
                    if (!di.Name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase)) continue;

                    string stem = di.Name.Substring(0, di.Name.Length - "-updater".Length);
                    if (stem.Length < 4 || !MatchesAppToken(stem, appTokens, installedTokens)) continue;

                    string norm;
                    if (!TryNormalizePath(di.FullName, out norm)) continue;
                    string why;
                    if (!LeftoverGuard.Check(norm, out why) || !seen.Add(norm)) continue;

                    long sz = CleanOps.DirSize(norm, ct, null);
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "Folder",
                        Name = di.Name,
                        Path = norm,
                        SizeBytes = sz,
                        Confidence = "Medium",
                        LastModified = GetLastWriteSafe(norm),
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "Updater cache folder matched portable app '" + appName + "'."
                    });
                }
            }
            catch { }
        }

        static void ScanApplicationsKey(
            string appName,
            string exeName,
            HashSet<string> seen,
            List<LeftoverItem> results)
        {
            if (string.IsNullOrWhiteSpace(exeName)) return;
            string subKey = ApplicationsSubKey + @"\" + exeName;
            string fullKey = @"HKCU\" + subKey;
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
                using (var k = baseKey.OpenSubKey(subKey, false))
                {
                    if (k == null) return;
                    if (!seen.Add(fullKey)) return;
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "Registry",
                        Name = exeName + " (Applications key)",
                        Path = fullKey,
                        SizeBytes = 0,
                        Confidence = "High",
                        LastModified = DateTime.MinValue,
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "File association registration for portable app '" + appName + "'. Backed up before deletion."
                    });
                }
            }
            catch { }
        }

        static void ScanMuiCacheTraces(
            string appName,
            string normExe,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string fullKey = @"HKCU\" + MuiCacheSubKey;
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
                using (var k = baseKey.OpenSubKey(MuiCacheSubKey, false))
                {
                    if (k == null) return;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (string.IsNullOrEmpty(valName)) continue;
                        string rawExe = StripMuiCacheSuffix(valName);
                        string normValExe;
                        if (string.IsNullOrEmpty(rawExe) || !TryNormalizePath(rawExe, out normValExe)) continue;
                        if (!string.Equals(normValExe, normExe, StringComparison.OrdinalIgnoreCase)) continue;
                        string id = fullKey + "|" + valName;
                        if (!seen.Add(id)) continue;
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "RegistryValue",
                            Name = Path.GetFileName(valName) + " (MuiCache)",
                            Path = fullKey,
                            RegistryValueName = valName,
                            SizeBytes = 0,
                            Confidence = "High",
                            LastModified = DateTime.MinValue,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Windows MuiCache entry referencing '" + appName + "'. Backed up before deleting this value."
                        });
                    }
                }
            }
            catch { }
        }

        static void ScanAppCompatStoreTraces(
            string appName,
            string normExe,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string fullKey = @"HKCU\" + AppCompatStoreSubKey;
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
                using (var k = baseKey.OpenSubKey(AppCompatStoreSubKey, false))
                {
                    if (k == null) return;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (string.IsNullOrEmpty(valName)) continue;
                        string normValExe;
                        if (!TryNormalizePath(valName, out normValExe)) continue;
                        if (!string.Equals(normValExe, normExe, StringComparison.OrdinalIgnoreCase)) continue;
                        string id = fullKey + "|" + valName;
                        if (!seen.Add(id)) continue;
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "RegistryValue",
                            Name = Path.GetFileName(normValExe) + " (AppCompat Store)",
                            Path = fullKey,
                            RegistryValueName = valName,
                            SizeBytes = 0,
                            Confidence = "High",
                            LastModified = DateTime.MinValue,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Windows Compatibility Assistant history referencing '" + appName + "'. Backed up before deleting this value."
                        });
                    }
                }
            }
            catch { }
        }

        static void ScanFirewallRuleTraces(
            string appName,
            string normExe,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string fullKey = @"HKLM\" + FirewallRulesSubKey;
            string windowsDirPrefix = GetWindowsDirPrefix();
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = baseKey.OpenSubKey(FirewallRulesSubKey, false))
                {
                    if (k == null) return;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (string.IsNullOrEmpty(valName)) continue;
                        try
                        {
                            string raw = Convert.ToString(k.GetValue(valName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "");
                            if (raw.Length == 0) continue;
                            if (raw.IndexOf("AppPkgId=", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (IsProtectedFirewallText(valName) || IsProtectedFirewallText(raw)) continue;

                            string appField = ExtractFirewallField(raw, "App");
                            if (string.IsNullOrWhiteSpace(appField)) continue;
                            if (appField.IndexOf("%SystemRoot%", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (appField.IndexOf("%WinDir%", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                            string expanded = Environment.ExpandEnvironmentVariables(appField);
                            string normApp;
                            if (!TryNormalizePath(expanded, out normApp)) continue;
                            if (normApp.StartsWith(windowsDirPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                            if (IsProtectedFirewallText(normApp)) continue;
                            if (!string.Equals(normApp, normExe, StringComparison.OrdinalIgnoreCase)) continue;

                            string id = fullKey + "|" + valName;
                            if (!seen.Add(id)) continue;

                            string ruleName = ExtractFirewallField(raw, "Name");
                            if (string.IsNullOrWhiteSpace(ruleName)) ruleName = valName;

                            results.Add(new LeftoverItem
                            {
                                IsChecked = false,
                                Kind = "RegistryValue",
                                Name = ruleName + " (Firewall rule)",
                                Path = fullKey,
                                RegistryValueName = valName,
                                SizeBytes = 0,
                                Confidence = "High",
                                LastModified = DateTime.MinValue,
                                CanClean = true,
                                RiskText = "Review",
                                Reason = "Firewall rule targeting portable app '" + appName + "'. Backed up before deleting this value."
                            });
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static string PickPrimaryExe(string folderPath)
        {
            string folderLeaf = "";
            try { folderLeaf = Path.GetFileName(folderPath.TrimEnd('\\')) ?? ""; } catch { }
            string folderNorm = InstalledAppCatalog.NormalizeToken(folderLeaf);
            string folderCompact = InstalledAppCatalog.CompactToken(folderLeaf);

            var candidates = new List<Tuple<string, int, long, int>>();

            Action<DirectoryInfo, int> scanDir = (di, depth) =>
            {
                try
                {
                    foreach (var fi in di.EnumerateFiles("*.exe"))
                    {
                        try
                        {
                            if (CleanGuard.IsReparse(fi)) continue;
                            if (IsIgnoredPrimaryExe(fi.Name)) continue;

                            string stem = Path.GetFileNameWithoutExtension(fi.Name) ?? "";
                            int rank = 2;
                            if (!string.IsNullOrEmpty(folderLeaf) && string.Equals(stem, folderLeaf, StringComparison.OrdinalIgnoreCase))
                            {
                                rank = 0;
                            }
                            else
                            {
                                string sNorm = InstalledAppCatalog.NormalizeToken(stem);
                                string sComp = InstalledAppCatalog.CompactToken(stem);
                                if ((folderNorm.Length >= 3 && string.Equals(sNorm, folderNorm, StringComparison.OrdinalIgnoreCase)) ||
                                    (folderCompact.Length >= 4 && string.Equals(sComp, folderCompact, StringComparison.OrdinalIgnoreCase)))
                                {
                                    rank = 1;
                                }
                            }
                            candidates.Add(Tuple.Create(fi.FullName, rank, fi.Length, depth));
                        }
                        catch { }
                    }
                }
                catch { }
            };

            try
            {
                var rootDi = new DirectoryInfo(folderPath);
                if (!rootDi.Exists || CleanGuard.IsReparse(rootDi)) return null;
                scanDir(rootDi, 0);
                foreach (var sub in rootDi.EnumerateDirectories())
                {
                    try
                    {
                        if (CleanGuard.IsReparse(sub)) continue;
                        scanDir(sub, 1);
                    }
                    catch { }
                }
            }
            catch { }

            if (candidates.Count == 0) return null;

            candidates.Sort((a, b) =>
            {
                int cmp = a.Item2.CompareTo(b.Item2);
                if (cmp != 0) return cmp;
                cmp = b.Item3.CompareTo(a.Item3);
                if (cmp != 0) return cmp;
                cmp = a.Item4.CompareTo(b.Item4);
                if (cmp != 0) return cmp;
                return string.Compare(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase);
            });
            return candidates[0].Item1;
        }

        static bool IsIgnoredPrimaryExe(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return true;
            string stem = (Path.GetFileNameWithoutExtension(fileName) ?? "").ToLowerInvariant();
            if (stem.Length == 0) return true;
            return stem.StartsWith("unins", StringComparison.Ordinal) ||
                   stem.IndexOf("setup", StringComparison.Ordinal) >= 0 ||
                   stem.IndexOf("install", StringComparison.Ordinal) >= 0 ||
                   stem.IndexOf("updater", StringComparison.Ordinal) >= 0 ||
                   stem.StartsWith("crashpad", StringComparison.Ordinal) ||
                   stem.IndexOf("helper", StringComparison.Ordinal) >= 0 ||
                   stem.StartsWith("vc_redist", StringComparison.Ordinal) ||
                   stem.StartsWith("createdump", StringComparison.Ordinal);
        }

        static bool IsIgnoredDiscoveryExe(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return true;
            string lower = fileName.ToLowerInvariant();
            string stem = (Path.GetFileNameWithoutExtension(fileName) ?? "").ToLowerInvariant();
            return lower == "setup.exe" ||
                   lower == "update.exe" ||
                   lower == "crashpad_handler.exe" ||
                   stem.IndexOf("setup", StringComparison.Ordinal) >= 0 ||
                   stem.IndexOf("install", StringComparison.Ordinal) >= 0 ||
                   stem.StartsWith("unins", StringComparison.Ordinal) ||
                   stem.StartsWith("vc_redist", StringComparison.Ordinal) ||
                   stem.StartsWith("cleanpc", StringComparison.Ordinal);
        }

        static bool IsFilteredDiscoveryPath(
            string normExe,
            string windowsDirPrefix,
            List<string> tempPrefixes,
            List<string> installedDirs)
        {
            if (normExe.StartsWith(windowsDirPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (normExe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (normExe.IndexOf(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (IsUnderAnyPrefix(normExe, tempPrefixes)) return true;
            if (normExe.IndexOf("EdgeWebView", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normExe.IndexOf("EdgeCore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normExe.IndexOf("EdgeUpdate", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            string fileName = Path.GetFileName(normExe);
            if (IsIgnoredDiscoveryExe(fileName)) return true;

            if (IsUnderAnyPrefix(normExe, installedDirs)) return true;
            return false;
        }

        static bool MatchesProtectedComponent(string normExe, HashSet<string> protectedNames)
        {
            string stem = "";
            try { stem = Path.GetFileNameWithoutExtension(normExe) ?? ""; } catch { }
            if (MatchesProtectedComponentName(stem, protectedNames)) return true;

            string productName, companyName, version, originalFilename, fileDescription;
            ReadVersionInfo(normExe, out productName, out companyName, out version, out originalFilename, out fileDescription);
            return MatchesProtectedComponentName(productName, protectedNames);
        }

        static bool MatchesProtectedComponentName(string name, HashSet<string> protectedNames)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = InstalledAppCatalog.NormalizeToken(name);
            if (n.Length >= 4 && protectedNames.Contains(n)) return true;
            string c = InstalledAppCatalog.CompactToken(name);
            return c.Length >= 4 && protectedNames.Contains(c);
        }

        static bool CheckIsRunning(string folderPath, string exePath, bool isStandalone)
        {
            if (!isStandalone)
                return AppUninstaller.FindProcessesInFolder(folderPath).Count > 0;

            string normExe;
            if (!TryNormalizePath(exePath, out normExe)) return false;
            int me = Process.GetCurrentProcess().Id;
            Process[] procs = null;
            try { procs = Process.GetProcesses(); } catch { return false; }
            foreach (var p in procs)
            {
                using (p)
                {
                    try
                    {
                        if (p.Id <= 4 || p.Id == me) continue;
                        string img = ProcessGuard.ImagePath(p.Id);
                        string normImg;
                        if (TryNormalizePath(img, out normImg) &&
                            string.Equals(normImg, normExe, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        static List<string> FindMatchingShortcuts(
            string exePath,
            string folderPath,
            bool isStandalone,
            List<KeyValuePair<string, string>> shortcutIndex,
            CancellationToken ct)
        {
            var matched = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string normExe;
            TryNormalizePath(exePath, out normExe);
            string folderPrefix = "";
            if (!isStandalone)
            {
                string normFolder;
                if (TryNormalizePath(folderPath, out normFolder) && normFolder.Length > 3)
                    folderPrefix = normFolder + "\\";
            }

            var index = shortcutIndex ?? CollectShortcutTargets(ct);
            for (int i = 0; i < index.Count; i++)
            {
                string lnkPath = index[i].Key;
                string target = index[i].Value;
                if (string.IsNullOrEmpty(target)) continue;

                bool match = (!string.IsNullOrEmpty(normExe) && string.Equals(target, normExe, StringComparison.OrdinalIgnoreCase)) ||
                             (!string.IsNullOrEmpty(folderPrefix) && target.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase));
                if (match && seen.Add(lnkPath))
                    matched.Add(lnkPath);
            }

            matched.Sort(StringComparer.OrdinalIgnoreCase);
            return matched;
        }

        static List<string> GetShortcutRoots()
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = p =>
            {
                string norm;
                if (TryNormalizePath(p, out norm) && Directory.Exists(norm) && seen.Add(norm))
                    roots.Add(norm);
            };

            add(SafeGetFolder(Environment.SpecialFolder.DesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.CommonDesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.Programs));
            add(SafeGetFolder(Environment.SpecialFolder.CommonPrograms));
            add(SafeGetFolder(Environment.SpecialFolder.SendTo));
            string appData = SafeGetFolder(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData))
                add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));

            return roots;
        }

        static List<string> GetDiscoveryShortcutRootPrefixes()
        {
            var prefixes = new List<string>();
            Action<string> add = p =>
            {
                string norm;
                if (TryNormalizePath(p, out norm))
                    prefixes.Add(norm + "\\");
            };

            add(SafeGetFolder(Environment.SpecialFolder.DesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.CommonDesktopDirectory));
            add(SafeGetFolder(Environment.SpecialFolder.Programs));
            add(SafeGetFolder(Environment.SpecialFolder.CommonPrograms));
            string appData = SafeGetFolder(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData))
                add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));

            return prefixes;
        }

        static List<KeyValuePair<string, string>> CollectShortcutTargets(CancellationToken ct)
        {
            var results = new List<KeyValuePair<string, string>>();
            var lnkFiles = new List<string>();
            var seenLnk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in GetShortcutRoots())
            {
                if (ct.IsCancellationRequested) break;
                var stack = new Stack<Tuple<string, int>>();
                stack.Push(Tuple.Create(root, 0));
                while (stack.Count > 0 && !ct.IsCancellationRequested)
                {
                    var cur = stack.Pop();
                    try
                    {
                        var di = new DirectoryInfo(cur.Item1);
                        if (CleanGuard.IsReparse(di)) continue;
                        foreach (var fi in di.EnumerateFiles("*.lnk"))
                        {
                            try
                            {
                                if (CleanGuard.IsReparse(fi)) continue;
                                if (seenLnk.Add(fi.FullName))
                                    lnkFiles.Add(fi.FullName);
                            }
                            catch { }
                        }
                        if (cur.Item2 < 4)
                        {
                            foreach (var sub in di.EnumerateDirectories())
                            {
                                try
                                {
                                    if (!CleanGuard.IsReparse(sub))
                                        stack.Push(Tuple.Create(sub.FullName, cur.Item2 + 1));
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            if (lnkFiles.Count == 0) return results;

            Type shellType = null;
            object shell = null;
            try
            {
                shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return results;
                shell = Activator.CreateInstance(shellType);

                for (int i = 0; i < lnkFiles.Count && !ct.IsCancellationRequested; i++)
                {
                    string lnk = lnkFiles[i];
                    object shortcut = null;
                    try
                    {
                        shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                        if (shortcut == null) continue;
                        object tp = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null);
                        string targetStr = tp as string;
                        string normTarget;
                        if (!string.IsNullOrWhiteSpace(targetStr) && TryNormalizePath(targetStr, out normTarget))
                            results.Add(new KeyValuePair<string, string>(lnk, normTarget));
                    }
                    catch { }
                    finally
                    {
                        if (shortcut != null && Marshal.IsComObject(shortcut))
                            Marshal.ReleaseComObject(shortcut);
                    }
                }
            }
            catch { }
            finally
            {
                if (shell != null && Marshal.IsComObject(shell))
                    Marshal.ReleaseComObject(shell);
            }

            return results;
        }

        static void ReadVersionInfo(
            string exePath,
            out string productName,
            out string companyName,
            out string version,
            out string originalFilename,
            out string fileDescription)
        {
            productName = "";
            companyName = "";
            version = "";
            originalFilename = "";
            fileDescription = "";
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exePath);
                productName = (vi.ProductName ?? "").Trim();
                companyName = (vi.CompanyName ?? "").Trim();
                version = FirstNonEmpty(vi.FileVersion, vi.ProductVersion);
                originalFilename = (vi.OriginalFilename ?? "").Trim();
                fileDescription = (vi.FileDescription ?? "").Trim();
            }
            catch { }
        }

        static string StripMuiCacheSuffix(string valueName)
        {
            if (string.IsNullOrWhiteSpace(valueName)) return null;
            const string friendlySuffix = ".FriendlyAppName";
            const string companySuffix = ".ApplicationCompany";
            if (valueName.EndsWith(friendlySuffix, StringComparison.OrdinalIgnoreCase))
                return valueName.Substring(0, valueName.Length - friendlySuffix.Length);
            if (valueName.EndsWith(companySuffix, StringComparison.OrdinalIgnoreCase))
                return valueName.Substring(0, valueName.Length - companySuffix.Length);
            return null;
        }

        static HashSet<string> BuildInstalledTokens(IList<InstalledApp> installedCatalog)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (installedCatalog == null) return tokens;
            foreach (var app in installedCatalog)
            {
                if (app == null) continue;
                AddTokens(tokens, app.Name);
                if (!string.IsNullOrWhiteSpace(app.InstallLocation) && !IsSharedContainerFolder(app.InstallLocation))
                {
                    try
                    {
                        string leaf = Path.GetFileName(app.InstallLocation.TrimEnd('\\'));
                        AddTokens(tokens, leaf);
                    }
                    catch { }
                }
            }
            return tokens;
        }

        static bool MatchesAppToken(string candidate, HashSet<string> appTokens, HashSet<string> installedTokens)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            string trimmed = candidate.Trim();
            string norm = InstalledAppCatalog.NormalizeToken(trimmed);
            string compact = InstalledAppCatalog.CompactToken(trimmed);

            if (trimmed.Length >= 4 && !installedTokens.Contains(trimmed) && appTokens.Contains(trimmed)) return true;
            if (norm.Length >= 4 && !installedTokens.Contains(norm) && appTokens.Contains(norm)) return true;
            if (compact.Length >= 4 && !installedTokens.Contains(compact) && appTokens.Contains(compact)) return true;
            return false;
        }

        static void AddTokens(HashSet<string> tokens, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(text))
                tokens.Add(t);
        }

        static HashSet<string> GetReadyFixedDrives()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType == DriveType.Fixed && d.IsReady && !string.IsNullOrEmpty(d.Name))
                            set.Add(d.Name.Substring(0, 2).ToUpperInvariant());
                    }
                    catch { }
                }
            }
            catch { }
            return set;
        }

        static bool IsOnReadyFixedDrive(string normPath, HashSet<string> fixedDrives)
        {
            if (string.IsNullOrEmpty(normPath) || normPath.Length < 4) return false;
            if (!char.IsLetter(normPath[0]) || normPath[1] != ':' || normPath[2] != '\\') return false;
            return fixedDrives.Contains(normPath.Substring(0, 2).ToUpperInvariant());
        }

        static List<string> GetTempPrefixes()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = p =>
            {
                string norm;
                if (TryNormalizePath(p, out norm) && norm.Length > 3 && seen.Add(norm))
                    list.Add(norm + "\\");
            };
            try { add(Path.GetTempPath()); } catch { }
            add(Environment.GetEnvironmentVariable("TEMP"));
            add(Environment.GetEnvironmentVariable("TMP"));
            string local = SafeGetFolder(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local)) add(Path.Combine(local, "Temp"));
            return list;
        }

        static string GetWindowsDirPrefix()
        {
            string win = SafeGetFolder(Environment.SpecialFolder.Windows);
            string norm;
            if (TryNormalizePath(win, out norm)) return norm + "\\";
            return @"C:\Windows\";
        }

        static bool IsInsideFolder(string normChild, string normParent)
        {
            if (string.IsNullOrEmpty(normChild) || string.IsNullOrEmpty(normParent)) return false;
            string prefix = normParent.EndsWith("\\", StringComparison.Ordinal) ? normParent : (normParent + "\\");
            return normChild.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        static bool IsUnderAnyPrefix(string normPath, List<string> prefixes)
        {
            if (string.IsNullOrEmpty(normPath) || prefixes == null) return false;
            for (int i = 0; i < prefixes.Count; i++)
            {
                if (normPath.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static bool TryNormalizePath(string raw, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim().Trim('"');
            if (trimmed.Length < 3) return false;
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            if (!char.IsLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/')) return false;
            try
            {
                string full = Path.GetFullPath(trimmed).TrimEnd('\\');
                if (full.Length == 2 && char.IsLetter(full[0]) && full[1] == ':')
                    normalized = full + "\\";
                else
                    normalized = full;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool SafeFileExists(string path)
        {
            try { return File.Exists(path); } catch { return false; }
        }

        static bool SafeFileExistsNoReparse(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                return !CleanGuard.IsReparse(new FileInfo(path));
            }
            catch { return false; }
        }

        static string SafeGetFolder(Environment.SpecialFolder folder)
        {
            try { return Environment.GetFolderPath(folder) ?? ""; } catch { return ""; }
        }

        static string FirstNonEmpty(params string[] values)
        {
            if (values == null) return "";
            for (int i = 0; i < values.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(values[i]))
                    return values[i].Trim();
            }
            return "";
        }

        static DateTime GetLastWriteSafe(string path)
        {
            try { return Directory.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        static bool IsProtectedFirewallText(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("Defender", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("EdgeWebView", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("MsMpEng", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   s.IndexOf("NisSrv", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string ExtractFirewallField(string rule, string key)
        {
            string token = key + "=";
            foreach (var part in rule.Split('|'))
            {
                if (part.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    return part.Substring(token.Length).Trim();
            }
            return null;
        }

        static string LeftoverDedupKey(LeftoverItem item)
        {
            if (item == null) return "";
            if (string.Equals(item.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase))
                return (item.Path ?? "") + "|" + (item.RegistryValueName ?? "");
            string norm;
            return TryNormalizePath(item.Path, out norm) ? norm : (item.Path ?? "").Trim().TrimEnd('\\');
        }

        static int ConfidenceRank(string conf)
        {
            if (string.Equals(conf, "High", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(conf, "Medium", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(conf, "Low", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }
    }
}
