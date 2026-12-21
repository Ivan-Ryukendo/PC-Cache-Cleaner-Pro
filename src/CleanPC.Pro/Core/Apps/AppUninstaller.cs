using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class UninstallAnchor
    {
        public string Name { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string InstallLocation { get; set; } = "";
        public string RegistryKeyPath { get; set; } = "";
        public List<string> Tokens { get; set; } = new List<string>();
    }

    /// <summary>Safe launcher for official desktop/Appx uninstallers and guarded leftover cleanup.</summary>
    public static class AppUninstaller
    {
        public static UninstallAnchor CaptureAnchor(InstalledApp app)
        {
            var anchor = new UninstallAnchor();
            if (app == null) return anchor;
            anchor.Name = app.Name ?? "";
            anchor.Publisher = app.Publisher ?? "";
            anchor.InstallLocation = (app.InstallLocation ?? "").Trim().Trim('"');
            anchor.RegistryKeyPath = app.RegistryKeyPath ?? "";

            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(anchor.Name))
                tokens.Add(t);
            if (!string.IsNullOrWhiteSpace(anchor.InstallLocation))
            {
                try
                {
                    string leaf = Path.GetFileName(anchor.InstallLocation.TrimEnd('\\'));
                    foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(leaf))
                        tokens.Add(t);
                }
                catch { }
            }
            anchor.Tokens = tokens.ToList();
            return anchor;
        }

        /// <summary>Builds a scan anchor for Forced Uninstall (broken, portable, or already-removed apps).</summary>
        public static UninstallAnchor BuildForcedAnchor(string appName, string folderPath)
        {
            string cleanName = (appName ?? "").Trim();
            string cleanDir = (folderPath ?? "").Trim().Trim('"');
            if (cleanName.Length == 0 && cleanDir.Length > 0)
            {
                try { cleanName = Path.GetFileName(cleanDir.TrimEnd('\\')); } catch { cleanName = ""; }
            }
            var anchor = new UninstallAnchor
            {
                Name = cleanName,
                InstallLocation = cleanDir
            };
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(cleanName)) tokens.Add(t);
            if (!string.IsNullOrEmpty(cleanDir))
            {
                try
                {
                    string leaf = Path.GetFileName(cleanDir.TrimEnd('\\'));
                    foreach (var t in InstalledAppCatalog.ExtractDistinctTokens(leaf)) tokens.Add(t);
                }
                catch { }
            }
            anchor.Tokens = tokens.ToList();
            return anchor;
        }

        public static List<LockHolder> FindAppProcesses(InstalledApp app)
        {
            if (app == null) return new List<LockHolder>();
            return FindProcessesMatching(app.InstallLocation, app.Name);
        }

        public static List<LockHolder> FindProcessesInFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return new List<LockHolder>();
            return FindProcessesMatching(folderPath, null);
        }

        static List<LockHolder> FindProcessesMatching(string folderPath, string appName)
        {
            var result = new List<LockHolder>();
            string normDir = "";
            if (!string.IsNullOrWhiteSpace(folderPath))
            {
                try { normDir = Path.GetFullPath(folderPath.Trim().Trim('"')).TrimEnd('\\') + "\\"; } catch { }
            }
            string nameNorm = string.IsNullOrWhiteSpace(appName) ? "" : InstalledAppCatalog.NormalizeToken(appName);
            string nameCompact = string.IsNullOrWhiteSpace(appName) ? "" : InstalledAppCatalog.CompactToken(appName);
            var seen = new HashSet<int>();
            int me = Process.GetCurrentProcess().Id;

            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id <= 4 || p.Id == me || !seen.Add(p.Id)) continue;
                        string exe = ProcessGuard.ImagePath(p.Id);
                        bool match = false;
                        if (normDir.Length > 4 && !string.IsNullOrEmpty(exe) && exe.StartsWith(normDir, StringComparison.OrdinalIgnoreCase))
                            match = true;
                        else if (nameNorm.Length >= 4)
                        {
                            string pNorm = InstalledAppCatalog.NormalizeToken(p.ProcessName);
                            string pComp = InstalledAppCatalog.CompactToken(p.ProcessName);
                            if (string.Equals(pNorm, nameNorm, StringComparison.OrdinalIgnoreCase) ||
                                (nameCompact.Length >= 4 && string.Equals(pComp, nameCompact, StringComparison.OrdinalIgnoreCase)))
                                match = true;
                        }
                        if (!match) continue;
                        long ft = 0;
                        try { ft = p.StartTime.ToFileTime(); } catch { }
                        string prot = ProcessGuard.ProtectedReason(p.Id, p.ProcessName, exe, 0, null);
                        result.Add(new LockHolder
                        {
                            Pid = p.Id,
                            StartFileTime = ft,
                            Name = p.ProcessName,
                            ExePath = exe,
                            ProtectedReason = prot
                        });
                    }
                    catch { }
                }
            }
            return result;
        }

        /// <summary>Uses Restart Manager + folder process check to identify processes locking failed leftover paths.</summary>
        public static List<LockHolder> FindProcessesHoldingPaths(IEnumerable<string> paths)
        {
            var holders = new List<LockHolder>();
            var seen = new HashSet<int>();
            var files = new List<string>();
            if (paths == null) return holders;

            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    if (File.Exists(raw) && files.Count < 64)
                    {
                        files.Add(raw);
                    }
                    else if (Directory.Exists(raw))
                    {
                        foreach (var h in FindProcessesInFolder(raw))
                        {
                            if (seen.Add(h.Pid)) holders.Add(h);
                        }
                        if (files.Count < 64)
                        {
                            var stack = new Stack<string>();
                            stack.Push(raw);
                            while (stack.Count > 0 && files.Count < 64)
                            {
                                string d = stack.Pop();
                                try
                                {
                                    foreach (var fi in new DirectoryInfo(d).EnumerateFileSystemInfos())
                                    {
                                        if (CleanGuard.IsReparse(fi)) continue;
                                        if ((fi.Attributes & FileAttributes.Directory) != 0)
                                        {
                                            if (stack.Count < 32) stack.Push(fi.FullName);
                                        }
                                        else
                                        {
                                            files.Add(fi.FullName);
                                            if (files.Count >= 64) break;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
            }

            if (files.Count > 0)
            {
                string rmErr;
                foreach (var rh in RestartManager.WhoHolds(files, out rmErr))
                {
                    if (rh.Pid <= 4 || !seen.Add(rh.Pid)) continue;
                    string exe = ProcessGuard.ImagePath(rh.Pid);
                    holders.Add(new LockHolder
                    {
                        Pid = rh.Pid,
                        StartFileTime = rh.StartFileTime,
                        Name = rh.AppName,
                        ExePath = exe,
                        Service = rh.Service,
                        AppType = rh.AppType,
                        ProtectedReason = ProcessGuard.ProtectedReason(rh.Pid, rh.AppName, exe, rh.AppType, rh.Service)
                    });
                }
            }
            return holders;
        }

        public static bool RunUninstall(InstalledApp app, out string status)
        {
            if (app == null)
            {
                status = "No application selected.";
                return false;
            }
            if (app.IsSystemComponent)
            {
                status = "Blocked: '" + app.Name + "' is marked as a protected OS or shared runtime component.";
                return false;
            }
            string raw = !string.IsNullOrWhiteSpace(app.UninstallString) ? app.UninstallString.Trim() : (app.QuietUninstallString ?? "").Trim();
            if (string.IsNullOrEmpty(raw))
            {
                status = "No uninstall command is registered for '" + app.Name + "'.";
                return false;
            }

            string exe, args;
            if (!ParseUninstallCommand(raw, out exe, out args))
            {
                status = "Could not parse uninstall command: " + raw;
                return false;
            }

            DateTime launchTime = DateTime.UtcNow;
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        status = "Uninstaller process did not start.";
                        return false;
                    }
                    int parentPid = p.Id;
                    bool exited = p.WaitForExit(15 * 60 * 1000);
                    if (!exited)
                    {
                        status = "Timed out waiting for uninstaller (still running).";
                        return false;
                    }
                    int code = p.ExitCode;

                    // Briefly wait for NSIS/InnoSetup child processes spawned from parent or %TEMP%
                    WaitBrieflyForUninstallerChildren(parentPid, launchTime);

                    if (code == 0)
                    {
                        status = "Uninstaller completed successfully.";
                        return true;
                    }
                    if (code == 3010)
                    {
                        status = "Uninstaller completed (restart recommended).";
                        return true;
                    }
                    if (code == 1602)
                    {
                        status = "Uninstall was cancelled by the user (code 1602).";
                        return false;
                    }
                    status = "Uninstaller exited with code " + code + ".";
                    return false;
                }
            }
            catch (Exception e)
            {
                Log.Error("RunUninstall " + app.Name, e);
                status = "Failed to run uninstaller: " + e.Message;
                return false;
            }
        }

        static bool ParseUninstallCommand(string raw, out string exe, out string args)
        {
            exe = "";
            args = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string expanded = Environment.ExpandEnvironmentVariables(raw.Trim());

            // MSI GUID handling: convert /I{GUID} -> /X{GUID}
            var msiMatch = Regex.Match(expanded, @"msiexec(?:\.exe)?\s+.*?(\{[0-9A-Fa-f\-]{32,38}\})", RegexOptions.IgnoreCase);
            if (msiMatch.Success)
            {
                exe = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                args = "/X" + msiMatch.Groups[1].Value;
                return true;
            }

            if (expanded.StartsWith("\"", StringComparison.Ordinal))
            {
                int close = expanded.IndexOf('"', 1);
                if (close > 1)
                {
                    exe = expanded.Substring(1, close - 1).Trim();
                    args = expanded.Substring(close + 1).Trim();
                    return !string.IsNullOrEmpty(exe);
                }
            }

            // Unquoted path containing .exe (handles spaces in Program Files)
            var exeMatch = Regex.Match(expanded, @"^(.+?\.exe)(?:\s+(.*))?$", RegexOptions.IgnoreCase);
            if (exeMatch.Success)
            {
                exe = exeMatch.Groups[1].Value.Trim();
                args = exeMatch.Groups[2].Success ? exeMatch.Groups[2].Value.Trim() : "";
                return !string.IsNullOrEmpty(exe);
            }

            int sp = expanded.IndexOf(' ');
            if (sp > 0)
            {
                exe = expanded.Substring(0, sp).Trim();
                args = expanded.Substring(sp + 1).Trim();
            }
            else
            {
                exe = expanded;
                args = "";
            }
            return !string.IsNullOrEmpty(exe);
        }

        static void WaitBrieflyForUninstallerChildren(int parentPid, DateTime launchTime)
        {
            string tempDir = "";
            try { tempDir = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\').ToLowerInvariant(); } catch { }

            for (int attempt = 0; attempt < 20; attempt++)
            {
                bool found = false;
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, Name, ExecutablePath FROM Win32_Process"))
                    using (var col = s.Get())
                    {
                        foreach (ManagementObject mo in col)
                        {
                            try
                            {
                                uint pid = Convert.ToUInt32(mo["ProcessId"]);
                                uint ppid = Convert.ToUInt32(mo["ParentProcessId"]);
                                string name = (mo["Name"] as string ?? "").ToLowerInvariant();
                                string path = (mo["ExecutablePath"] as string ?? "").ToLowerInvariant();
                                if (pid == (uint)Process.GetCurrentProcess().Id) continue;

                                bool isChild = ppid == (uint)parentPid;
                                bool isTempUninst = tempDir.Length > 0 && path.StartsWith(tempDir + "\\") &&
                                    (name.StartsWith("au_") || name.StartsWith("_iu") || name.StartsWith("un_") || name.StartsWith("unins"));

                                if (isChild || isTempUninst)
                                {
                                    if (isTempUninst)
                                    {
                                        try
                                        {
                                            using (var p = Process.GetProcessById((int)pid))
                                            {
                                                if (p.StartTime.ToUniversalTime() < launchTime.AddSeconds(-5)) continue;
                                            }
                                        }
                                        catch { continue; }
                                    }
                                    found = true;
                                    break;
                                }
                            }
                            catch { }
                            finally { try { mo.Dispose(); } catch { } }
                        }
                    }
                }
                catch { break; }

                if (!found) break;
                Thread.Sleep(500);
            }
        }

        public static bool RemoveAppx(AppxPackageItem pkg, out string err)
        {
            if (pkg == null)
            {
                err = "No Windows app package selected.";
                return false;
            }
            if (pkg.IsProtectedSystem || InstalledAppCatalog.IsProtectedAppxName(pkg.Name))
            {
                err = "Blocked: '" + pkg.Name + "' is a protected Windows system/framework package and cannot be removed.";
                return false;
            }
            string escaped = (pkg.PackageFullName ?? "").Replace("'", "''");
            if (string.IsNullOrWhiteSpace(escaped))
            {
                err = "Package full name is empty.";
                return false;
            }

            int code;
            string output = Proc.Run(
                "powershell.exe",
                "-NoProfile -NonInteractive -Command \"Remove-AppxPackage -Package '" + escaped + "' -ErrorAction Stop\"",
                60000,
                out code);
            if (code == 0)
            {
                err = "";
                return true;
            }
            err = string.IsNullOrWhiteSpace(output) ? ("Remove-AppxPackage exited with code " + code) : output.Trim();
            return false;
        }

        public static bool ResetAppx(AppxPackageItem pkg, out string err)
        {
            if (pkg == null)
            {
                err = "No Windows app package selected.";
                return false;
            }
            if (pkg.IsProtectedSystem || InstalledAppCatalog.IsProtectedAppxName(pkg.Name))
            {
                err = "Blocked: '" + pkg.Name + "' is a protected Windows system/framework package and cannot be reset.";
                return false;
            }
            string escaped = (pkg.PackageFullName ?? "").Replace("'", "''");
            if (string.IsNullOrWhiteSpace(escaped))
            {
                err = "Package full name is empty.";
                return false;
            }

            int code;
            string cmd = "if (Get-Command Reset-AppxPackage -ErrorAction SilentlyContinue) { Reset-AppxPackage -Package '" + escaped + "' -ErrorAction Stop } else { throw 'Reset-AppxPackage is not available on this Windows version.' }";
            string output = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -Command \"" + cmd + "\"", 60000, out code);
            if (code == 0)
            {
                err = "";
                return true;
            }
            err = string.IsNullOrWhiteSpace(output) ? ("Reset-AppxPackage exited with code " + code) : output.Trim();
            return false;
        }

        /// <summary>
        /// Cleans user-approved leftover items: files/folders go through LeftoverGuard.RecycleSafe (Recycle Bin ONLY);
        /// registry keys are backed up via BackupCenter.BackupRegKeys FIRST, aborting registry deletes if backup fails.
        /// </summary>
        public static void CleanLeftovers(
            IEnumerable<LeftoverItem> items,
            out int recycledFiles,
            out int deletedRegKeys,
            out BackupEntry regBackup,
            out List<string> errors)
        {
            recycledFiles = 0;
            deletedRegKeys = 0;
            regBackup = null;
            errors = new List<string>();
            if (items == null) return;

            var chosen = items.Where(i => i != null && i.IsChecked && i.CanClean && !string.Equals(i.RiskText, "Protected", StringComparison.OrdinalIgnoreCase)).ToList();
            if (chosen.Count == 0) return;

            var fsItems = chosen.Where(i => !string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase) && !string.Equals(i.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase)).ToList();
            var regItems = chosen.Where(i => string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase) || string.Equals(i.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var item in fsItems)
            {
                string err;
                bool ok = string.Equals(item.Kind, "Shortcut", StringComparison.OrdinalIgnoreCase)
                    ? LeftoverGuard.RecycleShortcutSafe(item.Path, out err)
                    : LeftoverGuard.RecycleSafe(item.Path, out err);
                if (ok)
                {
                    recycledFiles++;
                    Log.Write("RECYCLED leftover (" + item.Kind + "): " + item.Path);
                }
                else
                {
                    errors.Add(item.Path + ": " + err);
                    Log.Write("SKIP leftover " + item.Path + ": " + err);
                }
            }

            if (regItems.Count > 0)
            {
                var regPaths = regItems.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string backupErr;
                bool backedUp = BackupCenter.BackupRegKeys(
                    "Uninstaller Leftovers",
                    "Backup before removing " + regPaths.Count + " leftover registry item(s)",
                    regPaths,
                    out regBackup,
                    out backupErr);

                if (!backedUp)
                {
                    errors.Add("Registry backup failed — aborted all registry deletions: " + backupErr);
                    Log.Write("ABORT reg leftover delete (backup failed): " + backupErr);
                    return;
                }

                foreach (var r in regItems)
                {
                    string err;
                    bool ok = string.Equals(r.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase)
                        ? DeleteRegistryValue(r.Path, r.RegistryValueName, out err)
                        : DeleteRegistryKey(r.Path, out err);
                    if (ok)
                    {
                        deletedRegKeys++;
                        Log.Write("DELETED leftover reg " + r.Kind + ": " + r.Path + (string.IsNullOrEmpty(r.RegistryValueName) ? "" : (" [" + r.RegistryValueName + "]")));
                    }
                    else
                    {
                        errors.Add(r.Path + ": " + err);
                        Log.Write("SKIP leftover reg " + r.Kind + " " + r.Path + ": " + err);
                    }
                }
            }
        }

        static bool DeleteRegistryValue(string fullKeyPath, string valueName, out string err)
        {
            err = "";
            if (string.IsNullOrWhiteSpace(fullKeyPath) || string.IsNullOrWhiteSpace(valueName))
            {
                err = "empty key path or value name";
                return false;
            }
            int idx = fullKeyPath.IndexOf('\\');
            if (idx <= 0 || idx >= fullKeyPath.Length - 1) { err = "invalid registry path"; return false; }
            string hiveName = fullKeyPath.Substring(0, idx).ToUpperInvariant();
            string subPath = fullKeyPath.Substring(idx + 1).Trim('\\');
            RegistryHive hive;
            RegistryView view = RegistryView.Default;
            switch (hiveName)
            {
                case "HKCU":
                case "HKEY_CURRENT_USER": hive = RegistryHive.CurrentUser; break;
                case "HKLM":
                case "HKEY_LOCAL_MACHINE":
                    hive = RegistryHive.LocalMachine;
                    view = subPath.IndexOf(@"WOW6432Node\", StringComparison.OrdinalIgnoreCase) >= 0 ? RegistryView.Registry32 : RegistryView.Registry64;
                    break;
                default:
                    err = "unsupported registry hive '" + hiveName + "'";
                    return false;
            }
            try
            {
                string openPath = subPath;
                if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
                    openPath.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
                    openPath = @"SOFTWARE\" + openPath.Substring(@"SOFTWARE\WOW6432Node\".Length);
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var k = baseKey.OpenSubKey(openPath, true))
                {
                    if (k == null) { err = "key not found"; return false; }
                    k.DeleteValue(valueName, false);
                }
                return true;
            }
            catch (Exception e) { err = e.Message; return false; }
        }

        static bool DeleteRegistryKey(string fullPath, out string err)
        {
            err = "";
            if (string.IsNullOrWhiteSpace(fullPath)) { err = "empty registry path"; return false; }
            int idx = fullPath.IndexOf('\\');
            if (idx <= 0 || idx >= fullPath.Length - 1) { err = "invalid registry path"; return false; }

            string hiveName = fullPath.Substring(0, idx).ToUpperInvariant();
            string subPath = fullPath.Substring(idx + 1).Trim('\\');
            if (string.IsNullOrWhiteSpace(subPath)) { err = "refusing to delete hive root"; return false; }

            RegistryHive hive;
            RegistryView view = RegistryView.Default;
            switch (hiveName)
            {
                case "HKCU":
                case "HKEY_CURRENT_USER":
                    hive = RegistryHive.CurrentUser;
                    break;
                case "HKLM":
                case "HKEY_LOCAL_MACHINE":
                    hive = RegistryHive.LocalMachine;
                    view = subPath.IndexOf(@"WOW6432Node\", StringComparison.OrdinalIgnoreCase) >= 0
                        ? RegistryView.Registry32
                        : RegistryView.Registry64;
                    break;
                case "HKU":
                case "HKEY_USERS":
                    hive = RegistryHive.Users;
                    break;
                default:
                    err = "unsupported registry hive '" + hiveName + "'";
                    return false;
            }

            // Safety check: refuse deleting shallow system keys (e.g. HKCU\Software, HKLM\Software\Microsoft)
            string[] segs = subPath.Split('\\');
            if (segs.Length < 2)
            {
                err = "refusing to delete top-level registry key '" + fullPath + "'";
                return false;
            }
            if (segs.Length == 2 && segs[0].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase) &&
                (segs[1].Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                 segs[1].Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                 segs[1].Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
                 segs[1].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)))
            {
                err = "protected registry key '" + fullPath + "'";
                return false;
            }
            if (subPath.IndexOf(@"EdgeUpdate\Clients", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                err = "protected EdgeUpdate registry key '" + fullPath + "'";
                return false;
            }

            try
            {
                // Strip WOW6432Node prefix when opening via RegistryView.Registry32
                string openPath = subPath;
                if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
                    openPath.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
                {
                    openPath = @"SOFTWARE\" + openPath.Substring(@"SOFTWARE\WOW6432Node\".Length);
                }

                int lastSlash = openPath.LastIndexOf('\\');
                string parentPath = lastSlash > 0 ? openPath.Substring(0, lastSlash) : "";
                string leafName = lastSlash > 0 ? openPath.Substring(lastSlash + 1) : openPath;

                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var parent = string.IsNullOrEmpty(parentPath) ? baseKey : baseKey.OpenSubKey(parentPath, true))
                {
                    if (parent == null) { err = "parent key not found"; return false; }
                    parent.DeleteSubKeyTree(leafName, false);
                }
                return true;
            }
            catch (Exception e)
            {
                err = e.Message;
                return false;
            }
        }
    }
}
