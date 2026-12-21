using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    public static partial class SelfTest
    {
        static void DiskAnalyzerTests(string dir)
        {
            string root = Path.Combine(dir, "analyzer-tree");
            string subA = Path.Combine(root, "Media");
            string subB = Path.Combine(root, "Docs");
            Directory.CreateDirectory(subA);
            Directory.CreateDirectory(subB);
            File.WriteAllBytes(Path.Combine(subA, "clip.mp4"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(subA, "backup.iso"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(subB, "notes.txt"), new byte[512]);

            var res = DiskAnalyzer.ScanFolderFallback(root, CancellationToken.None);
            Check("DiskAnalyzer.ScanFolderFallback counts 3 files and 2 folders",
                res != null && res.Root != null && res.TotalFiles == 3 && res.TotalFolders == 2,
                res == null ? "null" : ("files=" + res.TotalFiles + " dirs=" + res.TotalFolders));
            Check("DiskAnalyzer.ScanFolderFallback sums bytes accurately",
                res != null && res.Root != null && res.Root.SizeBytes == 6656,
                res == null || res.Root == null ? "null" : res.Root.SizeBytes.ToString());
            Check("DiskAnalyzer builds extension summary",
                res != null && res.Extensions.Any(e => e.Extension == ".mp4") && res.Extensions.Any(e => e.Extension == ".iso"));

            Check("MatchesWildcard *.iso matches backup.iso", DiskAnalyzer.MatchesWildcard("backup.iso", "*.iso"));
            Check("MatchesWildcard test?.log matches test1.log", DiskAnalyzer.MatchesWildcard("test1.log", "test?.log"));
            Check("MatchesWildcard test?.log rejects test12.log", !DiskAnalyzer.MatchesWildcard("test12.log", "test?.log"));

            var hits = DiskAnalyzer.SearchFiles(res.Root, "*.iso", 1024, null, 50);
            Check("DiskAnalyzer.SearchFiles finds backup.iso", hits.Count == 1 && hits[0].Name == "backup.iso", "count=" + hits.Count);

            string csv = Path.Combine(dir, "analyzer-export.csv");
            DiskAnalyzer.ExportCsv(csv, res.Root, 100);
            Check("DiskAnalyzer.ExportCsv writes non-empty CSV", File.Exists(csv) && new FileInfo(csv).Length > 0);
        }

        static void DriverStoreTests()
        {
            string sample =
                "Microsoft PnP Utility\r\n\r\n" +
                "Published Name:     oem10.inf\r\n" +
                "Original Name:      nv_dispi.inf\r\n" +
                "Provider Name:      NVIDIA\r\n" +
                "Class Name:         Display\r\n" +
                "Driver Version:     05/10/2024 31.0.15.5585\r\n" +
                "Signer Name:        Microsoft Windows Hardware Compatibility Publisher\r\n\r\n" +
                "Published Name:     oem22.inf\r\n" +
                "Original Name:      nv_dispi.inf\r\n" +
                "Provider Name:      NVIDIA\r\n" +
                "Class Name:         Display\r\n" +
                "Driver Version:     12/03/2024 32.0.15.6636\r\n" +
                "Signer Name:        Microsoft Windows Hardware Compatibility Publisher\r\n\r\n" +
                "Published Name:     oem5.inf\r\n" +
                "Original Name:      rt640x64.inf\r\n" +
                "Provider Name:      Realtek\r\n" +
                "Class Name:         Net\r\n" +
                "Driver Version:     03/01/2024 10.71.312.2024\r\n" +
                "Signer Name:        Microsoft Windows Hardware Compatibility Publisher\r\n";

            var pkgs = DriverStoreManager.ParsePnputilOutput(sample);
            Check("ParsePnputilOutput extracts 3 packages", pkgs.Count == 3, "count=" + pkgs.Count);

            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem22.inf", "oem5.inf" };
            DriverStoreManager.ClassifySuperseded(pkgs, active);

            var oldNv = pkgs.FirstOrDefault(p => p.PublishedName == "oem10.inf");
            var newNv = pkgs.FirstOrDefault(p => p.PublishedName == "oem22.inf");
            var realtek = pkgs.FirstOrDefault(p => p.PublishedName == "oem5.inf");

            Check("DriverStore marks ONLY older inactive oem10.inf CanDelete (unticked)",
                oldNv != null && oldNv.CanDelete && !oldNv.IsChecked && oldNv.RiskText == "Optional");
            Check("DriverStore locks active latest oem22.inf as Protected",
                newNv != null && !newNv.CanDelete && newNv.IsInUse && newNv.RiskText == "Protected");
            Check("DriverStore locks active oem5.inf as Protected",
                realtek != null && !realtek.CanDelete && realtek.IsInUse && realtek.RiskText == "Protected");
        }

        static void SystemStorageAndEmptyTests(string dir)
        {
            string vss =
                "vssadmin 1.1 - Volume Shadow Copy Service administrative command-line tool\r\n" +
                "Shadow Copy Storage association\r\n" +
                "   For volume: (C:)\\\\?\\Volume{abc}\\\r\n" +
                "   Used Shadow Copy Storage space: 4.50 GB (1%)\r\n" +
                "   Allocated Shadow Copy Storage space: 5.00 GB (2%)\r\n" +
                "   Maximum Shadow Copy Storage space: 10.00 GB (4%)\r\n";
            var si = SystemStorageManager.ParseVssShadowStorage(vss);
            Check("ParseVssShadowStorage parses used/max GB", si != null && si.UsedBytes > 4L << 30 && si.MaxBytes >= 10L << 30,
                si == null ? "null" : ("used=" + si.UsedBytes + " max=" + si.MaxBytes));

            var coYes = SystemStorageManager.ParseCompactOsQuery("The system is in the Compact state. It will remain in this state unless an administrator changes it.");
            var coNo = SystemStorageManager.ParseCompactOsQuery("The system is not in the Compact state but may become compact as needed.");
            Check("ParseCompactOsQuery distinguishes compact vs not compact", coYes.IsCompact && !coNo.IsCompact);

            var trimOn = SystemStorageManager.ParseDisableDeleteNotify("NTFS DisableDeleteNotify = 0  (Disabled)");
            var trimOff = SystemStorageManager.ParseDisableDeleteNotify("NTFS DisableDeleteNotify = 1  (Enabled)");
            Check("ParseDisableDeleteNotify decodes 0=enabled and 1=disabled", trimOn.NtfsTrimEnabled && !trimOff.NtfsTrimEnabled);

            // Empty folder scan: must find nested empty folder, ignore non-empty, and skip .git / node_modules even when empty!
            string eRoot = Path.Combine(dir, "empty-scan");
            string emptyLeaf = Path.Combine(eRoot, @"A\EmptySub");
            string nonEmpty = Path.Combine(eRoot, "KeepDir");
            string emptyGit = Path.Combine(eRoot, ".git");
            string emptyNm = Path.Combine(eRoot, "node_modules");
            Directory.CreateDirectory(emptyLeaf);
            Directory.CreateDirectory(nonEmpty);
            Directory.CreateDirectory(emptyGit);
            Directory.CreateDirectory(emptyNm);
            File.WriteAllText(Path.Combine(nonEmpty, "file.txt"), "keep");

            var found = EmptyAndShortcutScanner.ScanEmptyDirs(eRoot, CancellationToken.None);
            string emptyParent = Path.Combine(eRoot, "A");
            Check("ScanEmptyDirs finds EmptySub then parent A deepest-first (unticked, Review) and skips .git/node_modules/KeepDir",
                found.Count == 2 &&
                string.Equals(found[0].Path, emptyLeaf, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(found[1].Path, emptyParent, StringComparison.OrdinalIgnoreCase) &&
                found.All(f => !f.IsChecked && f.RiskText == "Review"),
                string.Join(" | ", found.Select(f => f.Path)));
        }
    }
}
