using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace CleanPC.Pro
{
    /// <summary>Phase 1 self-tests: hardlinks, DuplicateFinder hardlink skip, BloatDetectors, ItemExplainer, Icons.xaml, prerelease updater.</summary>
    public static partial class SelfTest
    {
        static void HardlinkTests(string dir)
        {
            string hRoot = Path.Combine(dir, "hardlinks");
            string cache = Path.Combine(hRoot, "cache");
            string active = Path.Combine(hRoot, "active");
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(active);

            string solo = Path.Combine(cache, "solo.bin");
            File.WriteAllBytes(solo, new byte[1000]);

            string intA = Path.Combine(cache, "intA.bin");
            string intB = Path.Combine(cache, "intB.bin");
            File.WriteAllBytes(intA, new byte[2000]);
            int c1; Proc.Run("cmd.exe", "/c mklink /H \"" + intB + "\" \"" + intA + "\"", 15000, out c1);
            Check("internal hardlink created", c1 == 0 && File.Exists(intB), "exit " + c1);

            string extCache = Path.Combine(cache, "ext.bin");
            string extActive = Path.Combine(active, "ext_live.bin");
            File.WriteAllBytes(extCache, new byte[3000]);
            int c2; Proc.Run("cmd.exe", "/c mklink /H \"" + extActive + "\" \"" + extCache + "\"", 15000, out c2);
            Check("external hardlink created", c2 == 0 && File.Exists(extActive), "exit " + c2);

            var li = Native.GetFileLinkInfo(extCache);
            Check("GetFileLinkInfo reports LinkCount==2", li.Valid && li.LinkCount == 2 && li.FileSize == 3000, "valid=" + li.Valid + " links=" + li.LinkCount);

            var stats = CleanOps.DirSizeEx(cache, true, CancellationToken.None, null);
            Check("DirSizeEx LogicalBytes = 1000+2000+2000+3000 = 8000", stats.LogicalBytes == 8000, "got " + stats.LogicalBytes);
            Check("DirSizeEx UniqueBytes = 1000+2000+3000 = 6000", stats.UniqueBytes == 6000, "got " + stats.UniqueBytes);
            Check("DirSizeEx ReclaimableBytes = 1000+2000 = 3000", stats.ReclaimableBytes == 3000, "got " + stats.ReclaimableBytes);
            Check("DirSizeEx SharedExternalBytes = 3000", stats.SharedExternalBytes == 3000, "got " + stats.SharedExternalBytes);

            // DuplicateFinder must NOT report hardlinks to the same inode as duplicates
            var dups = DuplicateFinder.FindIn(new[] { hRoot }, 1, null, CancellationToken.None);
            Check("DuplicateFinder ignores NTFS hardlinks (0 groups)", dups.Count == 0, "groups=" + dups.Count);
        }

        static void BloatDetectorTests(string dir)
        {
            string bRoot = Path.Combine(dir, "bloat");
            string local = Path.Combine(bRoot, "Local");
            string roam = Path.Combine(bRoot, "Roaming");
            string home = Path.Combine(bRoot, "Home");
            Directory.CreateDirectory(local); Directory.CreateDirectory(roam); Directory.CreateDirectory(home);

            // 1) Electron updater (>24h old pending + installer)
            string eu = Path.Combine(local, @"fakeapp-updater\pending");
            Directory.CreateDirectory(eu);
            string euExe = Path.Combine(eu, "setup.exe");
            File.WriteAllBytes(euExe, new byte[2048]);
            File.SetLastWriteTimeUtc(euExe, DateTime.UtcNow.AddDays(-3));
            var euHits = new List<string>();
            BloatDetectors.ScanElectronUpdaters(local, "C:", (n, c, p, k, chk, note, drv, sz, hl) => euHits.Add(n), CancellationToken.None);
            Check("Electron *-updater detector finds old pending installer", euHits.Count == 1, string.Join(",", euHits));

            // 2) Squirrel app (RELEASES + superseded .nupkg + current .nupkg + old app-*)
            string sq = Path.Combine(local, "FakeSq");
            string sqPkg = Path.Combine(sq, "packages");
            Directory.CreateDirectory(sqPkg);
            Directory.CreateDirectory(Path.Combine(sq, "app-1.0.0"));
            Directory.CreateDirectory(Path.Combine(sq, "app-2.0.0"));
            Directory.CreateDirectory(Path.Combine(sq, "app-2.1.0"));
            File.WriteAllText(Path.Combine(sq, "Update.exe"), "x");
            File.WriteAllBytes(Path.Combine(sqPkg, "FakeSq-1.0.0-delta.nupkg"), new byte[1024]);
            File.WriteAllBytes(Path.Combine(sqPkg, "FakeSq-2.1.0-full.nupkg"), new byte[2048]);
            File.WriteAllText(Path.Combine(sqPkg, "RELEASES"), "ABC FakeSq-2.1.0-full.nupkg 2048");
            var sqNames = new List<string>();
            BloatDetectors.ScanSquirrelApps(local, "C:", new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                (n, c, p, k, chk, note, drv, hl) => sqNames.Add(n + ":" + chk),
                (n, c, p, k, chk, note, drv, sz, hl) => sqNames.Add(n + ":" + chk),
                CancellationToken.None);
            Check("Squirrel detects superseded .nupkg (safe), current (optional), old app-* (risky)",
                sqNames.Any(s => s.Contains("superseded") && s.EndsWith("True")) &&
                sqNames.Any(s => s.Contains("current cached") && s.EndsWith("False")) &&
                sqNames.Any(s => s.Contains("old app versions") && s.EndsWith("False")),
                string.Join(" | ", sqNames));

            // 3) VS Code .obsolete & orphaned extensions (fail-closed)
            string vsExt = Path.Combine(home, @".vscode\extensions");
            Directory.CreateDirectory(Path.Combine(vsExt, "pub.active-1.0.0"));
            Directory.CreateDirectory(Path.Combine(vsExt, "pub.old-0.9.0"));
            Directory.CreateDirectory(Path.Combine(vsExt, "pub.obs-0.1.0"));
            File.WriteAllText(Path.Combine(vsExt, "extensions.json"), "[{\"relativeLocation\":\"pub.active-1.0.0\"}]");
            File.WriteAllText(Path.Combine(vsExt, ".obsolete"), "{\"pub.obs-0.1.0\":true}");
            var ideNames = new List<string>();
            BloatDetectors.ScanIdeCachesAndOrphans(home, roam, "C:", new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                (n, c, p, k, chk, note, drv, hl) => ideNames.Add(n + ":" + string.Join(",", p.Select(Path.GetFileName))),
                CancellationToken.None);
            Check("VS Code detector separates obsolete vs orphaned and spares active extension",
                ideNames.Any(x => x.Contains("obsolete") && x.Contains("pub.obs-0.1.0")) &&
                ideNames.Any(x => x.Contains("orphaned") && x.Contains("pub.old-0.9.0")) &&
                !ideNames.Any(x => x.Contains("pub.active-1.0.0")),
                string.Join(" | ", ideNames));

            // 4) Closed-app old autosaved vs running-app autosaved
            string closedAuto = Path.Combine(roam, @"FakeClosedCraftApp\autosaved");
            string openAuto = Path.Combine(roam, @"FakeOpenRunningApp\autosaved");
            Directory.CreateDirectory(closedAuto); Directory.CreateDirectory(openAuto);
            string cf = Path.Combine(closedAuto, "old.bak"); File.WriteAllBytes(cf, new byte[2 * 1024 * 1024]);
            File.SetLastWriteTimeUtc(cf, DateTime.UtcNow.AddDays(-30));
            string of = Path.Combine(openAuto, "old.bak"); File.WriteAllBytes(of, new byte[2 * 1024 * 1024]);
            File.SetLastWriteTimeUtc(of, DateTime.UtcNow.AddDays(-30));
            var autoHits = new List<string>();
            BloatDetectors.ScanClosedAppAutosaves(new[] { roam }, "C:", 14,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "fakeopenrunningapp" },
                (n, c, p, k, chk, note, drv, sz, hl) => autoHits.Add(n + ":" + chk),
                CancellationToken.None);
            Check("Autosave detector flags closed app (unticked) and skips running app",
                autoHits.Any(x => x.Contains("FakeClosedCraftApp") && x.EndsWith("False")) &&
                !autoHits.Any(x => x.Contains("FakeOpenRunningApp")),
                string.Join(" | ", autoHits));
        }

        static void ExplainerAndIconsAndBetaUpdater()
        {
            var t = new Target { Name = "uv cache (Python)", Category = "Dev", Paths = new List<string> { @"C:\x\uv\cache" }, DefaultChecked = true, SharedHardlinkBytes = 4096 };
            var ex = ItemExplainer.ExplainTarget(t);
            Check("ItemExplainer populates uv cache with hardlink note",
                !string.IsNullOrEmpty(ex.Summary) && ex.ImpactIfDeleted.Contains("hardlink"));

            var fe = ItemExplainer.ExplainFile(@"C:\Users\Test\Downloads\setup.iso", 1024 * 1024, DateTime.Now);
            Check("ItemExplainer populates Downloads ISO explanation", !string.IsNullOrEmpty(fe.Summary) && !string.IsNullOrEmpty(fe.Recommendation));

            // Verify Icons.xaml parses cleanly and every expected Geometry key exists
            var expectedKeys = new[] {
                "IconClean", "IconGrowth", "IconHistory", "IconOwners", "IconApps", "IconMonitor", "IconStartup",
                "IconRegistry", "IconSecurity", "IconReport", "IconProfiles", "IconLarge", "IconDuplicates",
                "IconDev", "IconRelocate", "IconSettings", "IconHunter", "IconSafe", "IconOptional", "IconRisky",
                "IconProtected", "IconInfo", "IconMenu", "IconSearch"
            };
            // Register pack:// URI scheme in headless --selftest mode and verify Icons.xaml parses cleanly
            var _scheme = System.IO.Packaging.PackUriHelper.UriSchemePack;
            if (Application.ResourceAssembly == null) Application.ResourceAssembly = typeof(AppInfo).Assembly;
            var rd = new ResourceDictionary { Source = new Uri("pack://application:,,,/CleanPC-Pro;component/Ui/Themes/Icons.xaml", UriKind.Absolute) };
            var missing = expectedKeys.Where(k => !(rd[k] is Geometry)).ToList();
            Check("Icons.xaml has all " + expectedKeys.Length + " valid WPF Geometry icons", missing.Count == 0, "missing: " + string.Join(",", missing));

            // Prerelease release picker
            var fakeArr = new object[] {
                new Dictionary<string, object> {
                    { "tag_name", "v1.3.0-beta.2" }, { "prerelease", true }, { "draft", false },
                    { "assets", new object[] { new Dictionary<string, object> { { "name", "CleanPC-Pro.exe" }, { "browser_download_url", "https://example/b2" }, { "size", 100 } } } }
                },
                new Dictionary<string, object> {
                    { "tag_name", "v1.3.0-beta.3" }, { "prerelease", true }, { "draft", false },
                    { "assets", new object[] { new Dictionary<string, object> { { "name", "CleanPC-Pro.exe" }, { "browser_download_url", "https://example/b3" }, { "size", 200 } } } }
                },
                new Dictionary<string, object> {
                    { "tag_name", "v9.9.9" }, { "prerelease", false }, { "draft", true },
                    { "assets", new object[] { new Dictionary<string, object> { { "name", "CleanPC-Pro.exe" }, { "browser_download_url", "https://example/draft" }, { "size", 300 } } } }
                }
            };
            var picked = UpdateChecker.PickBestRelease(fakeArr, "CleanPC-Pro.exe");
            Check("UpdateChecker.PickBestRelease picks highest non-draft prerelease", picked != null && picked.Tag == "v1.3.0-beta.3", picked == null ? "null" : picked.Tag);
        }
    }
}
