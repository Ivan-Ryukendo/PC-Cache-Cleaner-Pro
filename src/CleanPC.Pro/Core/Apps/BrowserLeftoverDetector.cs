using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class EdgeEvaluation
    {
        public bool EdgeSharedRuntimeProtected { get; set; }
        public string SharedRuntimeStatus { get; set; } = "";
        public bool CanSuggestUserDataReview { get; set; }
        public string UserDataWarning { get; set; } = "";
        public bool SuggestCopilotUninstall { get; set; }
    }

    /// <summary>
    /// Detects Edge/WebView2 shared runtime state, Copilot, and orphaned browser profile folders.
    /// Hard-locks EdgeCore, EdgeWebView, and EdgeUpdate whenever WebView2 or any EdgeUpdate client exists.
    /// </summary>
    public static class BrowserLeftoverDetector
    {
        const string EdgeGuid = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";
        const string WebView2Guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        public static EdgeEvaluation EvaluateEdgeState(
            bool edgeInstalled,
            bool webView2Installed,
            bool otherClientsExist,
            bool copilotInstalled,
            bool edgeUserDataExists,
            bool hasBookmarksOrLogins)
        {
            var eval = new EdgeEvaluation();
            eval.EdgeSharedRuntimeProtected = webView2Installed || otherClientsExist;

            if (eval.EdgeSharedRuntimeProtected)
            {
                eval.SharedRuntimeStatus =
                    "Protected — Microsoft EdgeWebView2 Runtime or another EdgeUpdate client is installed and shared by Windows apps. " +
                    "EdgeCore, EdgeWebView, and EdgeUpdate are locked and must NOT be removed.";
            }
            else if (edgeInstalled)
            {
                eval.SharedRuntimeStatus =
                    "Microsoft Edge is currently installed. EdgeCore, EdgeWebView, and EdgeUpdate are locked while Edge is present.";
            }
            else
            {
                eval.SharedRuntimeStatus =
                    "No Edge or EdgeWebView2 client detected in EdgeUpdate registry keys.";
            }

            eval.CanSuggestUserDataReview = !edgeInstalled && edgeUserDataExists;
            if (eval.CanSuggestUserDataReview)
            {
                eval.UserDataWarning = hasBookmarksOrLogins
                    ? "WARNING: This Edge User Data folder contains Bookmarks, Login Data, Cookies, or History. Export/back up before recycling."
                    : "Review carefully before recycling: deleting Edge User Data removes browser history, extensions, and local settings.";
            }
            else
            {
                eval.UserDataWarning = "";
            }

            eval.SuggestCopilotUninstall = copilotInstalled;
            return eval;
        }

        public static EdgeEvaluation GetCurrentEdgeEvaluation()
        {
            bool edgeInstalled, webView2Installed, otherClientsExist, copilotInstalled;
            string copilotCmd;
            InspectEdgeRegistry(out edgeInstalled, out webView2Installed, out otherClientsExist, out copilotInstalled, out copilotCmd);

            string edgeUserData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data");
            bool udExists = Directory.Exists(edgeUserData);
            bool hasData = udExists && HasChromiumUserData(edgeUserData);

            return EvaluateEdgeState(edgeInstalled, webView2Installed, otherClientsExist, copilotInstalled, udExists, hasData);
        }

        public static List<LeftoverItem> DetectAll()
        {
            var results = new List<LeftoverItem>();
            bool edgeInstalled, webView2Installed, otherClientsExist, copilotInstalled;
            string copilotCmd;
            InspectEdgeRegistry(out edgeInstalled, out webView2Installed, out otherClientsExist, out copilotInstalled, out copilotCmd);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            string edgeUserData = Path.Combine(localAppData, "Microsoft", "Edge", "User Data");
            bool udExists = Directory.Exists(edgeUserData);
            bool hasEdgeData = udExists && HasChromiumUserData(edgeUserData);

            var eval = EvaluateEdgeState(edgeInstalled, webView2Installed, otherClientsExist, copilotInstalled, udExists, hasEdgeData);

            // Surface EdgeCore, EdgeWebView, EdgeUpdate as strictly locked Protected rows when present
            bool lockShared = eval.EdgeSharedRuntimeProtected || edgeInstalled;
            string[] edgeRuntimeDirs =
            {
                Path.Combine(pf86, "Microsoft", "EdgeCore"),
                Path.Combine(pf86, "Microsoft", "EdgeWebView"),
                Path.Combine(pf86, "Microsoft", "EdgeUpdate"),
                Path.Combine(pf, "Microsoft", "EdgeCore"),
                Path.Combine(pf, "Microsoft", "EdgeWebView"),
                Path.Combine(pf, "Microsoft", "EdgeUpdate")
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in edgeRuntimeDirs)
            {
                if (!Directory.Exists(dir) || !seen.Add(dir)) continue;
                results.Add(new LeftoverItem
                {
                    IsChecked = false,
                    Kind = "BrowserData",
                    Name = Path.GetFileName(dir),
                    Path = dir,
                    SizeBytes = CleanOps.DirSize(dir, CancellationToken.None, null),
                    Confidence = "Protected",
                    LastModified = SafeLastWrite(dir),
                    CanClean = false,
                    RiskText = "Protected",
                    Reason = lockShared
                        ? eval.SharedRuntimeStatus
                        : "Shared Edge runtime folder kept locked by LeftoverGuard to prevent breaking WebView2 hardlinks."
                });
            }

            // Edge\User Data — ONLY reviewable (and never auto-checked)
            if (udExists && seen.Add(edgeUserData))
            {
                long sz = CleanOps.DirSize(edgeUserData, CancellationToken.None, null);
                if (eval.CanSuggestUserDataReview)
                {
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "BrowserData",
                        Name = "Microsoft Edge User Data",
                        Path = edgeUserData,
                        SizeBytes = sz,
                        Confidence = "Medium",
                        LastModified = SafeLastWrite(edgeUserData),
                        CanClean = true,
                        RiskText = "Review",
                        Reason = eval.UserDataWarning
                    });
                }
                else
                {
                    results.Add(new LeftoverItem
                    {
                        IsChecked = false,
                        Kind = "BrowserData",
                        Name = "Microsoft Edge User Data",
                        Path = edgeUserData,
                        SizeBytes = sz,
                        Confidence = "Protected",
                        LastModified = SafeLastWrite(edgeUserData),
                        CanClean = false,
                        RiskText = "Protected",
                        Reason = "Microsoft Edge is currently installed — active browser profile is protected."
                    });
                }
            }

            // Copilot — official uninstaller only (never raw-deletes hardlinked msedge.dll files!)
            if (eval.SuggestCopilotUninstall)
            {
                results.Add(new LeftoverItem
                {
                    IsChecked = false,
                    Kind = "Copilot",
                    Name = "Microsoft Copilot",
                    Path = "Microsoft Copilot (use official uninstaller)",
                    SizeBytes = 0,
                    Confidence = "Medium",
                    LastModified = DateTime.MinValue,
                    CanClean = false,
                    RiskText = "Review",
                    ActionCommand = string.IsNullOrEmpty(copilotCmd)
                        ? "Open Windows Settings > Apps > Installed apps and uninstall Microsoft Copilot (or run: Get-AppxPackage *Copilot* | Remove-AppxPackage)."
                        : ("Official uninstaller: " + copilotCmd),
                    Reason = "Copilot shares hardlinked runtime files with Edge/WebView2. Never raw-delete msedge.dll — use the official uninstaller or Windows Apps settings."
                });
            }

            // Other browsers
            AddBrowserCheck(results, seen, "Google Chrome",
                new[]
                {
                    Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe")
                },
                Path.Combine(localAppData, "Google", "Chrome", "User Data"),
                true);

            AddBrowserCheck(results, seen, "Brave Browser",
                new[]
                {
                    Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                    Path.Combine(pf86, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                    Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "Application", "brave.exe")
                },
                Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"),
                true);

            AddBrowserCheck(results, seen, "Vivaldi",
                new[]
                {
                    Path.Combine(pf, "Vivaldi", "Application", "vivaldi.exe"),
                    Path.Combine(localAppData, "Vivaldi", "Application", "vivaldi.exe")
                },
                Path.Combine(localAppData, "Vivaldi", "User Data"),
                true);

            AddBrowserCheck(results, seen, "Opera",
                new[]
                {
                    Path.Combine(localAppData, "Programs", "Opera", "opera.exe"),
                    Path.Combine(localAppData, "Programs", "Opera", "launcher.exe"),
                    Path.Combine(pf, "Opera", "opera.exe")
                },
                Path.Combine(appData, "Opera Software", "Opera Stable"),
                true);

            AddBrowserCheck(results, seen, "Opera GX",
                new[]
                {
                    Path.Combine(localAppData, "Programs", "Opera GX", "opera.exe"),
                    Path.Combine(localAppData, "Programs", "Opera GX", "launcher.exe"),
                    Path.Combine(pf, "Opera GX", "opera.exe")
                },
                Path.Combine(appData, "Opera Software", "Opera GX Stable"),
                true);

            AddBrowserCheck(results, seen, "Mozilla Firefox",
                new[]
                {
                    Path.Combine(pf, "Mozilla Firefox", "firefox.exe"),
                    Path.Combine(pf86, "Mozilla Firefox", "firefox.exe")
                },
                Path.Combine(appData, "Mozilla", "Firefox", "Profiles"),
                false);

            return results;
        }

        static void AddBrowserCheck(
            List<LeftoverItem> results,
            HashSet<string> seen,
            string browserName,
            string[] exeCandidates,
            string profilePath,
            bool isChromium)
        {
            if (string.IsNullOrEmpty(profilePath) || !Directory.Exists(profilePath) || !seen.Add(profilePath))
                return;

            bool installed = exeCandidates.Any(File.Exists);
            long sz = CleanOps.DirSize(profilePath, CancellationToken.None, null);
            bool hasUserData = isChromium ? HasChromiumUserData(profilePath) : HasFirefoxUserData(profilePath);

            if (installed)
            {
                results.Add(new LeftoverItem
                {
                    IsChecked = false,
                    Kind = "BrowserData",
                    Name = browserName + " Profile Data",
                    Path = profilePath,
                    SizeBytes = sz,
                    Confidence = "Protected",
                    LastModified = SafeLastWrite(profilePath),
                    CanClean = false,
                    RiskText = "Protected",
                    Reason = browserName + " is currently installed — active profile is protected."
                });
            }
            else
            {
                string why;
                bool canClean = LeftoverGuard.Check(profilePath, out why);
                string warn = hasUserData
                    ? "WARNING: " + browserName + " appears uninstalled, but this profile contains Bookmarks/Logins/History. Export or verify before recycling."
                    : browserName + " appears uninstalled. Review before recycling this profile folder.";

                results.Add(new LeftoverItem
                {
                    IsChecked = false,
                    Kind = "BrowserData",
                    Name = browserName + " Leftover Data",
                    Path = profilePath,
                    SizeBytes = sz,
                    Confidence = canClean ? "Medium" : "Protected",
                    LastModified = SafeLastWrite(profilePath),
                    CanClean = canClean,
                    RiskText = canClean ? "Review" : "Protected",
                    Reason = canClean ? warn : ("Blocked: " + why)
                });
            }
        }

        static bool HasChromiumUserData(string userDataDir)
        {
            try
            {
                string[] markers = { "Bookmarks", "Login Data", "History", "Cookies" };
                var profileDirs = new List<string>();
                string def = Path.Combine(userDataDir, "Default");
                if (Directory.Exists(def)) profileDirs.Add(def);
                foreach (var d in Directory.EnumerateDirectories(userDataDir, "Profile *"))
                    profileDirs.Add(d);

                foreach (var p in profileDirs)
                {
                    foreach (var m in markers)
                    {
                        if (File.Exists(Path.Combine(p, m))) return true;
                        if (m == "Cookies" && File.Exists(Path.Combine(p, "Network", "Cookies"))) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static bool HasFirefoxUserData(string profilesDir)
        {
            try
            {
                string[] markers = { "places.sqlite", "logins.json", "cookies.sqlite" };
                foreach (var d in Directory.EnumerateDirectories(profilesDir))
                {
                    foreach (var m in markers)
                    {
                        if (File.Exists(Path.Combine(d, m))) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static void InspectEdgeRegistry(
            out bool edgeInstalled,
            out bool webView2Installed,
            out bool otherClientsExist,
            out bool copilotInstalled,
            out string copilotCmd)
        {
            edgeInstalled = false;
            webView2Installed = false;
            otherClientsExist = false;
            copilotInstalled = false;
            copilotCmd = "";

            CheckEdgeUpdateClients(RegistryHive.LocalMachine, RegistryView.Registry64, ref edgeInstalled, ref webView2Installed, ref otherClientsExist);
            CheckEdgeUpdateClients(RegistryHive.LocalMachine, RegistryView.Registry32, ref edgeInstalled, ref webView2Installed, ref otherClientsExist);
            CheckEdgeUpdateClients(RegistryHive.CurrentUser, RegistryView.Default, ref edgeInstalled, ref webView2Installed, ref otherClientsExist);

            CheckCopilotUninstall(RegistryHive.LocalMachine, RegistryView.Registry64, ref copilotInstalled, ref copilotCmd);
            CheckCopilotUninstall(RegistryHive.LocalMachine, RegistryView.Registry32, ref copilotInstalled, ref copilotCmd);
            CheckCopilotUninstall(RegistryHive.CurrentUser, RegistryView.Default, ref copilotInstalled, ref copilotCmd);

            if (!copilotInstalled)
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages", false))
                    {
                        if (k != null)
                        {
                            foreach (var sub in k.GetSubKeyNames())
                            {
                                if (sub.StartsWith("Microsoft.Copilot", StringComparison.OrdinalIgnoreCase))
                                {
                                    copilotInstalled = true;
                                    copilotCmd = "Get-AppxPackage -Name 'Microsoft.Copilot*' | Remove-AppxPackage";
                                    break;
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        static void CheckEdgeUpdateClients(
            RegistryHive hive,
            RegistryView view,
            ref bool edgeInstalled,
            ref bool webView2Installed,
            ref bool otherClientsExist)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var clients = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients", false))
                {
                    if (clients == null) return;
                    foreach (var sub in clients.GetSubKeyNames())
                    {
                        try
                        {
                            using (var ck = clients.OpenSubKey(sub, false))
                            {
                                if (ck == null) continue;
                                string pv = (ck.GetValue("pv") as string ?? "").Trim();
                                bool hasVersion = !string.IsNullOrEmpty(pv) && pv != "0.0.0.0";
                                if (!hasVersion) continue;

                                if (string.Equals(sub, EdgeGuid, StringComparison.OrdinalIgnoreCase))
                                    edgeInstalled = true;
                                else if (string.Equals(sub, WebView2Guid, StringComparison.OrdinalIgnoreCase))
                                    webView2Installed = true;
                                else
                                    otherClientsExist = true;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static void CheckCopilotUninstall(RegistryHive hive, RegistryView view, ref bool copilotInstalled, ref string copilotCmd)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false))
                {
                    if (uninstall == null) return;
                    foreach (var sub in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = uninstall.OpenSubKey(sub, false))
                            {
                                if (k == null) continue;
                                string name = (k.GetValue("DisplayName") as string ?? "").Trim();
                                if (string.Equals(name, "Copilot", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(name, "Microsoft Copilot", StringComparison.OrdinalIgnoreCase))
                                {
                                    copilotInstalled = true;
                                    string cmd = (k.GetValue("UninstallString") as string ?? "").Trim();
                                    if (!string.IsNullOrEmpty(cmd) && string.IsNullOrEmpty(copilotCmd))
                                        copilotCmd = cmd;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static DateTime SafeLastWrite(string path)
        {
            try { return Directory.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }
    }
}
