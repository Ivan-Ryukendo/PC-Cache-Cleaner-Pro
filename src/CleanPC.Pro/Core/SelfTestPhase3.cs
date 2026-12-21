using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public static partial class SelfTest
    {
        const string TestRegRoot = @"Software\CleanPCProSelfTest";

        static void BackupCenterTests(string dir)
        {
            string subKey = TestRegRoot + @"\BackupTest";
            string regFile = Path.Combine(dir, "backup-roundtrip.reg");
            try
            {
                using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                {
                    try { hkcu.DeleteSubKeyTree(subKey, false); } catch { }
                    using (var k = hkcu.CreateSubKey(subKey))
                    {
                        k.SetValue("", "Default\"Val\\WithSlash", RegistryValueKind.String);
                        k.SetValue("SzVal", "Hello \"World\" \\ Test", RegistryValueKind.String);
                        k.SetValue("ExpVal", "%SystemRoot%\\System32", RegistryValueKind.ExpandString);
                        k.SetValue("MultiVal", new[] { "Line1", "Line2", "Line3" }, RegistryValueKind.MultiString);
                        k.SetValue("DwordVal", unchecked((int)0xDEADBEEF), RegistryValueKind.DWord);
                        k.SetValue("QwordVal", 0x0102030405060708L, RegistryValueKind.QWord);
                        k.SetValue("BinVal", new byte[] { 0x01, 0x0A, 0xFE, 0x00, 0x7F }, RegistryValueKind.Binary);
                        using (var child = k.CreateSubKey("Nested"))
                            child.SetValue("NestedStr", "ChildOk", RegistryValueKind.String);
                    }

                    string err;
                    bool exported = BackupCenter.ExportKeyToRegFile(hkcu, "HKEY_CURRENT_USER", subKey, regFile, out err);
                    Check("BackupCenter.ExportKeyToRegFile writes .reg", exported && File.Exists(regFile) && new FileInfo(regFile).Length > 0, err ?? "");

                    hkcu.DeleteSubKeyTree(subKey, false);
                    Check("BackupTest key deleted before restore", hkcu.OpenSubKey(subKey, false) == null);

                    bool restored = BackupCenter.RestoreRegFileToKey(regFile, out err);
                    Check("BackupCenter.RestoreRegFileToKey succeeds", restored, err ?? "");

                    using (var r = hkcu.OpenSubKey(subKey, false))
                    {
                        Check("Backup round-trip recreated key", r != null);
                        if (r != null)
                        {
                            Check("Backup round-trip default SZ", Convert.ToString(r.GetValue("")) == "Default\"Val\\WithSlash");
                            Check("Backup round-trip SZ with quotes/slash", Convert.ToString(r.GetValue("SzVal")) == "Hello \"World\" \\ Test");
                            Check("Backup round-trip EXPAND_SZ raw", Convert.ToString(r.GetValue("ExpVal", null, RegistryValueOptions.DoNotExpandEnvironmentNames)) == "%SystemRoot%\\System32");
                            var multi = r.GetValue("MultiVal") as string[];
                            Check("Backup round-trip MULTI_SZ", multi != null && string.Join("|", multi) == "Line1|Line2|Line3");
                            Check("Backup round-trip DWORD", Convert.ToInt32(r.GetValue("DwordVal")) == unchecked((int)0xDEADBEEF));
                            Check("Backup round-trip QWORD", Convert.ToInt64(r.GetValue("QwordVal")) == 0x0102030405060708L);
                            var bin = r.GetValue("BinVal") as byte[];
                            Check("Backup round-trip BINARY", bin != null && bin.SequenceEqual(new byte[] { 0x01, 0x0A, 0xFE, 0x00, 0x7F }));
                            using (var child = r.OpenSubKey("Nested", false))
                                Check("Backup round-trip nested subkey", child != null && Convert.ToString(child.GetValue("NestedStr")) == "ChildOk");
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                        hkcu.DeleteSubKeyTree(TestRegRoot, false);
                }
                catch { }
            }
        }

        static void LeftoverAndBrowserTests(string dir)
        {
            string u = Environment.GetEnvironmentVariable("USERPROFILE");
            string why;
            Check("LeftoverGuard DENY C:\\Windows\\System32", !LeftoverGuard.Check(@"C:\Windows\System32", out why), why);
            Check("LeftoverGuard DENY C:\\Program Files", !LeftoverGuard.Check(@"C:\Program Files", out why), why);
            Check("LeftoverGuard DENY Documents", !LeftoverGuard.Check(Path.Combine(u, "Documents"), out why), why);
            Check("LeftoverGuard DENY .ssh", !LeftoverGuard.Check(Path.Combine(u, @".ssh\id_rsa"), out why), why);
            Check("LeftoverGuard DENY EdgeWebView", !LeftoverGuard.Check(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application", out why), why);
            Check("LeftoverGuard DENY EdgeCore", !LeftoverGuard.Check(@"C:\Program Files (x86)\Microsoft\EdgeCore\159.0", out why), why);
            Check("LeftoverGuard DENY Microsoft\\Crypto", !LeftoverGuard.Check(Path.Combine(u, @"AppData\Roaming\Microsoft\Crypto\RSA"), out why), why);
            Check("LeftoverGuard DENY CleanPC-Pro", !LeftoverGuard.Check(Path.Combine(u, @"AppData\Roaming\CleanPC-Pro"), out why), why);

            string orphanOk = Path.Combine(dir, "orphan-allow-test");
            Directory.CreateDirectory(orphanOk);
            Check("LeftoverGuard ALLOW throwaway orphan folder", LeftoverGuard.Check(orphanOk, out why), why);

            // BrowserLeftoverDetector matrix: Edge absent, WebView2 present -> shared runtime strictly protected
            var evProtected = BrowserLeftoverDetector.EvaluateEdgeState(
                edgeInstalled: false, webView2Installed: true, otherClientsExist: false,
                copilotInstalled: true, edgeUserDataExists: true, hasBookmarksOrLogins: true);
            Check("BrowserDetector locks shared runtime when WebView2 present", evProtected.EdgeSharedRuntimeProtected, evProtected.SharedRuntimeStatus);
            Check("BrowserDetector surfaces Edge User Data review with warning when Edge absent", evProtected.CanSuggestUserDataReview && !string.IsNullOrEmpty(evProtected.UserDataWarning));
            Check("BrowserDetector flags Copilot official uninstall", evProtected.SuggestCopilotUninstall);

            var evAllGone = BrowserLeftoverDetector.EvaluateEdgeState(
                edgeInstalled: false, webView2Installed: false, otherClientsExist: false,
                copilotInstalled: false, edgeUserDataExists: false, hasBookmarksOrLogins: false);
            Check("BrowserDetector unlocks shared runtime only when no clients exist", !evAllGone.EdgeSharedRuntimeProtected && !evAllGone.CanSuggestUserDataReview && !evAllGone.SuggestCopilotUninstall);

            // OrphanLeftoverScanner in throwaway root
            string scanRoot = Path.Combine(dir, "orphan-roots");
            string oldUnknown = Path.Combine(scanRoot, "ForgottenOldApp");
            string freshUnknown = Path.Combine(scanRoot, "BrandNewApp");
            string oldKnown = Path.Combine(scanRoot, "ActiveInstalledApp");
            Directory.CreateDirectory(oldUnknown);
            Directory.CreateDirectory(freshUnknown);
            Directory.CreateDirectory(oldKnown);
            File.WriteAllText(Path.Combine(oldUnknown, "data.bin"), "abc");
            File.WriteAllText(Path.Combine(freshUnknown, "data.bin"), "abc");
            File.WriteAllText(Path.Combine(oldKnown, "data.bin"), "abc");
            var oldTime = DateTime.Now.AddDays(-60);
            File.SetLastWriteTime(Path.Combine(oldUnknown, "data.bin"), oldTime);
            Directory.SetLastWriteTime(oldUnknown, oldTime);
            File.SetLastWriteTime(Path.Combine(oldKnown, "data.bin"), oldTime);
            Directory.SetLastWriteTime(oldKnown, oldTime);

            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "activeinstalledapp" };
            var found = OrphanLeftoverScanner.ScanOrphanedInRoots(new[] { scanRoot }, known, 30, CancellationToken.None);
            Check("OrphanScanner finds only >=30d unknown folder", found.Count == 1 && found[0].Name == "ForgottenOldApp", "count=" + found.Count);
            Check("OrphanScanner leaves hit unticked with Review badge", found.Count == 1 && !found[0].IsChecked && found[0].RiskText == "Review");

            // v1.5.1: BuildForcedAnchor + 2-level Publisher\Product + Safe vs Advanced scan modes
            string forcedRoot = Path.Combine(dir, "forced-roots");
            string pubProduct = Path.Combine(forcedRoot, @"AcmeCorp\WidgetPro");
            string fuzzyDir = Path.Combine(forcedRoot, "widgetpro-extra-helper");
            Directory.CreateDirectory(pubProduct);
            Directory.CreateDirectory(fuzzyDir);
            File.WriteAllText(Path.Combine(pubProduct, "cfg.json"), "{}");
            File.WriteAllText(Path.Combine(fuzzyDir, "tmp.dat"), "123");
            var forcedAnchor = AppUninstaller.BuildForcedAnchor("WidgetPro", "");
            forcedAnchor.Publisher = "AcmeCorp";
            var safeHits = OrphanLeftoverScanner.ScanAfterUninstallInRoots(forcedAnchor, new[] { forcedRoot }, LeftoverScanMode.Safe, CancellationToken.None);
            Check("Forced Safe scan finds exact Publisher\\Product and skips fuzzy",
                safeHits.Count == 1 && string.Equals(safeHits[0].Path, pubProduct, StringComparison.OrdinalIgnoreCase),
                string.Join(" | ", safeHits.Select(h => h.Path)));
            var advHits = OrphanLeftoverScanner.ScanAfterUninstallInRoots(forcedAnchor, new[] { forcedRoot }, LeftoverScanMode.Advanced, CancellationToken.None);
            Check("Forced Advanced scan finds both Publisher\\Product and fuzzy (all unticked)",
                advHits.Count == 2 && advHits.All(h => !h.IsChecked),
                string.Join(" | ", advHits.Select(h => h.Path)));

            // v1.5.1: ProcessGuard never allows closing CleanPC-Pro or explorer.exe
            Check("ProcessGuard blocks CleanPC-Pro", ProcessGuard.ProtectedReason(System.Diagnostics.Process.GetCurrentProcess().Id, "CleanPC-Pro", AppInfo.ExePath, 0, null) != null);
            Check("ProcessGuard blocks explorer.exe", ProcessGuard.ProtectedReason(99999, "explorer.exe", @"C:\Windows\explorer.exe", 0, null) != null);
            var appSelf = new InstalledApp { Name = "CleanPC-Pro", InstallLocation = AppInfo.ExeDir };
            Check("FindAppProcesses never returns CleanPC-Pro itself", AppUninstaller.FindAppProcesses(appSelf).All(h => h.Pid != System.Diagnostics.Process.GetCurrentProcess().Id));

            // v1.5.1: NavItem.TooltipText combines Title, Badge and Description
            var nav = new CleanPC.Pro.Ui.NavItem { Title = "Cleanup", Description = "Caches and temp" };
            nav.Badge = "12";
            Check("NavItem.TooltipText includes title, badge and description",
                nav.TooltipText.Contains("Cleanup") && nav.TooltipText.Contains("(12)") && nav.TooltipText.Contains("Caches and temp"),
                nav.TooltipText);
        }

        static void SafeRegistryTests()
        {
            string quoted = SafeRegistryScanner.ParseCommandExe("\"C:\\Program Files\\My App\\tool.exe\" --silent /flag");
            Check("ParseCommandExe handles quoted path with spaces", string.Equals(quoted, @"C:\Program Files\My App\tool.exe", StringComparison.OrdinalIgnoreCase), quoted);

            string unquoted = SafeRegistryScanner.ParseCommandExe(@"C:\Tools\helper.exe -background");
            Check("ParseCommandExe handles unquoted path with args", string.Equals(unquoted, @"C:\Tools\helper.exe", StringComparison.OrdinalIgnoreCase), unquoted);

            string expanded = SafeRegistryScanner.ParseCommandExe("\"%SystemRoot%\\System32\\notepad.exe\" foo.txt");
            string expectedNote = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot"), @"System32\notepad.exe");
            Check("ParseCommandExe expands %SystemRoot%", string.Equals(expanded, expectedNote, StringComparison.OrdinalIgnoreCase), expanded);

            string runKey = TestRegRoot + @"\RegScan\Run";
            string appPathsKey = TestRegRoot + @"\RegScan\AppPaths";
            string uninstKey = TestRegRoot + @"\RegScan\Uninstall";
            string missingExe = Path.Combine(AppInfo.SystemDrive + "\\", "__CleanPCProMissingDir_XYZ__", "ghost.exe");
            string missingDir = Path.Combine(AppInfo.SystemDrive + "\\", "__CleanPCProMissingDir_XYZ__");
            try
            {
                using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                {
                    try { hkcu.DeleteSubKeyTree(TestRegRoot, false); } catch { }
                    using (var k = hkcu.CreateSubKey(runKey))
                    {
                        k.SetValue("DeadEntry", "\"" + missingExe + "\" --tray");
                        k.SetValue("AliveEntry", "\"" + expectedNote + "\"");
                        k.SetValue("ShellHost", "cmd.exe /c echo ok");
                    }
                    var runIssues = SafeRegistryScanner.ScanCustomRunKey(hkcu, "HKEY_CURRENT_USER", runKey);
                    Check("ScanCustomRunKey flags only DeadEntry unticked", runIssues.Count == 1 && runIssues[0].ValueName == "DeadEntry" && !runIssues[0].IsChecked, "count=" + runIssues.Count);

                    using (var k = hkcu.CreateSubKey(appPathsKey + @"\dead.exe"))
                        k.SetValue("", missingExe);
                    using (var k = hkcu.CreateSubKey(appPathsKey + @"\alive.exe"))
                        k.SetValue("", expectedNote);
                    var apIssues = SafeRegistryScanner.ScanCustomAppPathsKey(hkcu, "HKEY_CURRENT_USER", appPathsKey);
                    Check("ScanCustomAppPathsKey flags only dead.exe", apIssues.Count == 1 && apIssues[0].Name.Contains("dead.exe"), "count=" + apIssues.Count);

                    using (var k = hkcu.CreateSubKey(uninstKey + @"\DeadApp"))
                    {
                        k.SetValue("DisplayName", "Ghost App");
                        k.SetValue("InstallLocation", missingDir);
                        k.SetValue("UninstallString", "\"" + missingExe + "\" /uninstall");
                    }
                    using (var k = hkcu.CreateSubKey(uninstKey + @"\SysApp"))
                    {
                        k.SetValue("DisplayName", "System Component App");
                        k.SetValue("SystemComponent", 1, RegistryValueKind.DWord);
                        k.SetValue("InstallLocation", missingDir);
                        k.SetValue("UninstallString", "\"" + missingExe + "\"");
                    }
                    var unIssues = SafeRegistryScanner.ScanCustomUninstallKey(hkcu, "HKEY_CURRENT_USER", uninstKey);
                    Check("ScanCustomUninstallKey flags only DeadApp (skips SystemComponent)", unIssues.Count == 1 && unIssues[0].Name.Contains("Ghost App"), "count=" + unIssues.Count);
                }
            }
            finally
            {
                try
                {
                    using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                        hkcu.DeleteSubKeyTree(TestRegRoot, false);
                }
                catch { }
            }
        }

        static void UxTunerTests()
        {
            string testSub = TestRegRoot + @"\UxTest";
            try
            {
                using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                {
                    try { hkcu.DeleteSubKeyTree(TestRegRoot, false); } catch { }
                    var tweak = new UxTweak
                    {
                        Id = "selftest-ux",
                        Category = "Explorer",
                        Name = "SelfTest UX Tweak",
                        RegistrySubKey = testSub,
                        ValueName = "TestFlag",
                        ValueKind = UxValueKind.DWord,
                        AppliedValue = 1,
                        DefaultValue = 0
                    };

                    string err;
                    bool okApply = UxTuner.ApplyToKey(hkcu, "HKEY_CURRENT_USER", tweak, true, out err);
                    Check("UxTuner.ApplyToKey enables tweak", okApply && UxTuner.ReadIsApplied(hkcu, tweak), err ?? "");

                    bool okRestore = UxTuner.ApplyToKey(hkcu, "HKEY_CURRENT_USER", tweak, false, out err);
                    Check("UxTuner.ApplyToKey restores default", okRestore && !UxTuner.ReadIsApplied(hkcu, tweak), err ?? "");
                }
            }
            finally
            {
                try
                {
                    using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                        hkcu.DeleteSubKeyTree(TestRegRoot, false);
                }
                catch { }
            }
        }

        static void InstallMonitorTests(string dir)
        {
            Check("InstallMonitor.IsNoisePath rejects WinSxS", InstallMonitor.IsNoisePath(@"C:\Windows\WinSxS\amd64_foo\bar.dll"));
            Check("InstallMonitor.IsNoisePath rejects SoftwareDistribution", InstallMonitor.IsNoisePath(@"C:\Windows\SoftwareDistribution\Download\abc.cab"));
            Check("InstallMonitor.IsNoisePath rejects Chrome User Data", InstallMonitor.IsNoisePath(@"C:\Users\Ivan\AppData\Local\Google\Chrome\User Data\Default\Cache\data_0"));
            Check("InstallMonitor.IsNoisePath rejects CleanPC-Pro", InstallMonitor.IsNoisePath(@"C:\Users\Ivan\AppData\Roaming\CleanPC-Pro\backups.json"));
            Check("InstallMonitor.IsNoisePath allows normal Program Files app", !InstallMonitor.IsNoisePath(@"C:\Program Files\MyApp\app.exe"));

            var before = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                { @"C:\Program Files\MyApp\unchanged.dll", 100 },
                { @"C:\Program Files\MyApp\updated.dll", 200 },
            };
            var after = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                { @"C:\Program Files\MyApp\unchanged.dll", 100 },
                { @"C:\Program Files\MyApp\updated.dll", 250 },
                { @"C:\Program Files\MyApp\added.exe", 5000 },
                { @"C:\Windows\SoftwareDistribution\Download\noise.cab", 999 },
            };
            var diff = InstallMonitor.DiffDirectorySnapshots(before, after);
            Check("InstallMonitor.DiffDirectorySnapshots finds added+modified, skips unchanged+noise",
                diff.Count == 2 && diff.Contains(@"C:\Program Files\MyApp\added.exe") && diff.Contains(@"C:\Program Files\MyApp\updated.dll"),
                string.Join(" | ", diff));
        }
    }
}
