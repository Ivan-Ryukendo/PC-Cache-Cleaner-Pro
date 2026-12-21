using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanPC.Pro
{
    public class OldDownloadItem : ObservableObject, ITickable
    {
        bool _isChecked;
        public bool IsChecked { get { return _isChecked; } set { Set(ref _isChecked, value); } }

        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Extension { get; set; } = "";
        public long SizeBytes { get; set; }
        public string SizeText { get { return Fmt.Size(SizeBytes); } }
        public int AgeDays { get; set; }
        public string ModifiedText { get; set; } = "";
        public string InstalledHint { get; set; } = OldDownloadsScanner.HintUnmatched;
        public string RiskText { get; set; } = "Review";

        public string TooltipTitle
        {
            get { return string.IsNullOrEmpty(Name) ? FullPath : Name; }
        }

        public string TooltipWhat
        {
            get
            {
                string kind = string.IsNullOrEmpty(Extension) ? "Downloaded" : Extension;
                string age = AgeDays == 1 ? "1 day ago" : AgeDays + " days ago";
                return kind + " file in " + Folder + ", last modified " + ModifiedText + " (" + age + "). " + InstalledHint + ".";
            }
        }

        public string TooltipImpact
        {
            get
            {
                return "Moved to the Recycle Bin only (never permanently deleted). You can restore it from the Recycle Bin if you need this installer or archive again.";
            }
        }

        public string TooltipRecommendation
        {
            get
            {
                return string.Equals(InstalledHint, OldDownloadsScanner.HintMatched, StringComparison.OrdinalIgnoreCase)
                    ? "Review before ticking — a matching application appears to be installed, so this setup file may no longer be needed."
                    : "Review before ticking — keep if you still need this offline installer, backup, or archive.";
            }
        }

        public string TooltipPaths
        {
            get { return FullPath; }
        }
    }

    /// <summary>
    /// Scans the user's Downloads folder (and optional custom folders) for old installer and archive files.
    /// Every item starts unchecked, and cleanup moves selected files to the Recycle Bin ONLY.
    /// </summary>
    public static class OldDownloadsScanner
    {
        internal const string HintMatched = "Matching app appears installed";
        internal const string HintUnmatched = "Old installer / archive";

        static readonly Guid FolderIdDownloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath(
            [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);

        static readonly HashSet<string> InstallerExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msix", ".msixbundle", ".iso", ".img",
            ".zip", ".7z", ".rar", ".tar", ".gz", ".cab", ".vsix"
        };

        static readonly HashSet<string> StopTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft", "windows", "app", "apps", "software", "inc", "llc", "corp", "corporation",
            "ltd", "limited", "co", "company", "gmbh", "the", "for", "and", "of", "by",
            "version", "ver", "setup", "installer", "install", "uninstall", "update", "updater",
            "client", "runtime", "helper", "service", "services", "launcher", "desktop",
            "x64", "x86", "amd64", "arm64", "win32", "win64", "64bit", "32bit", "bit", "en", "us",
            "release", "stable", "preview", "beta", "alpha", "common", "files", "program", "programs",
            "shared", "data", "local", "roaming", "system", "tools", "tool", "edition",
            "online", "offline", "portable", "official", "download", "downloads", "archive", "backup",
            "free", "full", "plus", "home", "pack", "bundle", "patch", "hotfix", "driver", "drivers",
            "english", "intl", "multi", "lang", "final", "user"
        };

        static readonly string[] InstallerSuffixes =
        {
            "uninstall", "installer", "portable", "updater", "install", "update", "setup"
        };

        public static List<OldDownloadItem> ScanFolder(
            string dir,
            int minAgeDays,
            IList<InstalledApp> installedCatalog,
            CancellationToken ct)
        {
            var results = new List<OldDownloadItem>();
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(dir)) return results;

            string rootNorm = NormalizePath(dir);
            if (string.IsNullOrEmpty(rootNorm)) return results;

            DirectoryInfo rootInfo;
            try
            {
                rootInfo = new DirectoryInfo(rootNorm);
                if (!rootInfo.Exists || CleanGuard.IsReparse(rootInfo)) return results;
                if (CleanGuard.IsExcluded(rootNorm)) return results;
            }
            catch
            {
                return results;
            }

            DateTime nowUtc = DateTime.UtcNow;
            DateTime cutoffUtc = ComputeCutoffUtc(nowUtc, minAgeDays);
            HashSet<string> installedTokens = BuildInstalledTokens(installedCatalog);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Top level + max 1 subdirectory level.
            var dirsToScan = new List<string> { rootNorm };
            try
            {
                foreach (var sub in rootInfo.EnumerateDirectories())
                {
                    if (ct.IsCancellationRequested) return SortBySizeDesc(results);
                    try
                    {
                        if (CleanGuard.IsReparse(sub)) continue;
                        string subNorm = NormalizePath(sub.FullName);
                        if (string.IsNullOrEmpty(subNorm)) continue;
                        if (CleanGuard.IsExcluded(subNorm)) continue;
                        dirsToScan.Add(subNorm);
                    }
                    catch { }
                }
            }
            catch { }

            for (int i = 0; i < dirsToScan.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                string currentDir = dirsToScan[i];

                IEnumerable<FileInfo> files;
                try { files = new DirectoryInfo(currentDir).EnumerateFiles(); }
                catch { continue; }

                try
                {
                    foreach (var fi in files)
                    {
                        if (ct.IsCancellationRequested) break;
                        try
                        {
                            if (CleanGuard.IsReparse(fi)) continue;

                            string ext = (Path.GetExtension(fi.Name) ?? "").ToLowerInvariant();
                            if (!InstallerExtensions.Contains(ext)) continue;

                            DateTime lastWriteUtc = fi.LastWriteTimeUtc;
                            if (lastWriteUtc > cutoffUtc) continue;

                            string fullPath = NormalizePath(fi.FullName);
                            if (string.IsNullOrEmpty(fullPath)) continue;
                            if (CleanGuard.IsExcluded(fullPath)) continue;
                            if (!seenPaths.Add(fullPath)) continue;

                            long sizeBytes = fi.Length;
                            int ageDays = (int)Math.Max(0, (nowUtc - lastWriteUtc).TotalDays);
                            string modifiedText = fi.LastWriteTime.ToString("yyyy-MM-dd");
                            string stem = Path.GetFileNameWithoutExtension(fi.Name) ?? "";
                            bool matched = MatchesInstalled(stem, installedTokens);

                            results.Add(new OldDownloadItem
                            {
                                IsChecked = false,
                                Name = fi.Name,
                                FullPath = fullPath,
                                Folder = fi.DirectoryName ?? currentDir,
                                Extension = ext,
                                SizeBytes = sizeBytes,
                                AgeDays = ageDays,
                                ModifiedText = modifiedText,
                                InstalledHint = matched ? HintMatched : HintUnmatched,
                                RiskText = "Review"
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return SortBySizeDesc(results);
        }

        public static List<OldDownloadItem> ScanDefaultAndCustom(
            IEnumerable<string> extraFolders,
            int minAgeDays,
            IList<InstalledApp> installedCatalog,
            CancellationToken ct)
        {
            var results = new List<OldDownloadItem>();
            if (ct.IsCancellationRequested) return results;

            var folders = new List<string>();
            var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addFolder = raw =>
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string norm = NormalizePath(raw);
                if (string.IsNullOrEmpty(norm)) return;
                if (seenFolders.Add(norm)) folders.Add(norm);
            };

            addFolder(ResolveDownloadsFolder());
            if (extraFolders != null)
            {
                foreach (var folder in extraFolders)
                    addFolder(folder);
            }

            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders)
            {
                if (ct.IsCancellationRequested) break;
                var found = ScanFolder(folder, minAgeDays, installedCatalog, ct);
                foreach (var item in found)
                {
                    if (item == null || string.IsNullOrEmpty(item.FullPath)) continue;
                    if (seenFiles.Add(item.FullPath))
                        results.Add(item);
                }
            }

            return SortBySizeDesc(results);
        }

        public static void RecycleSelected(
            IEnumerable<OldDownloadItem> items,
            out int recycled,
            out long freed,
            out List<string> errors)
        {
            recycled = 0;
            freed = 0;
            errors = new List<string>();
            if (items == null) return;

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.FullPath)) continue;

                string fullPath = NormalizePath(item.FullPath);
                if (string.IsNullOrEmpty(fullPath))
                {
                    errors.Add(item.FullPath + ": BLOCKED: invalid path");
                    continue;
                }
                if (!seenPaths.Add(fullPath)) continue;

                string why;
                if (!CleanGuard.CheckUserFile(fullPath, out why))
                {
                    errors.Add(fullPath + ": BLOCKED: " + why);
                    continue;
                }

                long sizeBytes = item.SizeBytes > 0 ? item.SizeBytes : 0;
                try
                {
                    var fi = new FileInfo(fullPath);
                    if (!fi.Exists)
                    {
                        errors.Add(fullPath + ": file no longer exists");
                        continue;
                    }
                    if (CleanGuard.IsReparse(fi))
                    {
                        errors.Add(fullPath + ": BLOCKED: reparse point is not allowed");
                        continue;
                    }
                    sizeBytes = fi.Length;
                }
                catch (Exception e)
                {
                    errors.Add(fullPath + ": BLOCKED: " + e.Message);
                    continue;
                }

                // Recycle Bin ONLY (never permanent delete).
                string rc = Native.RecyclePath(fullPath);
                if (rc == null)
                {
                    recycled++;
                    freed += sizeBytes;
                    Log.Write("OLD DOWNLOADS recycled: " + fullPath + " (" + sizeBytes + " B)");
                }
                else
                {
                    errors.Add(fullPath + ": " + rc);
                }
            }
        }

        static string ResolveDownloadsFolder()
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                int hr = SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out ptr);
                if (hr == 0 && ptr != IntPtr.Zero)
                {
                    string path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
            }
            catch { }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
            }

            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                    return Path.Combine(userProfile, "Downloads");
            }
            catch { }

            try
            {
                string envProfile = Environment.GetEnvironmentVariable("USERPROFILE");
                if (!string.IsNullOrWhiteSpace(envProfile))
                    return Path.Combine(envProfile, "Downloads");
            }
            catch { }

            return "";
        }

        static DateTime ComputeCutoffUtc(DateTime nowUtc, int minAgeDays)
        {
            if (minAgeDays <= 0) return nowUtc;
            try { return nowUtc.AddDays(-minAgeDays); }
            catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
        }

        static HashSet<string> BuildInstalledTokens(IList<InstalledApp> installedCatalog)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (installedCatalog == null) return tokens;

            for (int i = 0; i < installedCatalog.Count; i++)
            {
                var app = installedCatalog[i];
                if (app == null || string.IsNullOrWhiteSpace(app.Name)) continue;

                AddNormalizedTokens(app.Name, false, tokens);
                string compact = InstalledAppCatalog.CompactToken(app.Name);
                if (IsUsableToken(compact))
                    tokens.Add(compact);
            }

            return tokens;
        }

        static bool MatchesInstalled(string fileStem, HashSet<string> installedTokens)
        {
            if (installedTokens == null || installedTokens.Count == 0 || string.IsNullOrWhiteSpace(fileStem))
                return false;

            var stemTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddNormalizedTokens(fileStem, true, stemTokens);
            foreach (var token in stemTokens)
            {
                if (installedTokens.Contains(token)) return true;
            }
            return false;
        }

        static void AddNormalizedTokens(string text, bool stripInstallerSuffix, HashSet<string> target)
        {
            string norm = InstalledAppCatalog.NormalizeToken(text);
            if (string.IsNullOrEmpty(norm)) return;

            string[] parts = norm.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (IsUsableToken(part))
                    target.Add(part);

                if (stripInstallerSuffix && part.Length > 8)
                {
                    for (int s = 0; s < InstallerSuffixes.Length; s++)
                    {
                        string suffix = InstallerSuffixes[s];
                        if (part.Length > suffix.Length + 3 &&
                            part.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        {
                            string prefix = part.Substring(0, part.Length - suffix.Length);
                            if (IsUsableToken(prefix))
                                target.Add(prefix);
                            break;
                        }
                    }
                }
            }
        }

        static bool IsUsableToken(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length < 4) return false;
            if (StopTokens.Contains(token)) return false;
            if (token.All(char.IsDigit)) return false;
            return true;
        }

        static List<OldDownloadItem> SortBySizeDesc(List<OldDownloadItem> items)
        {
            return items
                .OrderByDescending(i => i.SizeBytes)
                .ThenBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string full = Path.GetFullPath(path.Trim());
                string trimmed = full.TrimEnd('\\');
                if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
                return trimmed;
            }
            catch
            {
                return "";
            }
        }
    }
}
