using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    /// <summary>Phase 2 self-tests: SafetyClassifier, GrowthAnalyzer, FolderSnapshotStore diff, RelocateGuard, CacheRelocator copy+verify, Settings.</summary>
    public static partial class SelfTest
    {
        static void SafetyClassifierTests()
        {
            Check("SafetyClassifier: Temp -> Safe", SafetyClassifier.Classify(@"C:\Users\Test\AppData\Local\Temp").Level == SafetyLevel.Safe);
            Check("SafetyClassifier: pnpm-cache -> Safe", SafetyClassifier.Classify(@"C:\Users\Test\AppData\Local\pnpm-cache").Level == SafetyLevel.Safe);
            Check("SafetyClassifier: Electron updater -> Safe", SafetyClassifier.Classify(@"C:\Users\Test\AppData\Local\foo-updater\pending").Level == SafetyLevel.Safe);
            Check("SafetyClassifier: uv cache -> Optional & CanRelocate",
                SafetyClassifier.Classify(@"C:\Users\Test\AppData\Local\uv\cache").Level == SafetyLevel.Optional &&
                SafetyClassifier.Classify(@"C:\Users\Test\AppData\Local\uv\cache").CanRelocate);
            Check("SafetyClassifier: Downloads -> Review & CanRecycle",
                SafetyClassifier.Classify(@"C:\Users\Test\Downloads\setup.iso").Level == SafetyLevel.Review &&
                SafetyClassifier.Classify(@"C:\Users\Test\Downloads\setup.iso").CanRecycle);
            Check("SafetyClassifier: EdgeWebView -> Protected",
                SafetyClassifier.Classify(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application").Level == SafetyLevel.Protected);
            Check("SafetyClassifier: .gortex -> Protected",
                SafetyClassifier.Classify(@"C:\Users\Test\.gortex\store\store.sqlite").Level == SafetyLevel.Protected);
            Check("SafetyClassifier: T3 statev2.sqlite -> Protected",
                SafetyClassifier.Classify(@"C:\Users\Test\.t3\userdata\statev2.sqlite").Level == SafetyLevel.Protected);
            Check("SafetyClassifier: Documents -> Protected",
                SafetyClassifier.Classify(@"C:\Users\Test\Documents\report.docx").Level == SafetyLevel.Protected);
        }

        static void GrowthAndSnapshotTests(string dir)
        {
            string snapFile = Path.Combine(dir, "snapshots-test.json");
            var s1 = new FolderSnapshot
            {
                Id = "s1", TimeUtc = DateTime.UtcNow.AddDays(-2).ToString("o"), Trigger = "manual",
                FolderSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) {
                    { @"C:\Users\Test\AppData\Local\pnpm-cache", 100L << 20 },
                    { @"C:\Users\Test\.gortex", 200L << 20 }
                },
                InstalledApps = new List<AppSnapshotItem> { new AppSnapshotItem { Name = "AppA", Version = "1.0" } }
            };
            var s2 = new FolderSnapshot
            {
                Id = "s2", TimeUtc = DateTime.UtcNow.ToString("o"), Trigger = "manual",
                FolderSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) {
                    { @"C:\Users\Test\AppData\Local\pnpm-cache", 350L << 20 },
                    { @"C:\Users\Test\.gortex", 200L << 20 },
                    { @"C:\Users\Test\AppData\Local\newapp-updater", 500L << 20 }
                },
                InstalledApps = new List<AppSnapshotItem> {
                    new AppSnapshotItem { Name = "AppA", Version = "1.1" },
                    new AppSnapshotItem { Name = "AppB", Version = "2.0" }
                }
            };
            FolderSnapshotStore.SaveSnapshot(s1, 14, snapFile);
            FolderSnapshotStore.SaveSnapshot(s2, 14, snapFile);
            var loaded = FolderSnapshotStore.LoadAll(snapFile);
            Check("SnapshotStore round-trips 2 snapshots", loaded.Count == 2, "got " + loaded.Count);

            var diff = FolderSnapshotStore.Diff(s1, s2);
            Check("SnapshotStore.Diff detects grown folder (+250 MB) and new folder (+500 MB)",
                diff.GrownFolders.Any(g => g.Path.Contains("pnpm-cache") && g.DeltaBytes == (250L << 20)) &&
                diff.GrownFolders.Any(g => g.Path.Contains("newapp-updater") && g.IsNew && g.DeltaBytes == (500L << 20)),
                "count=" + diff.GrownFolders.Count);
            Check("SnapshotStore.Diff detects new app AppB and updated app AppA",
                diff.NewApps.Any(a => a.Name == "AppB") && diff.UpdatedApps.Any(a => a.Name == "AppA" && a.Version == "1.1"));

            // InstalledApps helper executes cleanly without throwing
            var apps = GrowthAnalyzer.InstalledApps(null);
            Check("GrowthAnalyzer.InstalledApps returns entries", apps != null && apps.Count > 0, "count=" + (apps == null ? 0 : apps.Count));
        }

        static void RelocatorTests(string dir)
        {
            string why;
            Check("RelocateGuard DENY system drive C:", !RelocateGuard.CheckDestination(@"C:\DevCaches\pnpm", 1024, out why), why);
            Check("RelocateGuard DENY drive root F:\\", !RelocateGuard.CheckDestination(@"F:\", 1024, out why), why);
            Check("RelocateGuard DENY Program Files on F:", !RelocateGuard.CheckDestination(@"F:\Program Files\cache", 1024, out why), why);
            Check("RelocateGuard DENY impossible space requirement", !RelocateGuard.CheckDestination(@"F:\DevCaches\test", 100L << 40, out why), why);
            Check("RelocateGuard ALLOW valid F: destination", RelocateGuard.CheckDestination(Path.Combine(dir, "reloc-dst"), 1024, out why), why);

            Check("RelocateGuard.CheckOldCopyCleanup DENY same drive", !RelocateGuard.CheckOldCopyCleanup(@"F:\a\b", @"F:\c\d", out why));
            Check("RelocateGuard.CheckOldCopyCleanup DENY Windows path", !RelocateGuard.CheckOldCopyCleanup(@"C:\Windows\Temp", Path.Combine(dir, "reloc-dst"), out why));

            // Throwaway copy + verify (zero writes to HKCU\Environment)
            string src = Path.Combine(dir, "reloc-src");
            string dst = Path.Combine(dir, "reloc-dst");
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            File.WriteAllBytes(Path.Combine(src, "a.bin"), new byte[1234]);
            File.WriteAllBytes(Path.Combine(src, @"sub\b.bin"), new byte[567]);
            int files; long bytes;
            bool ok = true; string copyErr = "";
            try { CacheRelocator.CopyDirectorySafe(src, dst, CancellationToken.None, null, out files, out bytes); }
            catch (Exception ex) { ok = false; files = 0; bytes = 0; copyErr = ex.Message; }
            Check("CacheRelocator.CopyDirectorySafe copies and verifies count/bytes", ok && files == 2 && bytes == 1801 && File.Exists(Path.Combine(dst, @"sub\b.bin")),
                "ok=" + ok + " files=" + files + " bytes=" + bytes + (copyErr.Length > 0 ? " err=" + copyErr : ""));

            // Settings JSON round-trip check
            var s = new Settings { FontScale = 1.15, CompactRows = true, HiddenModules = new List<string> { "profiles", "dev" }, AutoDailySnapshot = false };
            string sj = Json.To(s);
            var sBack = Json.From<Settings>(sj);
            Check("Settings round-trips FontScale, CompactRows, HiddenModules",
                sBack != null && Math.Abs(sBack.FontScale - 1.15) < 0.01 && sBack.CompactRows && sBack.HiddenModules.Contains("profiles") && !sBack.AutoDailySnapshot);
        }
    }
}
