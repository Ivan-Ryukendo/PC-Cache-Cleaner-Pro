using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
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
                if (string.Equals(Kind, "Registry", StringComparison.OrdinalIgnoreCase))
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

            var fsRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")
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

                // 1. Remaining InstallLocation itself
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

                // 2. AppData / ProgramData roots
                foreach (var root in fsRoots)
                {
                    if (ct.IsCancellationRequested || string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    try
                    {
                        foreach (var di in new DirectoryInfo(root).EnumerateDirectories())
                        {
                            if (ct.IsCancellationRequested) break;
                            if (CleanGuard.IsReparse(di)) continue;
                            if (ProtectedVendorDirs.Contains(di.Name)) continue;
                            if (remainingTokens.Contains(InstalledAppCatalog.NormalizeToken(di.Name)) ||
                                remainingTokens.Contains(InstalledAppCatalog.CompactToken(di.Name)))
                                continue;

                            string conf = MatchConfidence(di.Name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                            if (conf == null) continue;

                            string why;
                            if (!LeftoverGuard.Check(di.FullName, out why)) continue;
                            if (!seen.Add(di.FullName)) continue;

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

                // 3. Registry leftovers: HKCU\Software & HKLM\Software
                ScanRegSoftwareRoot(RegistryHive.CurrentUser, RegistryView.Default, "HKCU", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, seen, results, ct);
                ScanRegSoftwareRoot(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, seen, results, ct);
                ScanRegSoftwareRoot(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM", @"SOFTWARE", anchor, fullNorm, compactName, locLeafNorm, remainingTokens, seen, results, ct);
            }

            results.Sort((a, b) =>
            {
                int cmp = ConfidenceRank(a.Confidence).CompareTo(ConfidenceRank(b.Confidence));
                if (cmp != 0) return cmp;
                return b.SizeBytes.CompareTo(a.SizeBytes);
            });
            return results;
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
            HashSet<string> seen,
            List<LeftoverItem> results,
            CancellationToken ct)
        {
            string displayPrefix = (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32)
                ? hiveLabel + @"\SOFTWARE\WOW6432Node\"
                : hiveLabel + @"\" + softwareSub + @"\";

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
                        if (ProtectedVendorDirs.Contains(name)) continue;
                        if (name.Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Policies", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("RegisteredApplications", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Clients", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("ODBC", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string norm = InstalledAppCatalog.NormalizeToken(name);
                        string compact = InstalledAppCatalog.CompactToken(name);
                        if (remainingTokens.Contains(norm) || remainingTokens.Contains(compact)) continue;

                        string conf = MatchConfidence(name, fullNorm, compactName, locLeafNorm, anchor.Tokens, remainingTokens);
                        if (conf == null) continue;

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

                        DateTime lastWrite = GetTreeLastWrite(di, ct);
                        if (minIdleDays > 0 && lastWrite > cutoffUtc) continue;

                        long sz = CleanOps.DirSize(di.FullName, ct, null);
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
