using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class InstalledApp : ObservableObject
    {
        bool _isSelected;
        public bool IsSelected { get { return _isSelected; } set { Set(ref _isSelected, value); } }

        public string Name { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string Version { get; set; } = "";
        public string InstallDate { get; set; } = "";
        public string InstallLocation { get; set; } = "";
        public string DisplayIcon { get; set; } = "";
        public string UninstallString { get; set; } = "";
        public string QuietUninstallString { get; set; } = "";
        public long EstimatedSizeBytes { get; set; }
        public string EstimatedSizeText { get { return EstimatedSizeBytes > 0 ? Fmt.Size(EstimatedSizeBytes) : ""; } }
        public string RegistryKeyPath { get; set; } = "";
        public string Scope { get; set; } = "";
        public bool IsRunning { get; set; }
        public bool IsSystemComponent { get; set; }
        public string RunningText { get { return IsRunning ? "Running" : ""; } }
        public string RiskText { get { return IsSystemComponent ? "Protected" : "Optional"; } }

        public string TooltipTitle { get { return Name; } }
        public string TooltipWhat
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append("Desktop application registered in ").Append(Scope).Append(".");
                if (!string.IsNullOrEmpty(Publisher)) sb.Append(" Publisher: ").Append(Publisher).Append(".");
                if (!string.IsNullOrEmpty(Version)) sb.Append(" Version: ").Append(Version).Append(".");
                if (IsRunning) sb.Append(" Currently running — close it before uninstalling.");
                return sb.ToString();
            }
        }
        public string TooltipImpact
        {
            get
            {
                return IsSystemComponent
                    ? "Marked as a protected OS or shared runtime component. Removing it can break Windows features or other apps."
                    : "Runs the publisher's official uninstaller and lets you review leftover folders or registry keys afterward (files go to Recycle Bin; registry keys are backed up first).";
            }
        }
        public string TooltipRecommendation
        {
            get
            {
                if (IsSystemComponent) return "Keep (protected component).";
                if (IsRunning) return "Close the running application before uninstalling.";
                return "Safe to uninstall if you no longer use this program.";
            }
        }
        public string TooltipPaths
        {
            get
            {
                var lines = new List<string>();
                if (!string.IsNullOrEmpty(InstallLocation)) lines.Add(InstallLocation);
                if (!string.IsNullOrEmpty(RegistryKeyPath)) lines.Add(RegistryKeyPath);
                return string.Join(Environment.NewLine, lines);
            }
        }
    }

    public class AppxPackageItem : ObservableObject
    {
        bool _isSelected;
        public bool IsSelected
        {
            get { return _isSelected; }
            set { Set(ref _isSelected, IsProtectedSystem ? false : value); }
        }

        public string Name { get; set; } = "";
        public string PackageFullName { get; set; } = "";
        public string PackageFamilyName { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string Version { get; set; } = "";
        public string InstallLocation { get; set; } = "";
        public bool NonRemovable { get; set; }
        public bool IsFramework { get; set; }
        public bool IsProtectedSystem { get; set; }
        public string RiskText { get { return IsProtectedSystem ? "Protected" : "Optional"; } }
        public string StatusText { get { return IsProtectedSystem ? "Protected system/framework" : "Removable"; } }

        public string TooltipTitle { get { return Name; } }
        public string TooltipWhat
        {
            get
            {
                var tags = new List<string>();
                if (NonRemovable) tags.Add("non-removable");
                if (IsFramework) tags.Add("shared framework");
                if (IsProtectedSystem && tags.Count == 0) tags.Add("core Windows component");
                string kind = tags.Count > 0 ? string.Join(", ", tags) : "Windows Store / MSIX app";
                return "Package (" + kind + "): " + PackageFullName + (string.IsNullOrEmpty(Version) ? "" : " v" + Version);
            }
        }
        public string TooltipImpact
        {
            get
            {
                return IsProtectedSystem
                    ? "Removal and reset are hard-blocked to prevent breaking the Microsoft Store, shell, or other apps."
                    : "Remove uninstalls this app for the current user via Remove-AppxPackage. Reset clears its app data to factory state.";
            }
        }
        public string TooltipRecommendation
        {
            get { return IsProtectedSystem ? "Keep — required by Windows." : "Optional — remove only if you do not use this app."; }
        }
        public string TooltipPaths
        {
            get { return string.IsNullOrEmpty(InstallLocation) ? PackageFamilyName : InstallLocation; }
        }
    }

    /// <summary>Catalog of installed Win32 desktop programs and UWP/MSIX Appx packages, plus HTML/CSV export.</summary>
    public static class InstalledAppCatalog
    {
        static readonly string[] ProtectedAppxPrefixes =
        {
            "Microsoft.WindowsStore",
            "Microsoft.UI",
            "Microsoft.VCLibs",
            "Microsoft.NET",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.SecHealthUI",
            "Microsoft.AAD",
            "MicrosoftWindows.Client",
            "Microsoft.Windows.ShellExperienceHost",
            "Microsoft.Windows.StartMenuExperienceHost",
            "Microsoft.WebExperience"
        };

        static readonly HashSet<string> StopTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft", "windows", "app", "apps", "software", "inc", "llc", "corp", "corporation",
            "ltd", "limited", "co", "company", "gmbh", "the", "for", "and", "of", "by",
            "version", "ver", "setup", "installer", "install", "uninstall", "update", "updater",
            "client", "runtime", "helper", "service", "services", "launcher", "desktop",
            "x64", "x86", "amd64", "win32", "win64", "64bit", "32bit", "bit", "en", "us",
            "release", "stable", "preview", "beta", "common", "files", "program", "programs",
            "shared", "data", "local", "roaming", "system", "tools", "tool", "edition"
        };

        public static List<InstalledApp> ScanDesktopApps(CancellationToken ct)
        {
            var runningDirs = GetRunningExePaths();
            var list = new List<InstalledApp>();

            ScanUninstallHive(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM64", "HKLM", runningDirs, list, ct);
            ScanUninstallHive(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM32", "HKLM", runningDirs, list, ct);
            ScanUninstallHive(RegistryHive.CurrentUser, RegistryView.Default, "HKCU", "HKCU", runningDirs, list, ct);

            // Deduplicate cleanly, keeping the richest entry
            var byKey = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in list)
            {
                string key = (app.Name ?? "").Trim().ToLowerInvariant() + "|" + (app.Version ?? "").Trim().ToLowerInvariant() + "|" + (app.Scope ?? "");
                InstalledApp existing;
                if (!byKey.TryGetValue(key, out existing))
                {
                    byKey[key] = app;
                }
                else if (ScoreApp(app) > ScoreApp(existing))
                {
                    byKey[key] = app;
                }
            }

            // Cross-scope dedup when exact same Name + Version + non-empty InstallLocation exists
            var finalList = new List<InstalledApp>();
            var seenLoc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in byKey.Values.OrderByDescending(ScoreApp))
            {
                string loc = NormalizePath(app.InstallLocation);
                if (loc.Length > 3)
                {
                    string lk = (app.Name ?? "").Trim().ToLowerInvariant() + "|" + loc;
                    if (!seenLoc.Add(lk)) continue;
                }
                finalList.Add(app);
            }

            finalList.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return finalList;
        }

        static int ScoreApp(InstalledApp a)
        {
            int s = 0;
            if (!string.IsNullOrEmpty(a.UninstallString)) s += 4;
            if (!string.IsNullOrEmpty(a.QuietUninstallString)) s += 1;
            if (!string.IsNullOrEmpty(a.InstallLocation)) s += 2;
            if (a.EstimatedSizeBytes > 0) s += 2;
            if (!string.IsNullOrEmpty(a.Publisher)) s += 1;
            return s;
        }

        static void ScanUninstallHive(
            RegistryHive hive,
            RegistryView view,
            string scope,
            string hiveShort,
            List<string> runningExePaths,
            List<InstalledApp> results,
            CancellationToken ct)
        {
            const string subKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var uninstall = root.OpenSubKey(subKeyPath, false))
                {
                    if (uninstall == null) return;
                    string[] names;
                    try { names = uninstall.GetSubKeyNames(); } catch { return; }

                    foreach (string subName in names)
                    {
                        if (ct.IsCancellationRequested) break;
                        try
                        {
                            using (var k = uninstall.OpenSubKey(subName, false))
                            {
                                if (k == null) continue;
                                int sysComp = ReadInt(k.GetValue("SystemComponent"));
                                if (sysComp == 1) continue;

                                string displayName = (k.GetValue("DisplayName") as string ?? "").Trim();
                                if (string.IsNullOrEmpty(displayName)) continue;

                                string releaseType = (k.GetValue("ReleaseType") as string ?? "").Trim();
                                if (releaseType.Equals("Security Update", StringComparison.OrdinalIgnoreCase) ||
                                    releaseType.Equals("Hotfix", StringComparison.OrdinalIgnoreCase) ||
                                    releaseType.Equals("Update Rollup", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                string parentKey = (k.GetValue("ParentKeyName") as string ?? "").Trim();
                                if (!string.IsNullOrEmpty(parentKey)) continue;

                                string uninst = (k.GetValue("UninstallString") as string ?? "").Trim();
                                string quiet = (k.GetValue("QuietUninstallString") as string ?? "").Trim();
                                if (string.IsNullOrEmpty(uninst) && string.IsNullOrEmpty(quiet)) continue;

                                string publisher = (k.GetValue("Publisher") as string ?? "").Trim();
                                string version = (k.GetValue("DisplayVersion") as string ?? "").Trim();
                                string rawDate = (k.GetValue("InstallDate") as string ?? "").Trim();
                                string installLoc = (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                                string displayIcon = (k.GetValue("DisplayIcon") as string ?? "").Trim();
                                long sizeKb = ReadLong(k.GetValue("EstimatedSize"));
                                long sizeBytes = sizeKb > 0 ? sizeKb * 1024L : 0;

                                bool isProtected = IsProtectedDesktopApp(displayName, subName);
                                bool isRunning = IsAppRunning(installLoc, runningExePaths);

                                string viewPrefix = scope == "HKLM32"
                                    ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\"
                                    : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";

                                results.Add(new InstalledApp
                                {
                                    Name = displayName,
                                    Publisher = publisher,
                                    Version = version,
                                    InstallDate = FormatInstallDate(rawDate),
                                    InstallLocation = installLoc,
                                    DisplayIcon = displayIcon,
                                    UninstallString = uninst,
                                    QuietUninstallString = quiet,
                                    EstimatedSizeBytes = sizeBytes,
                                    RegistryKeyPath = hiveShort + @"\" + viewPrefix + subName,
                                    Scope = scope,
                                    IsRunning = isRunning,
                                    IsSystemComponent = isProtected
                                });
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("ScanUninstallHive " + scope, e);
            }
        }

        static bool IsProtectedDesktopApp(string name, string keyName)
        {
            if (string.Equals(keyName, "Microsoft EdgeWebView", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.IndexOf("Edge WebView2 Runtime", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("EdgeWebView2", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static List<string> GetRunningExePaths()
        {
            var list = new List<string>();
            Process[] procs = null;
            try { procs = Process.GetProcesses(); } catch { return list; }
            foreach (var p in procs)
            {
                try
                {
                    string exe = p.MainModule != null ? p.MainModule.FileName : null;
                    if (!string.IsNullOrWhiteSpace(exe))
                        list.Add(NormalizePath(exe));
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return list;
        }

        static bool IsAppRunning(string installLoc, List<string> runningExePaths)
        {
            string normLoc = NormalizePath(installLoc);
            if (normLoc.Length < 4 || normLoc[1] != ':') return false;
            string lower = normLoc.Substring(3).ToLowerInvariant();
            string[] segs = lower.Split('\\');
            if (segs.Length <= 1) return false;
            if (segs[0] == "windows" || (segs[0] == "users" && segs.Length <= 3)) return false;

            string prefix = normLoc + "\\";
            for (int i = 0; i < runningExePaths.Count; i++)
            {
                if (runningExePaths[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static string FormatInstallDate(string raw)
        {
            if (raw != null && raw.Length == 8 && raw.All(char.IsDigit))
                return raw.Substring(0, 4) + "-" + raw.Substring(4, 2) + "-" + raw.Substring(6, 2);
            return raw ?? "";
        }

        static int ReadInt(object val)
        {
            if (val == null) return 0;
            try { return Convert.ToInt32(val); } catch { return 0; }
        }

        static long ReadLong(object val)
        {
            if (val == null) return 0;
            try { return Convert.ToInt64(val); } catch { return 0; }
        }

        static string NormalizePath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            try { return Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\'); }
            catch { return p.Trim().Trim('"').TrimEnd('\\'); }
        }

        public static List<AppxPackageItem> ScanAppxPackages(CancellationToken ct)
        {
            var list = new List<AppxPackageItem>();
            if (ct.IsCancellationRequested) return list;

            const string psArgs = "-NoProfile -NonInteractive -Command \"Get-AppxPackage | Select-Object Name,PackageFullName,PackageFamilyName,Publisher,Version,InstallLocation,NonRemovable,IsFramework | ConvertTo-Json -Compress\"";
            int exitCode;
            string raw = Proc.Run("powershell.exe", psArgs, 45000, out exitCode);
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(raw)) return list;

            string json = ExtractJsonPayload(raw);
            if (string.IsNullOrEmpty(json)) return list;

            object parsed;
            try { parsed = Json.Parse(json); }
            catch (Exception e) { Log.Error("ScanAppxPackages json", e); return list; }

            var items = new List<Dictionary<string, object>>();
            var single = parsed as Dictionary<string, object>;
            if (single != null)
            {
                items.Add(single);
            }
            else
            {
                var arr = parsed as object[];
                if (arr != null)
                {
                    foreach (var o in arr)
                    {
                        var d = o as Dictionary<string, object>;
                        if (d != null) items.Add(d);
                    }
                }
            }

            foreach (var d in items)
            {
                if (ct.IsCancellationRequested) break;
                string name = Str(d, "Name");
                string full = Str(d, "PackageFullName");
                if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(full)) continue;
                bool nonRemovable = Bool(d, "NonRemovable");
                bool isFramework = Bool(d, "IsFramework");
                bool protectedPrefix = IsProtectedAppxName(name);

                list.Add(new AppxPackageItem
                {
                    Name = name,
                    PackageFullName = full,
                    PackageFamilyName = Str(d, "PackageFamilyName"),
                    Publisher = CleanAppxPublisher(Str(d, "Publisher")),
                    Version = Str(d, "Version"),
                    InstallLocation = Str(d, "InstallLocation"),
                    NonRemovable = nonRemovable,
                    IsFramework = isFramework,
                    IsProtectedSystem = nonRemovable || isFramework || protectedPrefix
                });
            }

            list.Sort((a, b) =>
            {
                int cmp = a.IsProtectedSystem.CompareTo(b.IsProtectedSystem);
                if (cmp != 0) return cmp;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        static string ExtractJsonPayload(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int idxObj = raw.IndexOf('{');
            int idxArr = raw.IndexOf('[');
            int start = -1;
            char open = '\0', close = '\0';
            if (idxObj >= 0 && (idxArr < 0 || idxObj < idxArr))
            {
                start = idxObj; open = '{'; close = '}';
            }
            else if (idxArr >= 0)
            {
                start = idxArr; open = '['; close = ']';
            }
            if (start < 0) return "";
            int end = raw.LastIndexOf(close);
            if (end <= start) return "";
            string slice = raw.Substring(start, end - start + 1).Trim();
            if (slice.Length < 2 || slice[0] != open) return "";
            return slice;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }

        static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(v.ToString(), out b) && b;
        }

        static string CleanAppxPublisher(string pub)
        {
            if (string.IsNullOrEmpty(pub)) return "";
            var m = Regex.Match(pub, @"CN=([^,]+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim().Trim('"') : pub;
        }

        public static bool IsProtectedAppxName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            for (int i = 0; i < ProtectedAppxPrefixes.Length; i++)
            {
                if (name.StartsWith(ProtectedAppxPrefixes[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static string NormalizeToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string cleaned = Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
            return cleaned;
        }

        public static string CompactToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");
        }

        public static IEnumerable<string> ExtractDistinctTokens(string s)
        {
            var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(s)) return res;

            string norm = NormalizeToken(s);
            if (norm.Length >= 3) res.Add(norm);
            string compact = CompactToken(s);
            if (compact.Length >= 4) res.Add(compact);

            string[] parts = norm.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                if (p.Length < 4) continue;
                if (StopTokens.Contains(p)) continue;
                if (p.All(char.IsDigit)) continue;
                res.Add(p);
            }
            return res;
        }

        /// <summary>
        /// Collects normalized tokens from installed apps, Appx packages, running processes,
        /// Windows services, and Start Menu shortcuts to reduce false positives in orphan detection.
        /// </summary>
        public static HashSet<string> GetKnownInstalledTokens(IEnumerable<InstalledApp> apps, IEnumerable<AppxPackageItem> appx)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addText = text =>
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                string rawTrim = text.Trim();
                tokens.Add(rawTrim);
                foreach (var t in ExtractDistinctTokens(rawTrim))
                    tokens.Add(t);
            };

            if (apps != null)
            {
                foreach (var a in apps)
                {
                    if (a == null) continue;
                    addText(a.Name);
                    addText(a.Publisher);
                    if (!string.IsNullOrWhiteSpace(a.InstallLocation))
                    {
                        try
                        {
                            string leaf = Path.GetFileName(a.InstallLocation.TrimEnd('\\'));
                            if (!string.IsNullOrWhiteSpace(leaf) && !StopTokens.Contains(leaf))
                                addText(leaf);
                        }
                        catch { }
                    }
                }
            }

            if (appx != null)
            {
                foreach (var p in appx)
                {
                    if (p == null) continue;
                    addText(p.Name);
                    addText(p.Publisher);
                    if (!string.IsNullOrEmpty(p.PackageFamilyName))
                    {
                        int u = p.PackageFamilyName.IndexOf('_');
                        string prefix = u > 0 ? p.PackageFamilyName.Substring(0, u) : p.PackageFamilyName;
                        addText(prefix);
                    }
                }
            }

            // Running processes
            Process[] procs = null;
            try { procs = Process.GetProcesses(); } catch { }
            if (procs != null)
            {
                foreach (var p in procs)
                {
                    try
                    {
                        addText(p.ProcessName);
                        try
                        {
                            string exe = p.MainModule != null ? p.MainModule.FileName : null;
                            if (!string.IsNullOrEmpty(exe))
                            {
                                string dir = Path.GetFileName(Path.GetDirectoryName(exe) ?? "");
                                if (!string.IsNullOrEmpty(dir) && !StopTokens.Contains(dir))
                                    addText(dir);
                            }
                        }
                        catch { }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }

            // Windows services
            ServiceController[] svcs = null;
            try { svcs = ServiceController.GetServices(); } catch { }
            if (svcs != null)
            {
                foreach (var s in svcs)
                {
                    try
                    {
                        addText(s.ServiceName);
                        addText(s.DisplayName);
                    }
                    catch { }
                    finally { try { s.Dispose(); } catch { } }
                }
            }

            // Start Menu shortcuts
            string[] startRoots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            };
            foreach (var sr in startRoots)
            {
                if (string.IsNullOrEmpty(sr) || !Directory.Exists(sr)) continue;
                try
                {
                    var stack = new Stack<Tuple<string, int>>();
                    stack.Push(Tuple.Create(sr, 0));
                    while (stack.Count > 0)
                    {
                        var cur = stack.Pop();
                        try
                        {
                            foreach (var f in Directory.EnumerateFiles(cur.Item1, "*.lnk"))
                            {
                                addText(Path.GetFileNameWithoutExtension(f));
                            }
                            if (cur.Item2 < 3)
                            {
                                foreach (var d in Directory.EnumerateDirectories(cur.Item1))
                                {
                                    if (!CleanGuard.IsReparse(new DirectoryInfo(d)))
                                    {
                                        addText(Path.GetFileName(d));
                                        stack.Push(Tuple.Create(d, cur.Item2 + 1));
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return tokens;
        }

        public static void ExportCatalogHtml(string path, IList<InstalledApp> apps, IList<AppxPackageItem> appx)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Installed Programs Catalog - PC Cache Cleaner Pro</title>");
            sb.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;background:#f7f9fb;color:#1b1b1b}h1,h2{margin:16px 0 8px}table{border-collapse:collapse;width:100%;margin-bottom:24px;background:#fff}th,td{border:1px solid #d0d7de;padding:6px 10px;text-align:left;font-size:13px}th{background:#eaeef2}tr:nth-child(even){background:#f6f8fa}.meta{color:#57606a;font-size:12px}</style>");
            sb.AppendLine("</head><body>");
            sb.AppendLine("<h1>Installed Applications Catalog</h1>");
            sb.AppendLine("<p class=\"meta\">Generated " + Fmt.Html(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) + " by " + Fmt.Html(AppInfo.Name) + "</p>");

            int appCount = apps != null ? apps.Count : 0;
            sb.AppendLine("<h2>Desktop Programs (" + appCount + ")</h2>");
            sb.AppendLine("<table><tr><th>Name</th><th>Publisher</th><th>Version</th><th>Install Date</th><th>Est. Size</th><th>Scope</th><th>Install Location</th></tr>");
            if (apps != null)
            {
                foreach (var a in apps)
                {
                    sb.Append("<tr><td>").Append(Fmt.Html(a.Name))
                      .Append("</td><td>").Append(Fmt.Html(a.Publisher))
                      .Append("</td><td>").Append(Fmt.Html(a.Version))
                      .Append("</td><td>").Append(Fmt.Html(a.InstallDate))
                      .Append("</td><td>").Append(Fmt.Html(a.EstimatedSizeText))
                      .Append("</td><td>").Append(Fmt.Html(a.Scope))
                      .Append("</td><td>").Append(Fmt.Html(a.InstallLocation))
                      .AppendLine("</td></tr>");
                }
            }
            sb.AppendLine("</table>");

            int appxCount = appx != null ? appx.Count : 0;
            sb.AppendLine("<h2>Windows Apps / UWP / MSIX (" + appxCount + ")</h2>");
            sb.AppendLine("<table><tr><th>Name</th><th>Publisher</th><th>Version</th><th>Protection</th><th>Package Full Name</th></tr>");
            if (appx != null)
            {
                foreach (var p in appx)
                {
                    sb.Append("<tr><td>").Append(Fmt.Html(p.Name))
                      .Append("</td><td>").Append(Fmt.Html(p.Publisher))
                      .Append("</td><td>").Append(Fmt.Html(p.Version))
                      .Append("</td><td>").Append(Fmt.Html(p.RiskText))
                      .Append("</td><td>").Append(Fmt.Html(p.PackageFullName))
                      .AppendLine("</td></tr>");
                }
            }
            sb.AppendLine("</table></body></html>");

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        public static void ExportCatalogCsv(string path, IList<InstalledApp> apps, IList<AppxPackageItem> appx)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Type,Name,Publisher,Version,InstallDate,SizeBytes,ScopeOrStatus,LocationOrPackage");
            if (apps != null)
            {
                foreach (var a in apps)
                {
                    sb.Append("Desktop,").Append(Fmt.Csv(a.Name))
                      .Append(",").Append(Fmt.Csv(a.Publisher))
                      .Append(",").Append(Fmt.Csv(a.Version))
                      .Append(",").Append(Fmt.Csv(a.InstallDate))
                      .Append(",").Append(a.EstimatedSizeBytes)
                      .Append(",").Append(Fmt.Csv(a.Scope))
                      .Append(",").Append(Fmt.Csv(a.InstallLocation))
                      .AppendLine();
                }
            }
            if (appx != null)
            {
                foreach (var p in appx)
                {
                    sb.Append("Appx,").Append(Fmt.Csv(p.Name))
                      .Append(",").Append(Fmt.Csv(p.Publisher))
                      .Append(",").Append(Fmt.Csv(p.Version))
                      .Append(",").Append(Fmt.Csv(""))
                      .Append(",0")
                      .Append(",").Append(Fmt.Csv(p.RiskText))
                      .Append(",").Append(Fmt.Csv(p.PackageFullName))
                      .AppendLine();
                }
            }

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }
    }
}
