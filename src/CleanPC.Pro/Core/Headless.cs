using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    public class CliArgs
    {
        public bool Auto, DryRun, Safe, AllDrives, Help, SelfTest, Gui = true, AutoScan, HealthAlert, BenchIndex;
        public List<string> Drives = new List<string>();
        public string Preset = "Safe", SelfTestDir, Tab, DemoLockDir, BenchDrive;

        public static CliArgs Parse(string[] args)
        {
            var a = new CliArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string s = args[i].ToLowerInvariant();
                switch (s)
                {
                    case "--auto": a.Auto = true; break;
                    case "--dryrun": case "--dry-run": a.DryRun = true; break;
                    case "--safe": a.Safe = true; a.Preset = "Safe"; break;
                    case "--all-drives": a.AllDrives = true; break;
                    case "--help": case "-h": case "/?": a.Help = true; break;
                    case "--selftest": a.SelfTest = true; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) a.SelfTestDir = args[++i]; break;
                    case "--bench-index": a.BenchIndex = true; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) a.BenchDrive = args[++i]; break;
                    case "--health-alert": a.HealthAlert = true; break;
                    case "--preset": if (i + 1 < args.Length) a.Preset = args[++i]; break;
                    case "--autoscan": a.AutoScan = true; break;
                    case "--demo-locks": if (i + 1 < args.Length) a.DemoLockDir = args[++i]; break;   // hidden test hook: cleans ONLY that throwaway folder through the normal post-clean flow
                    case "--tab": if (i + 1 < args.Length) a.Tab = args[++i]; break;
                    case "--drives":
                        if (i + 1 < args.Length) a.Drives.AddRange(args[++i].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                        break;
                }
            }
            a.Gui = !(a.Auto || a.DryRun || a.Help || a.SelfTest || a.HealthAlert || a.BenchIndex);
            return a;
        }
    }

    /// <summary>No-UI mode used by the scheduled task and for testing: --auto / --dryrun / --safe / --drives C,D / --all-drives.</summary>
    public static class Headless
    {
        public const string HelpText =
            "PC Cache Cleaner Pro " + AppInfo.Version + " - command line\r\n" +
            "  CleanPC-Pro.exe                      start the window\r\n" +
            "  --dryrun [--drives C,D | --all-drives]   scan and list, delete nothing\r\n" +
            "  --auto   [--safe] [--drives C,D | --all-drives]   delete the pre-ticked SAFE items, no UI\r\n" +
            "  --preset Safe|Developer|Deep         which items --auto/--dryrun select (RISKY items are never selected)\r\n" +
            "  --selftest [folder]                  run the built-in tests in a throwaway folder\r\n" +
            "  --health-alert                       run daily space/SMART check (notify only on warning)\r\n" +
            "Default drive: the system drive. Log: CleanPC-Pro-log.txt next to the exe.";

        public static int Run(CliArgs a)
        {
            Native.AttachConsole(-1);
            if (a.Help) { Console.WriteLine(HelpText); return 0; }
            if (a.SelfTest) return SelfTest.Run(a.SelfTestDir);
            if (a.HealthAlert) return HealthAlertScheduler.RunAlertCheckHeadless();
            if (a.BenchIndex) return RunBenchIndex(a.BenchDrive);

            Log.Write("=== Run start (headless v" + AppInfo.InformationalVersion + ") === admin=" + AppInfo.IsAdmin + " dryrun=" + a.DryRun + " preset=" + a.Preset);
            var settings = Settings.Current;
            var drives = Drives.Resolve(a.Drives, a.AllDrives);
            if (drives.Count == 0) drives = Drives.Resolve(new[] { AppInfo.SystemDrive }, false);
            Console.WriteLine("PC Cache Cleaner Pro " + AppInfo.InformationalVersion + "   mode: " + (a.DryRun ? "DRY RUN (nothing deleted)" : "auto") + "   admin: " + AppInfo.IsAdmin);
            Console.WriteLine("Drives: " + string.Join(", ", drives));
            var freeStart = drives.ToDictionary(d => d, d => Drives.FreeOf(d));
            if (!AppInfo.IsAdmin) Console.WriteLine("(not elevated: Windows\\Temp, Windows Update cache and shadow copies are not scanned)");

            var prog = new Progress<string>(m => { });
            var res = TargetBuilder.Build(drives, prog, CancellationToken.None);
            Presets.Apply(a.Preset, res.Targets, settings);
            foreach (var t in res.Targets.OrderBy(t => t.Category).ThenByDescending(t => t.Size))
            {
                Console.WriteLine("  [{0}] {1,10}  {2,-9} {3}{4}", t.IsChecked ? "x" : " ", Fmt.Size(t.Size), t.RiskText, t.Name, string.IsNullOrEmpty(t.Note) ? "" : "   - " + t.Note);
                Log.Write("FOUND " + Fmt.Size(t.Size).PadLeft(12) + "  " + t.Name + "  [" + t.Category + "] selected=" + t.IsChecked);
            }
            Console.WriteLine("Report only (never deleted): " + res.Report.Count);
            foreach (var r in res.Report.OrderByDescending(r => r.Size)) { Console.WriteLine("  {0,10}  {1}", Fmt.Size(r.Size), r.Name); Log.Write("REPORT " + Fmt.Size(r.Size) + "  " + r.Name); }
            var sel = res.Targets.Where(t => t.IsChecked).ToList();
            long totalSel = sel.Sum(t => Math.Max(0, t.Size));
            Console.WriteLine("Scan: {0} cleanup rows ({1} total found), {2} report rows, {3} folders visited{4}",
                res.Targets.Count, Fmt.Size(res.Targets.Sum(t => Math.Max(0, t.Size))), res.Report.Count, res.Info.DirsVisited, res.Info.WalkTimedOut ? ", drive walk hit its time limit" : "");
            long freed = 0;
            if (a.DryRun)
            {
                Console.WriteLine("DRY RUN - would free about {0} ({1} items selected)", Fmt.Size(totalSel), sel.Count);
                Log.Write("=== TOTAL WOULD FREE " + Fmt.Size(totalSel) + " ===");
            }
            else
            {
                if (settings.RestorePointBeforeClean && AppInfo.IsAdmin) { var rp = RestorePoint.Create("PC Cache Cleaner Pro (scheduled clean)"); if (rp != null) Console.WriteLine("Restore point not created: " + rp); }
                var r = CleanRunner.Run(sel, null, CancellationToken.None, t => Console.WriteLine("  {0,10}  {1}", t.Status, t.Name));
                freed = r.Freed;
                Console.WriteLine("TOTAL FREED: " + Fmt.Size(freed));
                CleanHistory.Add(new CleanRecord { Time = DateTime.Now.ToString("s"), Mode = "auto", Drives = string.Join(",", drives), Items = r.Done, Freed = freed, Detail = a.Preset });
                SpaceHistory.Record("auto");
            }
            foreach (var d in drives) Console.WriteLine("{0} free  {1}  ->  {2}", d, Fmt.Size(freeStart[d]), Fmt.Size(Drives.FreeOf(d)));
            return 0;
        }

        static int RunBenchIndex(string driveArg)
        {
            string drv = string.IsNullOrWhiteSpace(driveArg) ? AppInfo.SystemDrive : driveArg.Trim().TrimEnd('\\').ToUpperInvariant();
            if (drv.Length == 1) drv += ":";
            string root = drv + "\\";
            Console.WriteLine("PC Cache Cleaner Pro " + AppInfo.InformationalVersion + " -- read-only VolumeIndex benchmark on " + root + " (admin=" + AppInfo.IsAdmin + ")");

            long wsBefore = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var idx = VolumeIndexCache.GetOrBuild(root, true, null, CancellationToken.None);
            sw.Stop();
            long wsAfterBuild = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;

            Console.WriteLine("Cold Build:   {0,7} ms | Mode: {1} | Files: {2:N0} | Dirs: {3:N0} | Hardlinks deduped: {4:N0}",
                sw.ElapsedMilliseconds, idx.ScanMode, idx.FileCount, idx.DirCount, idx.HardlinkDedupedCount);
            Console.WriteLine("RAM Estimate: {0} ({1:0.0} B/entry) | Working Set: {2} -> {3}",
                Fmt.Size(idx.EstimateMemoryBytes()),
                idx.Count > 0 ? (double)idx.EstimateMemoryBytes() / idx.Count : 0,
                Fmt.Size(wsBefore), Fmt.Size(wsAfterBuild));

            if (idx.IsUsnSynced)
            {
                sw.Restart();
                var sync = UsnJournalSync.SyncDelta(idx, CancellationToken.None, true);
                sw.Stop();
                Console.WriteLine("USN Sync:     {0,7} ms | Result: {1}", sw.ElapsedMilliseconds, sync);
            }

            var rootProxy = DiskAnalyzer.WrapIndex(idx).Root;
            sw.Restart(); var lf = LargeFileScanner.Scan(new[] { drv }, 100, null, CancellationToken.None); sw.Stop();
            Console.WriteLine("LargeFiles:   {0,7} ms | {1} file(s)", sw.ElapsedMilliseconds, lf.Count);

            sw.Restart(); var gr = GrowthAnalyzer.ScanWindow(new[] { drv }, 7, null, CancellationToken.None); sw.Stop();
            Console.WriteLine("Growth(7d):   {0,7} ms | {1} folder(s), {2} file(s)", sw.ElapsedMilliseconds, gr.Folders.Count, gr.RecentFiles.Count);

            sw.Restart(); var st = StaleProjectScanner.Scan(new[] { root }, 60, null, CancellationToken.None); sw.Stop();
            Console.WriteLine("StaleProj:    {0,7} ms | {1} artifact folder(s)", sw.ElapsedMilliseconds, st.Count);

            sw.Restart(); var dg = DuplicateFinder.CountSizeCollisionGroups(new[] { root }, 1024 * 1024, CancellationToken.None); sw.Stop();
            Console.WriteLine("DupPhase1:    {0,7} ms | {1} size-collision group(s)", sw.ElapsedMilliseconds, dg);

            sw.Restart(); var ds = DiskAnalyzer.SearchFiles(rootProxy, "*.exe", 1024 * 1024, null, 200); sw.Stop();
            Console.WriteLine("Search(*.exe):{0,7} ms | {1} match(es)", sw.ElapsedMilliseconds, ds.Count);

            sw.Restart(); var snap = FolderSnapshotStore.Capture(new[] { drv }, "bench", CancellationToken.None, null); sw.Stop();
            Console.WriteLine("SnapshotCap:  {0,7} ms | {1} folder(s)", sw.ElapsedMilliseconds, snap.FolderSizes.Count);

            string testSub = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Temp");
            if (System.IO.Directory.Exists(testSub))
            {
                sw.Restart(); var emp = EmptyAndShortcutScanner.ScanEmptyDirs(testSub, CancellationToken.None); sw.Stop();
                Console.WriteLine("EmptyDirs:    {0,7} ms | {1} empty dir(s) in Temp", sw.ElapsedMilliseconds, emp.Count);
            }

            VolumeIndexCache.ReleaseAll(true);
            long wsAfterRelease = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
            Console.WriteLine("After ReleaseAll(): Working Set = {0} | CachedCount = {1}", Fmt.Size(wsAfterRelease), VolumeIndexCache.CachedCount);
            return 0;
        }
    }
}
