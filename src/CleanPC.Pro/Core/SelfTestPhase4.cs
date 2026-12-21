using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanPC.Pro
{
    public static partial class SelfTest
    {
        static void PortableAppsTests(string dir)
        {
            string u = Environment.GetEnvironmentVariable("USERPROFILE");
            Check("IsSharedContainerFolder DENY Downloads", PortableAppScanner.IsSharedContainerFolder(Path.Combine(u, "Downloads")));
            Check("IsSharedContainerFolder DENY Desktop", PortableAppScanner.IsSharedContainerFolder(Path.Combine(u, "Desktop")));
            Check("IsSharedContainerFolder DENY C:\\", PortableAppScanner.IsSharedContainerFolder(@"C:\"));
            Check("IsSharedContainerFolder DENY Program Files", PortableAppScanner.IsSharedContainerFolder(@"C:\Program Files"));

            string portDir = Path.Combine(dir, "MyPortableApp");
            Directory.CreateDirectory(portDir);
            Check("IsSharedContainerFolder ALLOW dedicated portable folder", !PortableAppScanner.IsSharedContainerFolder(portDir));

            string notepad = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot"), @"System32\notepad.exe");
            var np = PortableAppScanner.InspectPortableFolder(notepad, notepad, "Manual Pick");
            Check("InspectPortableFolder reads PE FileVersionInfo & marks System32 standalone",
                np != null && !string.IsNullOrEmpty(np.Version) && np.IsStandaloneExe,
                np == null ? "null" : ("ver=" + np.Version + " standalone=" + np.IsStandaloneExe));

            // Throwaway portable folder trace scan (must come back unticked with Review badge)
            string fakeExe = Path.Combine(portDir, "WidgetPortable.exe");
            File.WriteAllBytes(fakeExe, new byte[1024]);
            var pItem = new PortableAppItem
            {
                Name = "WidgetPortable",
                MainExePath = fakeExe,
                FolderPath = portDir,
                IsStandaloneExe = false
            };
            var traces = PortableAppScanner.ScanPortableTraces(pItem, new InstalledApp[0], LeftoverScanMode.Safe, CancellationToken.None);
            Check("ScanPortableTraces finds portable folder unticked with Review badge",
                traces.Any(t => string.Equals(t.Path, portDir, StringComparison.OrdinalIgnoreCase) && !t.IsChecked && t.RiskText == "Review"),
                "count=" + traces.Count);

            // Narrow shortcut guard checks
            string why;
            Check("LeftoverGuard.CheckShortcutFile DENY non-.lnk file", !LeftoverGuard.CheckShortcutFile(notepad, out why), why);
            Check("LeftoverGuard.CheckShortcutFile DENY directory", !LeftoverGuard.CheckShortcutFile(portDir, out why), why);
        }

        static void DiskHealthAndBenchTests(string dir)
        {
            // Synthetic 512-byte NVMe Health Log Page 0x02
            var nvmeLog = new byte[512];
            nvmeLog[0] = 0; // Critical Warning
            ushort tempK = 315; // 42 C
            nvmeLog[1] = (byte)(tempK & 0xFF);
            nvmeLog[2] = (byte)((tempK >> 8) & 0xFF);
            nvmeLog[3] = 100; // Available Spare %
            nvmeLog[4] = 10;  // Spare Threshold %
            nvmeLog[5] = 7;   // Percentage Used -> Health 93%
            Array.Copy(BitConverter.GetBytes(20000UL), 0, nvmeLog, 48, 8); // DataUnitsWritten -> 20000 * 512000 = 10,240,000,000 B
            Array.Copy(BitConverter.GetBytes(1234UL), 0, nvmeLog, 128, 8); // PowerOnHours

            var nv = DiskHealthScanner.ParseNvmeHealthLog(nvmeLog);
            Check("ParseNvmeHealthLog decodes temp/health/TBW/POH",
                nv != null && nv.TemperatureC == 42 && nv.HealthPercent == 93 &&
                nv.TotalHostWritesBytes == 20000L * 512000L && nv.PowerOnHours == 1234,
                nv == null ? "null" : ("temp=" + nv.TemperatureC + " hp=" + nv.HealthPercent + " writes=" + nv.TotalHostWritesBytes + " poh=" + nv.PowerOnHours));

            // Synthetic 362-byte ATA SMART vendor buffer (0x05 Reallocated=2, 0xC2 Temp=38)
            var ata = new byte[362];
            ata[2] = 0x05; ata[5] = 100; ata[6] = 100; ata[7] = 2;
            ata[14] = 0xC2; ata[17] = 62; ata[18] = 58; ata[19] = 38;
            var attrs = DiskHealthScanner.ParseAtaSmartVendorSpecific(ata);
            Check("ParseAtaSmartVendorSpecific decodes 0x05 and 0xC2",
                attrs.Any(a => a.IdHex == "0x05" && a.RawValueText.Contains("2")) &&
                attrs.Any(a => a.IdHex == "0xC2" && a.RawValueText.Contains("38")),
                string.Join(" | ", attrs.Select(a => a.IdHex + "=" + a.RawValueText)));

            // DiskBenchGuard refuses impossible free-space request
            string why;
            Check("DiskBenchGuard DENY 100 TB test size", !DiskBenchGuard.CheckDrive(AppInfo.SystemDrive, 100L << 40, out why), why);

            // Small 4 MB unbuffered benchmark inside throwaway folder on F: — must clean up temp file!
            string benchDir = Path.Combine(dir, "bench");
            Directory.CreateDirectory(benchDir);
            var rows = DiskBenchmark.RunInFolder(benchDir, 4L << 20, 1, true, null, CancellationToken.None);
            var leftovers = Directory.GetFiles(benchDir, "CleanPC-Pro-Bench-*.tmp");
            Check("DiskBenchmark.RunInFolder returns 4 positive rows and deletes temp file",
                rows.Count == 4 && rows.All(r => r.ReadMBs > 0 && r.WriteMBs > 0) && leftovers.Length == 0,
                "rows=" + rows.Count + " leftovers=" + leftovers.Length);
        }
    }
}
