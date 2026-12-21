using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public enum LeftoverScanMode { Safe, Moderate, Advanced }

    public class LeftoverItem : ObservableObject
    {
        bool _isChecked;
        public bool IsChecked
        {
            get { return _isChecked; }
            set { Set(ref _isChecked, (!CanClean || string.Equals(RiskText, "Protected", StringComparison.OrdinalIgnoreCase)) ? false : value); }
        }

        public string Kind { get; set; } = "Folder";
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public long SizeBytes { get; set; }
        public string SizeText { get { return Kind == "Registry" || Kind == "Copilot" ? "" : Fmt.Size(SizeBytes); } }
        public string Confidence { get; set; } = "Low";
        public DateTime LastModified { get; set; }
        public string LastModifiedText
        {
            get { return LastModified == DateTime.MinValue ? "" : LastModified.ToLocalTime().ToString("yyyy-MM-dd"); }
        }
        public bool CanClean { get; set; } = true;
        public string Reason { get; set; } = "";
        public string RiskText { get; set; } = "Review";
        public string ActionCommand { get; set; } = "";
        public string RegistryValueName { get; set; } = "";

        public string TooltipTitle { get { return string.IsNullOrEmpty(Name) ? Path : Name; } }
        public string TooltipWhat
        {
            get
            {
                return Kind + " (" + Confidence + " confidence). " + (string.IsNullOrEmpty(Reason) ? "Potential leftover item." : Reason);
            }
        }
        public string TooltipImpact
        {
            get
            {
                if (!CanClean || string.Equals(RiskText, "Protected", StringComparison.OrdinalIgnoreCase))
                    return "Locked as protected — CleanPC Pro will not delete or modify this item.";
                if (string.Equals(Kind, "Registry", StringComparison.OrdinalIgnoreCase) || string.Equals(Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase))
                    return "Backed up to Backup Center first before deleting. You can restore it if needed.";
                if (string.Equals(Kind, "BrowserData", StringComparison.OrdinalIgnoreCase))
                    return "Moved to the Recycle Bin. May contain Bookmarks, History, Cookies, or saved Logins.";
                return "Moved to the Recycle Bin only (never permanently deleted), so you can restore it if another program still needs it.";
            }
        }
        public string TooltipRecommendation
        {
            get
            {
                if (!CanClean || string.Equals(RiskText, "Protected", StringComparison.OrdinalIgnoreCase))
                    return "Keep — protected or shared by Windows/apps.";
                if (string.Equals(Confidence, "High", StringComparison.OrdinalIgnoreCase))
                    return "Review and recycle/remove if you are finished with the uninstalled app.";
                return "Carefully verify you no longer need this before checking it.";
            }
        }
        public string TooltipPaths
        {
            get
            {
                return string.IsNullOrEmpty(ActionCommand) ? Path : (Path + Environment.NewLine + ActionCommand);
            }
        }
    }

    /// <summary>Finds leftover folders/registry keys after uninstall and orphaned AppData folders.</summary>
    public static class OrphanLeftoverScanner
    {
        static readonly HashSet<string> ProtectedVendorDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft", "windows", "windowsapps", "google", "mozilla", "nvidia", "nvidia corporation",
            "amd", "ati", "intel", "adobe", "apple", "apple computer", "realtek", "dolby", "qualcomm",
            "broadcom", "dell", "hp", "hewlett-packard", "lenovo", "asus", "acer", "msi", "gigabyte",
            "razer", "logitech", "corsair", "steelseries", "valve", "steam",
            "packages", "temp", "tmp", "caches", "cache", "programs", "common files",
            "reference assemblies", "internet explorer", "windows defender", "windows mail",
            "windows media player", "windows nt", "windows powershell", "windows security",
            "msbuild", "dotnet", "cleanpc-pro", "cleanpc-pro-data", "history", "inetcache",
            "low", "virtualstore", "crashdumps", "d3dscache", "connecteddevicesplatform", "comms",
            "peerdistreppub", "publishers", "iconcache", "fontcache", "speech", "diagnostics",
            "elevateddiagnostics", "package cache", "assembly", "regid.1991-06.com.microsoft",
            "use", "usoshared", "usoprivate", "softwaredistribution", "edgecore", "edgewebview", "edgeupdate"
        };

        public static List<LeftoverItem> ScanAfterUninstall(
            IList<UninstallAnchor> anchors,
            IList<InstalledApp> remainingApps,
            CancellationToken ct)
        {
            return ScanAfterUninstall(anchors, remainingApps, LeftoverScanMode.Moderate, ct);
        }

        public static List<LeftoverItem> ScanAfterUninstall(
            IList<UninstallAnchor> anchors,
            IList<InstalledApp> remainingApps,
            LeftoverScanMode mode,
            CancellationToken ct)
        {
            var results = new List<LeftoverItem>();
            if (anchors == null || anchors.Count == 0) return results;

            var remainingTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (remainingApps != null)
            {
                foreach (var app in remainingApps)
                {
                    if (app == null) continue;
                    foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(app.Name)) remainingTokens.Add(t);
                    if (!string.IsNullOrEmpty(app.InstallLocation))
                    {
                        try
                        {
                            string leaf = Path.GetFileName(app.InstallLocation.TrimEnd('\\'));
                            foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(leaf)) remainingTokens.Add(t);
                        }
                        catch { }
                    }
                }
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var fsRoots = new[]
            {
                localAppData,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")
            };

            var programRoots = new List<string>();
            if (!string.IsNullOrEmpty(localAppData)) programRoots.Add(Path.Combine(localAppData, "Programs"));
            string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
            if (string.IsNullOrEmpty(pf64)) pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(pf64)) programRoots.Add(pf64);
            if (!string.IsNullOrEmpty(pf86) && !string.Equals(pf86, pf64, StringComparison.OrdinalIgnoreCase)) programRoots.Add(pf86);

            var shortcutRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var anchor in anchors)
            {
                if (ct.IsCancellationRequested || anchor == null) continue;
                string fullNorm = InstalledAppCatalog.NormalizeToken(anchor.Name);
                string compactName = InstalledAppCatalog.CompactToken(anchor.Name);
                string locLeaf = "";
                try
                {
                    if (!string.IsNullOrWhiteSpace(anchor.InstallLocation))
                        locLeaf = Path.GetFileName(anchor.InstallLocation.TrimEnd('\\'));
                }
                catch { }
                string locLeafNorm = InstalledAppCatalog.NormalizeToken(locLeaf);

                // SAFE (1): Remaining InstallLocation itself
                if (!string.IsNullOrWhiteSpace(anchor.InstallLocation) && Directory.Exists(anchor.InstallLocation))
                {
                    string why;
                    if (LeftoverGuard.Check(anchor.InstallLocation, out why) && seen.Add(anchor.InstallLocation))
                    {
                        long sz = CleanOps.DirSize(anchor.InstallLocation, ct, null);
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Name = Path.GetFileName(anchor.InstallLocation.TrimEnd('\\')),
                            Path = anchor.InstallLocation,
                            SizeBytes = sz,
                            Confidence = "High",
                            LastModified = GetLastWriteSafe(anchor.InstallLocation),
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Install folder remained after uninstalling '" + anchor.Name + "'."
                        });
                    }
                }

                // SAFE (2): Remaining Uninstall registry key (e.g. broken or forced uninstall)
                if (!string.IsNullOrWhiteSpace(anchor.RegistryKeyPath) && RegistryKeyExists(anchor.RegistryKeyPath) && seen.Add(anchor.RegistryKeyPath))
                {
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "Registry",
                        Name = anchor.Name + " (Uninstall entry)",
                        Path = anchor.RegistryKeyPath,
                        SizeBytes = 0,
                        Confidence = "High",
                        LastModified = DateTime.MinValue,
                        CanClean = true,
                        RiskText = "Review",
                        Reason = "Uninstall registry entry remained for '" + anchor.Name + "'. Backed up before deletion."
                    });
                }

                // SAFE (3): Start Menu & Desktop .lnk shortcuts pointing into InstallLocation or exact app name
                ScanShortcutLeftovers(shortcutRoots, anchor, fullNorm, compactName, seen, results, ct);

                // SAFE (4) & MODERATE (8) & ADVANCED (10): AppData / ProgramData roots (exact 2-level <Publisher>\<Product> + top-level)
                ScanFsRootsForAnchor(fsRoots, anchor, fullNorm, compactName, locLeafNorm, remainingTokens, mode, seen, results, ct);

                // SAFE (5) & MODERATE (8): HKCU\Software & HKLM\Software (exact 2-level <Publisher>\<Product> + top-level)
                ScanRegSoftwareRoot(RegistryHive.CurrentUser, RegistryView.Default, "HKCU", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, mode, seen, results, ct);
                ScanRegSoftwareRoot(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, mode, seen, results, ct);
                ScanRegSoftwareRoot(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, mode, seen, results, ct);

                if (mode != LeftoverScanMode.Safe)
                {
                    // MODERATE (6 & 7): Local\Programs\<App>, Program Files\<App>, Program Files (x86)\<App>
                    ScanProgramRootsForAnchor(programRoots, anchor, fullNorm, compactName, locLeafNorm, remainingTokens, mode, seen, results, ct);

                    // MODERATE (9): Leftover Run startup values pointing inside InstallLocation
                    ScanRunValuesForAnchor(RegistryHive.CurrentUser, RegistryView.Default, "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", anchor, seen, results, ct);
                    ScanRunValuesForAnchor(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", anchor, seen, results, ct);
                    ScanRunValuesForAnchor(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", anchor, seen, results, ct);
                }
            }

            results.Sort((a, b) =>
            {
                int cmp = ConfidenceRank(a.Confidence).CompareTo(ConfidenceRank(b.Confidence));
                if (cmp != 0) return cmp;
                return b.SizeBytes.CompareTo(a.SizeBytes);
            });
            return results;
        }

        /// <summary>Testable helper for unit tests: scans the provided filesystem roots (including 2-level Publisher\Product).</summary>
        public static List<LeftoverItem> ScanAfterUninstallInRoots(
            UninstallAnchor anchor,
            IEnumerable<string> fsRoots,
            LeftoverScanMode mode,
            CancellationToken ct)
        {
            var results = new List<LeftoverItem>();
            if (anchor == null || fsRoots == null) return results;
            string fullNorm = InstalledAppCatalog.NormalizeToken(anchor.Name);
            string compactName = InstalledAppCatalog.CompactToken(anchor.Name);
            string locLeaf = "";
            try { if (!string.IsNullOrWhiteSpace(anchor.InstallLocation)) locLeaf = Path.GetFileName(anchor.InstallLocation.TrimEnd('\\')); } catch { }
            string locLeafNorm = InstalledAppCatalog.NormalizeToken(locLeaf);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ScanFsRootsForAnchor(fsRoots, anchor, fullNorm, compactName, locLeafNorm, remaining, mode, seen, results, ct);
            results.Sort((a, b) =>
            {
                int cmp = ConfidenceRank(a.Confidence).CompareTo(ConfidenceRank(b.Confidence));
                if (cmp != 0) return cmp;
                return b.SizeBytes.CompareTo(a.SizeBytes);
            });
            return results;
        }

        static void ScanFsRootsForAnchor(
            IEnumerable<string> fsRoots,
            UninstallAnchor anchor,
            string fullNorm,
            string compactName,
            string locLeafNorm,
            HashSet<string> remainingTokens,
            LeftoverScanMode mode,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            if (fsRoots == null) return;
            string pubNorm = InstalledAppCatalog.NormalizeToken(anchor.Publisher ?? "");
            string pubCompact = InstalledAppCatalog.CompactToken(anchor.Publisher ?? "");

            foreach (var root in fsRoots)
            {
                if (ct.IsCancellationRequested || string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var di in new DirectoryInfo(root).EnumerateDirectories())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (CleanGuard.IsReparse(di)) continue;

                        string dirNorm = InstalledAppCatalog.NormalizeToken(di.Name);
                        string dirCompact = InstalledAppCatalog.CompactToken(di.Name);

                        // Safe (4): Exact 2-level <Publisher>\<Product> (safe even under major vendor names because we only inspect the child folder)
                        bool pubMatch = !string.IsNullOrEmpty(pubNorm) && pubNorm.Length >= 3 &&
                            (string.Equals(dirNorm, pubNorm, StringComparison.OrdinalIgnoreCase) ||
                             (pubCompact.Length >= 4 && string.Equals(dirCompact, pubCompact, StringComparison.OrdinalIgnoreCase)) ||
                             pubNorm.Contains(dirNorm) && dirNorm.Length >= 4);
                        if (pubMatch || ProtectedVendorDirs.Contains(di.Name))
                        {
                            if (pubMatch)
                            {
                                try
                                {
                                    foreach (var child in di.EnumerateDirectories())
                                    {
                                        if (ct.IsCancellationRequested) break;
                                        if (CleanGuard.IsReparse(child)) continue;
                                        if (ProtectedVendorDirs.Contains(child.Name)) continue;
                                        if (remainingTokens.Contains(InstalledAppCatalog.NormalizeToken(child.Name)) ||
                                            remainingTokens.Contains(InstalledAppCatalog.CompactToken(child.Name)))
                                            continue;
                                        string childConf = MatchConfidence(child.Name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                                        if (childConf == null || !IsAllowedByMode(childConf, mode)) continue;
                                        string childWhy;
                                        if (!LeftoverGuard.Check(child.FullName, out childWhy) || !seen.Add(child.FullName)) continue;
                                        long csz = CleanOps.DirSize(child.FullName, ct, null);
                                        results.Add(new LeftoverItem
                                        {
                                            IsChecked = false,
                                            Kind = "Folder",
                                            Name = di.Name + "\\" + child.Name,
                                            Path = child.FullName,
                                            SizeBytes = csz,
                                            Confidence = childConf,
                                            LastModified = GetTreeLastWrite(child, ct),
                                            CanClean = true,
                                            RiskText = "Review",
                                            Reason = "Matched publisher\\product folder for '" + anchor.Name + "' (" + childConf + " confidence)."
                                        });
                                    }
                                }
                                catch { }
                            }
                            if (ProtectedVendorDirs.Contains(di.Name)) continue;
                        }

                        if (remainingTokens.Contains(dirNorm) || remainingTokens.Contains(dirCompact)) continue;

                        string conf = MatchConfidence(di.Name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                        if (conf == null || !IsAllowedByMode(conf, mode)) continue;
                        if (mode == LeftoverScanMode.Safe && conf != "High") continue;

                        string why;
                        if (!LeftoverGuard.Check(di.FullName, out why) || !seen.Add(di.FullName)) continue;

                        long sz = CleanOps.DirSize(di.FullName, ct, null);
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Name = di.Name,
                            Path = di.FullName,
                            SizeBytes = sz,
                            Confidence = conf,
                            LastModified = GetTreeLastWrite(di, ct),
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Matched uninstalled app '" + anchor.Name + "' (" + conf + " confidence)."
                        });
                    }
                }
                catch { }
            }
        }

        static void ScanProgramRootsForAnchor(
            IEnumerable<string> programRoots,
            UninstallAnchor anchor,
            string fullNorm,
            string compactName,
            string locLeafNorm,
            HashSet<string> remainingTokens,
            LeftoverScanMode mode,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            foreach (var root in programRoots)
            {
                if (ct.IsCancellationRequested || string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var di in new DirectoryInfo(root).EnumerateDirectories())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (CleanGuard.IsReparse(di)) continue;
                        if (ProtectedVendorDirs.Contains(di.Name)) continue;
                        string dirNorm = InstalledAppCatalog.NormalizeToken(di.Name);
                        string dirCompact = InstalledAppCatalog.CompactToken(di.Name);
                        if (remainingTokens.Contains(dirNorm) || remainingTokens.Contains(dirCompact)) continue;

                        string conf = MatchConfidence(di.Name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                        if (conf == null || !IsAllowedByMode(conf, mode)) continue;

                        string why;
                        if (!LeftoverGuard.Check(di.FullName, out why) || !seen.Add(di.FullName)) continue;

                        long sz = CleanOps.DirSize(di.FullName, ct, null);
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Name = di.Name,
                            Path = di.FullName,
                            SizeBytes = sz,
                            Confidence = conf,
                            LastModified = GetTreeLastWrite(di, ct),
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Program folder matched '" + anchor.Name + "' (" + conf + " confidence)."
                        });
                    }
                }
                catch { }
            }
        }

        static void ScanShortcutLeftovers(
            IEnumerable<string> shortcutRoots,
            UninstallAnchor anchor,
            string fullNorm,
            string compactName,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string locPrefix = "";
            if (!string.IsNullOrWhiteSpace(anchor.InstallLocation))
            {
                try { locPrefix = Path.GetFullPath(anchor.InstallLocation).TrimEnd('\\') + "\\"; } catch { }
            }
            foreach (var root in shortcutRoots)
            {
                if (ct.IsCancellationRequested || string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var fi in new DirectoryInfo(root).EnumerateFiles("*.lnk", SearchOption.AllDirectories))
                    {
                        if (ct.IsCancellationRequested) break;
                        if (CleanGuard.IsReparse(fi)) continue;
                        string baseName = Path.GetFileNameWithoutExtension(fi.Name);
                        string norm = InstalledAppCatalog.NormalizeToken(baseName);
                        string compact = InstalledAppCatalog.CompactToken(baseName);
                        bool nameExact = (fullNorm.Length >= 3 && string.Equals(norm, fullNorm, StringComparison.OrdinalIgnoreCase)) ||
                                         (compactName.Length >= 4 && string.Equals(compact, compactName, StringComparison.OrdinalIgnoreCase));
                        bool targetMatch = false;
                        if (!nameExact && locPrefix.Length > 4)
                        {
                            string target = ResolveLnkTarget(fi.FullName);
                            if (!string.IsNullOrEmpty(target) && target.StartsWith(locPrefix, StringComparison.OrdinalIgnoreCase))
                                targetMatch = true;
                        }
                        if (!nameExact && !targetMatch) continue;
                        string why;
                        if (!LeftoverGuard.CheckShortcutFile(fi.FullName, out why) || !seen.Add(fi.FullName)) continue;
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Shortcut",
                            Name = fi.Name,
                            Path = fi.FullName,
                            SizeBytes = fi.Length,
                            Confidence = "High",
                            LastModified = fi.LastWriteTimeUtc,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = targetMatch ? ("Shortcut points inside removed folder of '" + anchor.Name + "'.") : ("Shortcut name exactly matches '" + anchor.Name + "'.")
                        });
                    }
                }
                catch { }
            }
        }

        static string ResolveLnkTarget(string lnkPath)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return null;
                object shell = Activator.CreateInstance(t);
                try
                {
                    object shortcut = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                    if (shortcut == null) return null;
                    try
                    {
                        object tp = shortcut.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null);
                        string s = tp as string;
                        return string.IsNullOrWhiteSpace(s) ? null : s;
                    }
                    finally { if (System.Runtime.InteropServices.Marshal.IsComObject(shortcut)) System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut); }
                }
                finally { if (System.Runtime.InteropServices.Marshal.IsComObject(shell)) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
            }
            catch { return null; }
        }

        static void ScanRunValuesForAnchor(
            RegistryHive hive,
            RegistryView view,
            string hiveLabel,
            string subKey,
            UninstallAnchor anchor,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(anchor.InstallLocation)) return;
            string locPrefix;
            try { locPrefix = Path.GetFullPath(anchor.InstallLocation).TrimEnd('\\') + "\\"; } catch { return; }
            if (locPrefix.Length <= 4) return;
            try
            {
                string openPath = subKey;
                if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
                    openPath.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
                {
                    openPath = @"SOFTWARE\" + openPath.Substring(@"SOFTWARE\WOW6432Node\".Length);
                }
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var k = baseKey.OpenSubKey(openPath, false))
                {
                    if (k == null) return;
                    string fullKey = hiveLabel + @"\" + subKey;
                    foreach (var valName in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested || string.IsNullOrEmpty(valName)) continue;
                        string raw = Convert.ToString(k.GetValue(valName) ?? "");
                        string exe = SafeRegistryScanner.ParseCommandExe(raw);
                        if (string.IsNullOrEmpty(exe)) continue;
                        if (!exe.StartsWith(locPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        string id = fullKey + "|" + valName;
                        if (!seen.Add(id)) continue;
                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "RegistryValue",
                            Name = valName + " (Run value)",
                            Path = fullKey,
                            RegistryValueName = valName,
                            SizeBytes = 0,
                            Confidence = "High",
                            LastModified = DateTime.MinValue,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Startup entry points inside '" + anchor.InstallLocation + "'. Backed up before deleting this single value."
                        });
                    }
                }
            }
            catch { }
        }

        static bool RegistryKeyExists(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            int idx = fullPath.IndexOf('\\');
            if (idx <= 0 || idx >= fullPath.Length - 1) return false;
            string hiveName = fullPath.Substring(0, idx).ToUpperInvariant();
            string subPath = fullPath.Substring(idx + 1).Trim('\\');
            RegistryHive hive;
            RegistryView view = RegistryView.Default;
            if (hiveName == "HKCU" || hiveName == "HKEY_CURRENT_USER") hive = RegistryHive.CurrentUser;
            else if (hiveName == "HKLM" || hiveName == "HKEY_LOCAL_MACHINE")
            {
                hive = RegistryHive.LocalMachine;
                view = subPath.IndexOf(@"WOW6432Node\", StringComparison.OrdinalIgnoreCase) >= 0 ? RegistryView.Registry32 : RegistryView.Registry64;
            }
            else return false;
            try
            {
                if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
                    subPath.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
                    subPath = @"SOFTWARE\" + subPath.Substring(@"SOFTWARE\WOW6432Node\".Length);
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var k = baseKey.OpenSubKey(subPath, false))
                    return k != null;
            }
            catch { return false; }
        }

        static bool IsAllowedByMode(string confidence, LeftoverScanMode mode)
        {
            if (mode == LeftoverScanMode.Safe) return string.Equals(confidence, "High", StringComparison.OrdinalIgnoreCase);
            if (mode == LeftoverScanMode.Moderate) return !string.Equals(confidence, "Low", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        static void ScanRegSoftwareRoot(
            RegistryHive hive,
            RegistryView view,
            string hiveLabel,
            string softwareSub,
            UninstallAnchor anchor,
            string fullNorm,
            string compactName,
            string locLeafNorm,
            HashSet<string> remainingTokens,
            LeftoverScanMode mode,
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string displayPrefix = (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32)
                ? hiveLabel + @"\SOFTWARE\WOW6432Node\"
                : hiveLabel + @"\" + softwareSub + @"\";
            string pubNorm = InstalledAppCatalog.NormalizeToken(anchor.Publisher ?? "");
            string pubCompact = InstalledAppCatalog.CompactToken(anchor.Publisher ?? "");

            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var sw = baseKey.OpenSubKey(softwareSub, false))
                {
                    if (sw == null) return;
                    string[] names;
                    try { names = sw.GetSubKeyNames(); } catch { return; }

                    foreach (var name in names)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (name.Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Policies", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("RegisteredApplications", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Clients", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("ODBC", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string norm = InstalledAppCatalog.NormalizeToken(name);
                        string compact = InstalledAppCatalog.CompactToken(name);

                        // Safe (5): Exact 2-level HKCU/HKLM SOFTWARE\<Publisher>\<Product>
                        bool pubMatch = !string.IsNullOrEmpty(pubNorm) && pubNorm.Length >= 3 &&
                            (string.Equals(norm, pubNorm, StringComparison.OrdinalIgnoreCase) ||
                             (pubCompact.Length >= 4 && string.Equals(compact, pubCompact, StringComparison.OrdinalIgnoreCase)));
                        if (pubMatch)
                        {
                            try
                            {
                                using (var pubKey = sw.OpenSubKey(name, false))
                                {
                                    if (pubKey != null)
                                    {
                                        foreach (var childName in pubKey.GetSubKeyNames())
                                        {
                                            if (ct.IsCancellationRequested) break;
                                            if (ProtectedVendorDirs.Contains(childName)) continue;
                                            if (remainingTokens.Contains(InstalledAppCatalog.NormalizeToken(childName)) ||
                                                remainingTokens.Contains(InstalledAppCatalog.CompactToken(childName))) continue;
                                            string childConf = MatchConfidence(childName, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                                            if (childConf == null || !IsAllowedByMode(childConf, mode)) continue;
                                            string childFull = displayPrefix + name + @"\" + childName;
                                            if (!seen.Add(childFull)) continue;
                                            results.Add(new LeftoverItem
                                            {
                                                IsChecked = false,
                                                Kind = "Registry",
                                                Name = name + @"\" + childName,
                                                Path = childFull,
                                                SizeBytes = 0,
                                                Confidence = childConf,
                                                LastModified = DateTime.MinValue,
                                                CanClean = true,
                                                RiskText = "Review",
                                                Reason = "Registry publisher\\product key matched '" + anchor.Name + "' (" + childConf + " confidence). Backed up before deletion."
                                            });
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        if (ProtectedVendorDirs.Contains(name)) continue;
                        if (remainingTokens.Contains(norm) || remainingTokens.Contains(compact)) continue;

                        string conf = MatchConfidence(name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                        if (conf == null || !IsAllowedByMode(conf, mode)) continue;
                        if (mode == LeftoverScanMode.Safe && conf != "High") continue;

                        string fullRegPath = displayPrefix + name;
                        if (!seen.Add(fullRegPath)) continue;

                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Registry",
                            Name = name,
                            Path = fullRegPath,
                            SizeBytes = 0,
                            Confidence = conf,
                            LastModified = DateTime.MinValue,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "Registry key matched uninstalled app '" + anchor.Name + "' (" + conf + " confidence). Backed up before deletion."
                        });
                    }
                }
            }
            catch { }
        }

        static string MatchConfidence(
            string candidateName,
            string fullNorm,
            string compactName,
            string locLeafNorm,
            List<string> anchorTokens,
            HashSet<string> remainingTokens)
        {
            string cNorm = InstalledAppCatalog.NormalizeToken(candidateName);
            string cCompact = InstalledAppCatalog.CompactToken(candidateName);
            if (cNorm.Length < 3) return null;

            if ((fullNorm.Length >= 3 && string.Equals(cNorm, fullNorm, StringComparison.OrdinalIgnoreCase)) ||
                (compactName.Length >= 4 && string.Equals(cCompact, compactName, StringComparison.OrdinalIgnoreCase)) ||
                (locLeafNorm.Length >= 3 && string.Equals(cNorm, locLeafNorm, StringComparison.OrdinalIgnoreCase)))
            {
                return "High";
            }

            if (anchorTokens != null)
            {
                foreach (var t in anchorTokens)
                {
                    if (t.Length < 4) continue;
                    if (remainingTokens != null && remainingTokens.Contains(t)) continue;
                    if (string.Equals(cNorm, t, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cCompact, t, StringComparison.OrdinalIgnoreCase))
                        return "Medium";
                }
                foreach (var t in anchorTokens)
                {
                    if (t.Length < 5) continue;
                    if (remainingTokens != null && remainingTokens.Contains(t)) continue;
                    if (cNorm.Contains(t) || (cCompact.Length >= 5 && t.Contains(cCompact)))
                        return "Low";
                }
            }
            return null;
        }

        static int ConfidenceRank(string conf)
        {
            if (string.Equals(conf, "High", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(conf, "Medium", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(conf, "Low", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        public static List<LeftoverItem> ScanOrphanedAppData(ISet<string> knownTokens, int minIdleDays, CancellationToken ct)
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            };
            return ScanOrphanedInRoots(roots, knownTokens, minIdleDays, ct);
        }

        /// <summary>
        /// Scans immediate subfolders in the given roots for idle directories (older than minIdleDays)
        /// that have no match in knownNames and are not protected vendor/system folders.
        /// </summary>
        public static List<LeftoverItem> ScanOrphanedInRoots(
            IEnumerable<string> roots,
            ISet<string> knownNames,
            int minIdleDays,
            CancellationToken ct)
        {
            var results = new List<LeftoverItem>();
            if (roots == null) return results;

            var normalizedKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var compactKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (knownNames != null)
            {
                foreach (var k in knownNames)
                {
                    if (string.IsNullOrWhiteSpace(k)) continue;
                    normalizedKnown.Add(k.Trim());
                    string n = InstalledAppCatalog.NormalizeToken(k);
                    if (n.Length >= 3) normalizedKnown.Add(n);
                    string c = InstalledAppCatalog.CompactToken(k);
                    if (c.Length >= 4) compactKnown.Add(c);
                }
            }

            DateTime cutoffUtc = minIdleDays > 0 ? DateTime.UtcNow.AddDays(-minIdleDays) : DateTime.MaxValue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                DirectoryInfo rootDi;
                try
                {
                    rootDi = new DirectoryInfo(root);
                    if (CleanGuard.IsReparse(rootDi)) continue;
                }
                catch { continue; }

                IEnumerable<DirectoryInfo> children;
                try { children = rootDi.EnumerateDirectories(); }
                catch { continue; }

                foreach (var di in children)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if (CleanGuard.IsReparse(di)) continue;
                        if (ProtectedVendorDirs.Contains(di.Name)) continue;

                        if (IsKnownFolder(di.Name, normalizedKnown, compactKnown)) continue;

                        string why;
                        if (!LeftoverGuard.Check(di.FullName, out why)) continue;
                        if (!seen.Add(di.FullName)) continue;

                        DateTime lastWrite = DateTime.MinValue;
                        long sz = -1;
                        var warm = VolumeIndexCache.TryGetWarmForPath(di.FullName);
                        if (warm != null)
                        {
                            long logical, alloc;
                            DateTime modUtc;
                            if (warm.TryGetDirSizeAndLatestMod(di.FullName, out logical, out alloc, out modUtc))
                            {
                                sz = logical;
                                lastWrite = modUtc;
                            }
                        }
                        if (sz < 0)
                        {
                            lastWrite = GetTreeLastWrite(di, ct);
                            if (minIdleDays > 0 && lastWrite > cutoffUtc) continue;
                            sz = CleanOps.DirSize(di.FullName, ct, null);
                        }
                        else if (minIdleDays > 0 && lastWrite > cutoffUtc)
                        {
                            continue;
                        }
                        int idleDays = (int)Math.Max(0, (DateTime.UtcNow - lastWrite).TotalDays);

                        results.Add(new LeftoverItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Name = di.Name,
                            Path = di.FullName,
                            SizeBytes = sz,
                            Confidence = "Low",
                            LastModified = lastWrite,
                            CanClean = true,
                            RiskText = "Review",
                            Reason = "No matching installed app, Appx, process, service, or Start Menu entry; idle ~" + idleDays + " day(s)."
                        });
                    }
                    catch { }
                }
            }

            results.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
            return results;
        }

        static bool IsKnownFolder(string folderName, HashSet<string> normalizedKnown, HashSet<string> compactKnown)
        {
            if (string.IsNullOrWhiteSpace(folderName)) return true;
            if (normalizedKnown.Contains(folderName.Trim())) return true;
            string norm = InstalledAppCatalog.NormalizeToken(folderName);
            if (norm.Length > 0 && normalizedKnown.Contains(norm)) return true;
            string compact = InstalledAppCatalog.CompactToken(folderName);
            if (compact.Length >= 4 && compactKnown.Contains(compact)) return true;

            foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(folderName))
            {
                if (t.Length >= 4 && (normalizedKnown.Contains(t) || compactKnown.Contains(t)))
                    return true;
            }
            return false;
        }

        static DateTime GetLastWriteSafe(string path)
        {
            try { return Directory.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        static DateTime GetTreeLastWrite(DirectoryInfo root, CancellationToken ct)
        {
            DateTime latest = DateTime.MinValue;
            try { latest = root.LastWriteTimeUtc; } catch { }
            int visited = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(root);
            while (stack.Count > 0 && visited < 400 && !ct.IsCancellationRequested)
            {
                var cur = stack.Pop();
                try
                {
                    foreach (var fi in cur.EnumerateFileSystemInfos())
                    {
                        visited++;
                        if (CleanGuard.IsReparse(fi)) continue;
                        try
                        {
                            DateTime lw = fi.LastWriteTimeUtc;
                            if (lw > latest) latest = lw;
                        }
                        catch { }
                        if ((fi.Attributes & FileAttributes.Directory) != 0 && stack.Count < 64)
                            stack.Push((DirectoryInfo)fi);
                        if (visited >= 400) break;
                    }
                }
                catch { }
            }
            return latest;
        }
    }
}
