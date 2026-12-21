using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    public static partial class SelfTest
    {
        static void OldDownloadsTests(string dir)
        {
            string dl = Path.Combine(dir, "fake-downloads");
            Directory.CreateDirectory(dl);
            string oldExe = Path.Combine(dl, "OldToolSetup.exe");
            string freshExe = Path.Combine(dl, "FreshSetup.exe");
            string oldTxt = Path.Combine(dl, "notes.txt");
            File.WriteAllBytes(oldExe, new byte[4096]);
            File.WriteAllBytes(freshExe, new byte[4096]);
            File.WriteAllText(oldTxt, "keep");
            var oldTime = DateTime.UtcNow.AddDays(-60);
            File.SetLastWriteTimeUtc(oldExe, oldTime);
            File.SetLastWriteTimeUtc(oldTxt, oldTime);

            var catalog = new List<InstalledApp> { new InstalledApp { Name = "OldTool" } };
            var found = OldDownloadsScanner.ScanFolder(dl, 30, catalog, CancellationToken.None);
            Check("OldDownloadsScanner finds ONLY 60d-old .exe (unticked, Review)",
                found.Count == 1 && string.Equals(found[0].FullPath, oldExe, StringComparison.OrdinalIgnoreCase) &&
                !found[0].IsChecked && found[0].RiskText == "Review" &&
                found[0].InstalledHint.IndexOf("installed", StringComparison.OrdinalIgnoreCase) >= 0,
                string.Join(" | ", found.Select(f => f.Name + ":" + f.InstalledHint)));
        }

        static void PackageUpdaterTests()
        {
            string wingetOut =
                "Name             Id                  Version   Available Source\r\n" +
                "---------------------------------------------------------------\r\n" +
                "7-Zip 24.01      7zip.7zip           24.01     24.09     winget\r\n" +
                "Git              Git.Git             2.44.0    2.47.1    winget\r\n" +
                "2 upgrades available.\r\n";
            var wg = PackageUpdater.ParseWingetUpgradeOutput(wingetOut);
            Check("ParseWingetUpgradeOutput extracts 2 packages cleanly",
                wg.Count == 2 && wg[0].Id == "7zip.7zip" && wg[0].AvailableVersion == "24.09" && wg[1].Id == "Git.Git",
                "count=" + wg.Count);

            string scoopOut =
                "Name      Installed Version Latest Version Missing Dependencies Info\r\n" +
                "----      ----------------- -------------- -------------------- ----\r\n" +
                "ripgrep   14.1.0            14.1.1\r\n" +
                "jq        1.7               1.7.1\r\n";
            var sc = PackageUpdater.ParseScoopStatusOutput(scoopOut);
            Check("ParseScoopStatusOutput extracts 2 packages cleanly",
                sc.Count == 2 && sc[0].Name == "ripgrep" && sc[0].AvailableVersion == "14.1.1" && sc[1].Name == "jq",
                "count=" + sc.Count);

            Check("PackageUpdater.IsSafePackageId rejects shell injection",
                !PackageUpdater.IsSafePackageId("foo & calc.exe") && PackageUpdater.IsSafePackageId("7zip.7zip"));
        }

        static void HealthAlertTests()
        {
            var goodDrives = new List<DriveEntry> { new DriveEntry { Letter = "C:", Free = 50L << 30, Size = 250L << 30 } };
            var goodDisks = new List<PhysicalDiskInfo> { new PhysicalDiskInfo { Model = "SSD", HealthPercent = 96, TemperatureC = 38, HealthStatus = "Healthy" } };
            var okRes = HealthAlertScheduler.EvaluateAlerts(goodDrives, goodDisks, 5.0, 70, 60);
            Check("HealthAlertScheduler produces 0 warnings when healthy", okRes.Warnings.Count == 0, string.Join(" | ", okRes.Warnings));

            var badDrives = new List<DriveEntry> { new DriveEntry { Letter = "C:", Free = 2L << 30, Size = 250L << 30 } };
            var badDisks = new List<PhysicalDiskInfo> { new PhysicalDiskInfo { Model = "HotSSD", HealthPercent = 60, TemperatureC = 65, HealthStatus = "Warning" } };
            var badRes = HealthAlertScheduler.EvaluateAlerts(badDrives, badDisks, 5.0, 70, 60);
            Check("HealthAlertScheduler flags low space, low health, and high temp",
                badRes.Warnings.Count >= 3,
                "warnings=" + badRes.Warnings.Count + " :: " + string.Join(" | ", badRes.Warnings));
        }
    }
}
