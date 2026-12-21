using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class RegIssue : ObservableObject
    {
        bool _checked;
        public bool IsChecked { get { return _checked; } set { Set(ref _checked, value); } }

        public string Category { get; set; }
        public string Name { get; set; }
        public string RegistryKeyPath { get; set; }
        public string ValueName { get; set; } = "";
        public string TargetPath { get; set; }
        public string Reason { get; set; }
        public string RiskText { get; set; } = "Review";

        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }

        public string ActionText { get { return string.IsNullOrEmpty(ValueName) ? "Delete subkey" : "Delete value"; } }
        public string EntryLocation { get { return string.IsNullOrEmpty(ValueName) ? RegistryKeyPath : (RegistryKeyPath + " -> " + ValueName); } }
    }

    /// <summary>
    /// Strictly 4-rule deterministic safe registry hygiene scanner.
    /// Intentionally excludes COM/ActiveX, TypeLib, Empty Keys, SharedDLLs, MSI Installer, Services, File Extensions, and Fonts.
    /// </summary>
    public static class SafeRegistryScanner
    {
        const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string RunSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string RunWowSubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string UninstallWowSubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        const string AppPathsSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        const string FirewallRulesSubKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

        static readonly HashSet<string> ShellHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd", "cmd.exe",
            "powershell", "powershell.exe",
            "pwsh", "pwsh.exe",
            "wscript", "wscript.exe",
            "cscript", "cscript.exe",
            "mshta", "mshta.exe",
            "rundll32", "rundll32.exe"
        };

        static readonly Regex UnquotedExeRegex = new Regex(
            @"^(?<exe>[A-Za-z]:\\.+?\.(?:exe|com|bat|cmd|scr))(?:\s|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint SearchPath(string lpPath, string lpFileName, string lpExtension, int nBufferLength, StringBuilder lpBuffer, out IntPtr lpFilePart);

        /// <summary>
        /// Expands environment variables, extracts argv[0] via Win32 CommandLineToArgvW (with fallback for unquoted paths containing spaces),
        /// and resolves bare executable names via Win32 SearchPath.
        /// </summary>
        public static string ParseCommandExe(string cmdLine)
        {
            if (string.IsNullOrWhiteSpace(cmdLine)) return null;
            string expanded = Environment.ExpandEnvironmentVariables(cmdLine.Trim());
            if (expanded.Length == 0) return null;

            string token = null;
            int argc;
            IntPtr argv = CommandLineToArgvW(expanded, out argc);
            if (argv != IntPtr.Zero)
            {
                try
                {
                    if (argc > 0)
                    {
                        IntPtr p = Marshal.ReadIntPtr(argv, 0);
                        if (p != IntPtr.Zero) token = Marshal.PtrToStringUni(p);
                    }
                }
                finally
                {
                    LocalFree(argv);
                }
            }

            if (string.IsNullOrWhiteSpace(token))
                return null;

            token = token.Trim().Trim('"');

            // Unquoted paths with spaces (e.g. C:\Program Files\OldApp\old.exe /arg) split at the first space under CommandLineToArgvW.
            if (!expanded.StartsWith("\"", StringComparison.Ordinal) && !File.Exists(token))
            {
                var m = UnquotedExeRegex.Match(expanded);
                if (m.Success)
                    token = m.Groups["exe"].Value.Trim();
            }

            // Resolve bare names (no drive letter or directory separator) via Win32 SearchPath.
            if (token.IndexOf('\\') < 0 && token.IndexOf('/') < 0 && token.IndexOf(':') < 0)
            {
                string resolved = ResolveWithSearchPath(token);
                if (!string.IsNullOrEmpty(resolved))
                    return resolved;
            }

            return token;
        }

        static string ResolveWithSearchPath(string fileName)
        {
            try
            {
                var sb = new StringBuilder(1024);
                IntPtr filePart;
                uint n = SearchPath(null, fileName, ".exe", sb.Capacity, sb, out filePart);
                if (n > 0 && n < sb.Capacity)
                    return sb.ToString();
            }
            catch { }
            return null;
        }

        public static List<RegIssue> ScanAll(CancellationToken ct)
        {
            var results = new List<RegIssue>();
            var readyDrives = GetReadyLocalDrives();
            var view = BackupCenter.RegView;

            // Rule 1: Orphaned Uninstaller entries
            var uninstallRoots = new[]
            {
                new { Hive = RegistryHive.LocalMachine, RootName = "HKEY_LOCAL_MACHINE", Sub = UninstallSubKey },
                new { Hive = RegistryHive.LocalMachine, RootName = "HKEY_LOCAL_MACHINE", Sub = UninstallWowSubKey },
                new { Hive = RegistryHive.CurrentUser,  RootName = "HKEY_CURRENT_USER",  Sub = UninstallSubKey }
            };
            foreach (var r in uninstallRoots)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(r.Hive, view))
                        results.AddRange(ScanUninstallInternal(baseKey, r.RootName, r.Sub, readyDrives, ct));
                }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
                catch (Exception ex) { Log.Error("reg scan uninstall " + r.Sub, ex); }
            }

            // Rule 2: Broken Run/Startup values
            var runRoots = new[]
            {
                new { Hive = RegistryHive.CurrentUser,  RootName = "HKEY_CURRENT_USER",  Sub = RunSubKey },
                new { Hive = RegistryHive.LocalMachine, RootName = "HKEY_LOCAL_MACHINE", Sub = RunSubKey },
                new { Hive = RegistryHive.LocalMachine, RootName = "HKEY_LOCAL_MACHINE", Sub = RunWowSubKey }
            };
            foreach (var r in runRoots)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(r.Hive, view))
                        results.AddRange(ScanRunInternal(baseKey, r.RootName, r.Sub, readyDrives, ct));
                }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
                catch (Exception ex) { Log.Error("reg scan run " + r.Sub, ex); }
            }

            // Rule 3: Invalid App Paths subkeys
            var appPathRoots = new[]
            {
                new { Hive = RegistryHive.LocalMachine, RootName = "HKEY_LOCAL_MACHINE", Sub = AppPathsSubKey },
                new { Hive = RegistryHive.CurrentUser,  RootName = "HKEY_CURRENT_USER",  Sub = AppPathsSubKey }
            };
            foreach (var r in appPathRoots)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(r.Hive, view))
                        results.AddRange(ScanAppPathsInternal(baseKey, r.RootName, r.Sub, readyDrives, ct));
                }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
                catch (Exception ex) { Log.Error("reg scan apppaths " + r.Sub, ex); }
            }

            // Rule 4: Dead User-App Firewall Rules
            ct.ThrowIfCancellationRequested();
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    results.AddRange(ScanFirewallRulesInternal(baseKey, "HKEY_LOCAL_MACHINE", FirewallRulesSubKey, readyDrives, ct));
            }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (Exception ex) { Log.Error("reg scan firewall", ex); }

            return results;
        }

        public static List<RegIssue> ScanCustomRunKey(RegistryKey root, string rootName, string subKey)
        {
            return ScanRunInternal(root, BackupCenter.NormalizeRootName(rootName), subKey, GetReadyLocalDrives(), CancellationToken.None);
        }

        public static List<RegIssue> ScanCustomAppPathsKey(RegistryKey root, string rootName, string subKey)
        {
            return ScanAppPathsInternal(root, BackupCenter.NormalizeRootName(rootName), subKey, GetReadyLocalDrives(), CancellationToken.None);
        }

        public static List<RegIssue> ScanCustomUninstallKey(RegistryKey root, string rootName, string subKey)
        {
            return ScanUninstallInternal(root, BackupCenter.NormalizeRootName(rootName), subKey, GetReadyLocalDrives(), CancellationToken.None);
        }

        static List<RegIssue> ScanUninstallInternal(RegistryKey root, string rootName, string subKey, HashSet<string> readyDrives, CancellationToken ct)
        {
            var list = new List<RegIssue>();
            if (root == null || string.IsNullOrWhiteSpace(subKey)) return list;

            string windowsDir = GetWindowsDirPrefix();

            using (var parent = root.OpenSubKey(subKey, false))
            {
                if (parent == null) return list;
                foreach (var childName in parent.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using (var k = parent.OpenSubKey(childName, false))
                        {
                            if (k == null) continue;

                            if (GetInt(k, "SystemComponent") == 1) continue;
                            if (GetInt(k, "WindowsInstaller") == 1) continue;
                            string parentKeyName = Convert.ToString(k.GetValue("ParentKeyName", "") ?? "").Trim();
                            if (parentKeyName.Length > 0) continue;

                            string installLocRaw = Convert.ToString(k.GetValue("InstallLocation", "") ?? "").Trim().Trim('"');
                            if (installLocRaw.Length == 0) continue;

                            string installLoc = Environment.ExpandEnvironmentVariables(installLocRaw).Trim();
                            if (!IsOnReadyLocalDrive(installLoc, readyDrives)) continue;
                            if (Directory.Exists(installLoc)) continue;

                            string uninstRaw = Convert.ToString(k.GetValue("UninstallString", "") ?? "").Trim();
                            if (uninstRaw.Length == 0) continue;

                            string uninstExe = ParseCommandExe(uninstRaw);
                            if (string.IsNullOrWhiteSpace(uninstExe)) continue;
                            if (IsSystemOrShellExecutable(uninstExe, windowsDir)) continue;
                            if (!IsOnReadyLocalDrive(uninstExe, readyDrives)) continue;
                            if (File.Exists(uninstExe)) continue;

                            string displayName = Convert.ToString(k.GetValue("DisplayName", "") ?? "").Trim();
                            if (displayName.Length == 0) displayName = childName;
                            string fullKey = rootName + "\\" + subKey + "\\" + childName;

                            list.Add(new RegIssue
                            {
                                IsChecked = false,
                                Category = "Orphaned Uninstaller",
                                Name = displayName,
                                RegistryKeyPath = fullKey,
                                ValueName = "",
                                TargetPath = installLoc,
                                Reason = "Install folder and uninstaller executable are both missing on a ready local drive.",
                                RiskText = "Review",
                                TooltipTitle = "Orphaned Uninstaller: " + displayName,
                                TooltipWhat = "An Apps & Features / Add-Remove Programs entry whose install directory and non-system uninstaller file no longer exist on disk.",
                                TooltipImpact = "Removes this stale entry from Installed Apps. Does not delete any files. An automatic .reg backup is created first so it can be restored in Backup & Undo Center.",
                                TooltipRecommendation = "Review first. Check this item only if you already removed or moved this program manually.",
                                TooltipPaths = "Key: " + fullKey + "\nMissing folder: " + installLoc + "\nMissing uninstaller: " + uninstExe
                            });
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                }
            }

            return list;
        }

        static List<RegIssue> ScanRunInternal(RegistryKey root, string rootName, string subKey, HashSet<string> readyDrives, CancellationToken ct)
        {
            var list = new List<RegIssue>();
            if (root == null || string.IsNullOrWhiteSpace(subKey)) return list;

            using (var k = root.OpenSubKey(subKey, false))
            {
                if (k == null) return list;
                string fullKey = rootName + "\\" + subKey;

                foreach (var valueName in k.GetValueNames())
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(valueName)) continue;

                    try
                    {
                        string raw = Convert.ToString(k.GetValue(valueName, "") ?? "").Trim();
                        if (raw.Length == 0) continue;

                        string exe = ParseCommandExe(raw);
                        if (string.IsNullOrWhiteSpace(exe)) continue;
                        if (IsShellHost(exe)) continue;
                        if (!IsOnReadyLocalDrive(exe, readyDrives)) continue;
                        if (File.Exists(exe)) continue;

                        list.Add(new RegIssue
                        {
                            IsChecked = false,
                            Category = "Broken Run/Startup",
                            Name = valueName,
                            RegistryKeyPath = fullKey,
                            ValueName = valueName,
                            TargetPath = exe,
                            Reason = "Startup executable no longer exists on a ready local drive.",
                            RiskText = "Review",
                            TooltipTitle = "Broken Startup Entry: " + valueName,
                            TooltipWhat = "A Windows Run registry value pointing to a program executable that does not exist.",
                            TooltipImpact = "Deletes only this single Run value after saving a full .reg backup of the parent key. Stops dead startup launch attempts.",
                            TooltipRecommendation = "Review first. Confirm the referenced program is truly uninstalled before removing.",
                            TooltipPaths = "Key: " + fullKey + "\nValue: " + valueName + "\nMissing exe: " + exe
                        });
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                }
            }

            return list;
        }

        static List<RegIssue> ScanAppPathsInternal(RegistryKey root, string rootName, string subKey, HashSet<string> readyDrives, CancellationToken ct)
        {
            var list = new List<RegIssue>();
            if (root == null || string.IsNullOrWhiteSpace(subKey)) return list;

            using (var parent = root.OpenSubKey(subKey, false))
            {
                if (parent == null) return list;
                foreach (var childName in parent.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using (var k = parent.OpenSubKey(childName, false))
                        {
                            if (k == null) continue;
                            string raw = Convert.ToString(k.GetValue("", "") ?? "").Trim();
                            if (raw.Length == 0) continue;

                            string expanded = Environment.ExpandEnvironmentVariables(raw).Trim();
                            string exe = expanded.Trim('"');
                            if (!IsOnReadyLocalDrive(exe, readyDrives))
                            {
                                string parsed = ParseCommandExe(expanded);
                                if (string.IsNullOrWhiteSpace(parsed) || !IsOnReadyLocalDrive(parsed, readyDrives))
                                    continue;
                                exe = parsed;
                            }
                            else if (!File.Exists(exe))
                            {
                                string parsed = ParseCommandExe(expanded);
                                if (!string.IsNullOrWhiteSpace(parsed) && IsOnReadyLocalDrive(parsed, readyDrives) && File.Exists(parsed))
                                    continue;
                                if (!string.IsNullOrWhiteSpace(parsed) && IsOnReadyLocalDrive(parsed, readyDrives))
                                    exe = parsed;
                            }

                            if (File.Exists(exe)) continue;
                            if (IsShellHost(exe)) continue;

                            string fullKey = rootName + "\\" + subKey + "\\" + childName;
                            list.Add(new RegIssue
                            {
                                IsChecked = false,
                                Category = "Invalid App Paths",
                                Name = childName,
                                RegistryKeyPath = fullKey,
                                ValueName = "",
                                TargetPath = exe,
                                Reason = "App Paths default target executable is missing on a ready local drive.",
                                RiskText = "Review",
                                TooltipTitle = "Invalid App Path: " + childName,
                                TooltipWhat = "A Windows Run-dialog alias under App Paths whose target executable no longer exists.",
                                TooltipImpact = "Removes this App Paths subkey after creating a full .reg backup. Does not affect existing files.",
                                TooltipRecommendation = "Review first. Safe to remove if the application has been uninstalled.",
                                TooltipPaths = "Key: " + fullKey + "\nMissing exe: " + exe
                            });
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                }
            }

            return list;
        }

        static List<RegIssue> ScanFirewallRulesInternal(RegistryKey root, string rootName, string subKey, HashSet<string> readyDrives, CancellationToken ct)
        {
            var list = new List<RegIssue>();
            if (root == null || string.IsNullOrWhiteSpace(subKey)) return list;

            string windowsDir = GetWindowsDirPrefix();

            using (var k = root.OpenSubKey(subKey, false))
            {
                if (k == null) return list;
                string fullKey = rootName + "\\" + subKey;

                foreach (var valueName in k.GetValueNames())
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(valueName)) continue;

                    try
                    {
                        string raw = Convert.ToString(k.GetValue(valueName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "");
                        if (raw.Length == 0) continue;

                        // Hard-exclude UWP/Store app package rules.
                        if (raw.IndexOf("AppPkgId=", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                        // Hard-exclude Defender and EdgeWebView rules.
                        if (IsProtectedFirewallText(valueName) || IsProtectedFirewallText(raw)) continue;

                        string appField = ExtractFirewallField(raw, "App");
                        if (string.IsNullOrWhiteSpace(appField)) continue;
                        if (string.Equals(appField, "System", StringComparison.OrdinalIgnoreCase)) continue;
                        if (appField.IndexOf("%SystemRoot%", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (appField.IndexOf("%WinDir%", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                        string appExpanded = Environment.ExpandEnvironmentVariables(appField).Trim().Trim('"');
                        if (appExpanded.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsProtectedFirewallText(appExpanded)) continue;
                        if (!IsOnReadyLocalDrive(appExpanded, readyDrives)) continue;
                        if (File.Exists(appExpanded)) continue;

                        string ruleName = ExtractFirewallField(raw, "Name");
                        if (string.IsNullOrWhiteSpace(ruleName)) ruleName = valueName;

                        list.Add(new RegIssue
                        {
                            IsChecked = false,
                            Category = "Dead Firewall Rule",
                            Name = ruleName,
                            RegistryKeyPath = fullKey,
                            ValueName = valueName,
                            TargetPath = appExpanded,
                            Reason = "Firewall rule targets a user application executable that no longer exists.",
                            RiskText = "Review",
                            TooltipTitle = "Dead Firewall Rule: " + ruleName,
                            TooltipWhat = "A Windows Defender Firewall rule referencing a non-system application executable that is missing on disk.",
                            TooltipImpact = "Deletes only this firewall rule value after saving a .reg backup of the FirewallRules key. System, UWP/AppPkg, Defender, and EdgeWebView rules are hard-excluded.",
                            TooltipRecommendation = "Review first. Removing dead rules requires Administrator elevation.",
                            TooltipPaths = "Key: " + fullKey + "\nRule ID: " + valueName + "\nMissing app: " + appExpanded
                        });
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                }
            }

            return list;
        }

        public static void CleanSelected(IEnumerable<RegIssue> selected, out BackupEntry backup, out int deleted, out List<string> errors)
        {
            backup = null;
            deleted = 0;
            errors = new List<string>();

            var items = (selected ?? Enumerable.Empty<RegIssue>()).Where(i => i != null).ToList();
            if (items.Count == 0) return;

            var keyPaths = items
                .Select(i => i.RegistryKeyPath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string backupErr;
            if (!BackupCenter.BackupRegKeys(
                "Registry Hygiene",
                "Pre-clean backup for " + items.Count + " registry item(s)",
                keyPaths,
                out backup,
                out backupErr))
            {
                errors.Add("Backup failed; nothing was deleted. " + (backupErr ?? ""));
                return;
            }

            var view = BackupCenter.RegView;
            foreach (var item in items)
            {
                RegistryHive hive;
                string rootName;
                string subKey;
                string parseErr;
                if (!BackupCenter.TryParseFullKeyPath(item.RegistryKeyPath, out hive, out rootName, out subKey, out parseErr))
                {
                    errors.Add(item.Name + ": " + parseErr);
                    continue;
                }

                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                    {
                        if (string.IsNullOrEmpty(item.ValueName))
                        {
                            int lastSlash = subKey.LastIndexOf('\\');
                            if (lastSlash < 0)
                            {
                                errors.Add(item.Name + ": refusing to delete root key " + item.RegistryKeyPath);
                                continue;
                            }
                            string parentPath = subKey.Substring(0, lastSlash);
                            string leafName = subKey.Substring(lastSlash + 1);
                            using (var parent = baseKey.OpenSubKey(parentPath, true))
                            {
                                if (parent != null)
                                {
                                    parent.DeleteSubKeyTree(leafName, false);
                                    deleted++;
                                    Log.Write("REG CLEAN subkey " + item.RegistryKeyPath);
                                }
                                else
                                {
                                    errors.Add(item.Name + ": parent key not found.");
                                }
                            }
                        }
                        else
                        {
                            using (var k = baseKey.OpenSubKey(subKey, true))
                            {
                                if (k != null)
                                {
                                    k.DeleteValue(item.ValueName, false);
                                    deleted++;
                                    Log.Write("REG CLEAN value " + item.RegistryKeyPath + " -> " + item.ValueName);
                                }
                                else
                                {
                                    errors.Add(item.Name + ": key not found.");
                                }
                            }
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    errors.Add(item.Name + ": access denied (try running as Administrator).");
                }
                catch (SecurityException)
                {
                    errors.Add(item.Name + ": permission denied (try running as Administrator).");
                }
                catch (Exception ex)
                {
                    errors.Add(item.Name + ": " + ex.Message);
                    Log.Error("reg clean " + item.RegistryKeyPath, ex);
                }
            }
        }

        static HashSet<string> GetReadyLocalDrives()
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

        static bool IsOnReadyLocalDrive(string path, HashSet<string> readyDrives)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3) return false;
            if (!char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
            string drive = path.Substring(0, 2).ToUpperInvariant();
            return readyDrives.Contains(drive);
        }

        static bool IsShellHost(string exePath)
        {
            string name = Path.GetFileName(exePath ?? "");
            if (string.IsNullOrEmpty(name)) return false;
            return ShellHosts.Contains(name);
        }

        static bool IsSystemOrShellExecutable(string exePath, string windowsDir)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return true;
            string name = Path.GetFileName(exePath);
            if (string.Equals(name, "msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "msiexec", StringComparison.OrdinalIgnoreCase))
                return true;
            if (ShellHosts.Contains(name)) return true;
            if (exePath.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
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

        static int GetInt(RegistryKey k, string name)
        {
            try
            {
                object v = k.GetValue(name, 0);
                return v == null ? 0 : Convert.ToInt32(v);
            }
            catch { return 0; }
        }

        static string GetWindowsDirPrefix()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(win)) win = @"C:\Windows";
            return win.TrimEnd('\\') + "\\";
        }
    }
}
