using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanPC.Pro
{
    public class NvmeHealthData
    {
        public byte CriticalWarning { get; set; }
        public int? TemperatureC { get; set; }
        public int AvailableSparePercent { get; set; }
        public int AvailableSpareThresholdPercent { get; set; }
        public int PercentageUsed { get; set; }
        public int HealthPercent { get; set; }
        public ulong DataUnitsRead { get; set; }
        public ulong DataUnitsWritten { get; set; }
        public long TotalHostReadsBytes { get; set; }
        public long TotalHostWritesBytes { get; set; }
        public long PowerCycles { get; set; }
        public long PowerOnHours { get; set; }
        public long UnsafeShutdowns { get; set; }
        public long MediaErrors { get; set; }
        public long ErrorLogEntries { get; set; }
    }

    public class SmartAttribute : ObservableObject
    {
        public string IdHex { get; set; }
        public string Name { get; set; }
        public int Current { get; set; }
        public int Worst { get; set; }
        public int Threshold { get; set; }
        public string RawValueText { get; set; }
        public string StatusText { get; set; }
        public string RiskText { get; set; }

        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }
    }

    public class PhysicalDiskInfo : ObservableObject
    {
        public int DeviceIndex { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string FirmwareVersion { get; set; }
        public string MediaType { get; set; }
        public string BusType { get; set; }
        public long SizeBytes { get; set; }
        public string SizeText { get; set; }
        public string DriveLetters { get; set; }
        public string HealthStatus { get; set; }
        public int? HealthPercent { get; set; }
        public string HealthPercentText { get; set; }
        public int? TemperatureC { get; set; }
        public string TemperatureText { get; set; }
        public string TemperatureRiskText { get; set; }
        public long? PowerOnHours { get; set; }
        public string PowerOnHoursText { get; set; }
        public long? PowerCycles { get; set; }
        public long? TotalHostWritesBytes { get; set; }
        public string TotalHostWritesText { get; set; }
        public long? TotalHostReadsBytes { get; set; }
        public string TotalHostReadsText { get; set; }
        public int? AvailableSparePercent { get; set; }
        public long? UnsafeShutdowns { get; set; }
        public long? ReadErrors { get; set; }
        public long? WriteErrors { get; set; }
        public long? MediaErrors { get; set; }
        public string SmartSource { get; set; }
        public string RiskText { get; set; }
        public List<SmartAttribute> Attributes { get; set; }

        public string MediaBusText { get; set; }
        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }

        public PhysicalDiskInfo()
        {
            Model = "";
            SerialNumber = "";
            FirmwareVersion = "";
            MediaType = "Unknown";
            BusType = "Unknown";
            SizeText = "—";
            DriveLetters = "—";
            HealthStatus = "Unknown";
            HealthPercentText = "Unknown";
            TemperatureText = "—";
            TemperatureRiskText = "Info";
            PowerOnHoursText = "—";
            TotalHostWritesText = "—";
            TotalHostReadsText = "—";
            SmartSource = "Basic Inventory";
            RiskText = "Info";
            Attributes = new List<SmartAttribute>();
            MediaBusText = "Unknown";
            TooltipTitle = "";
            TooltipWhat = "";
            TooltipImpact = "";
            TooltipRecommendation = "";
            TooltipPaths = "";
        }
    }

    /// <summary>100% read-only physical disk health and SMART scanner using WMI, MSFT Storage, NVMe Log Page 0x02, and ATA SMART.</summary>
    public static class DiskHealthScanner
    {
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 0x00000001;
        const uint FILE_SHARE_WRITE = 0x00000002;
        const uint OPEN_EXISTING = 3;
        const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        const uint StorageAdapterProtocolSpecificProperty = 49;
        const uint StorageDeviceProtocolSpecificProperty = 50;
        const uint PropertyStandardQuery = 0;
        const uint ProtocolTypeNvme = 3;
        const uint NVMeDataTypeLogPage = 2;
        const uint NVMeLogPageHealthInfo = 2;

        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        struct STORAGE_PROTOCOL_SPECIFIC_DATA
        {
            public uint ProtocolType;
            public uint DataType;
            public uint ProtocolDataRequestValue;
            public uint ProtocolDataRequestSubValue;
            public uint ProtocolDataOffset;
            public uint ProtocolDataLength;
            public uint FixedProtocolReturnData;
            public uint ProtocolDataRequestSubValue2;
            public uint ProtocolDataRequestSubValue3;
            public uint ProtocolDataRequestSubValue4;
        }

        class InternalDiskMeta
        {
            public PhysicalDiskInfo Info;
            public string PnpDeviceId = "";
            public string DeviceIdPath = "";
            public bool PredictFailure;
            public bool HasNvmeLog;
            public bool HasAtaSmart;
            public bool HasReliability;
            public bool IsVirtual;
            public string WmiHealthStatus = "";
        }

        /// <summary>Parses a 512-byte NVMe SMART / Health Information Log Page (0x02) buffer.</summary>
        public static NvmeHealthData ParseNvmeHealthLog(byte[] log512)
        {
            if (log512 == null || log512.Length < 192) return null;

            byte critWarn = log512[0];
            ushort kelvin = (ushort)(log512[1] | (log512[2] << 8));
            int? tempC = kelvin > 0 ? (int?)((int)kelvin - 273) : null;
            int availSpare = log512[3];
            int spareThresh = log512[4];
            int pctUsed = log512[5];
            int healthPct = Math.Max(0, Math.Min(100, 100 - pctUsed));

            ulong duRead = ReadUInt64LE(log512, 32);
            ulong duWritten = ReadUInt64LE(log512, 48);
            ulong powerCycles = ReadUInt64LE(log512, 112);
            ulong powerOnHours = ReadUInt64LE(log512, 128);
            ulong unsafeShutdowns = ReadUInt64LE(log512, 144);
            ulong mediaErrors = ReadUInt64LE(log512, 160);
            ulong errorLogEntries = ReadUInt64LE(log512, 176);

            return new NvmeHealthData
            {
                CriticalWarning = critWarn,
                TemperatureC = tempC,
                AvailableSparePercent = availSpare,
                AvailableSpareThresholdPercent = spareThresh,
                PercentageUsed = pctUsed,
                HealthPercent = healthPct,
                DataUnitsRead = duRead,
                DataUnitsWritten = duWritten,
                TotalHostReadsBytes = DataUnitsToBytes(duRead),
                TotalHostWritesBytes = DataUnitsToBytes(duWritten),
                PowerCycles = ClampToInt64(powerCycles),
                PowerOnHours = ClampToInt64(powerOnHours),
                UnsafeShutdowns = ClampToInt64(unsafeShutdowns),
                MediaErrors = ClampToInt64(mediaErrors),
                ErrorLogEntries = ClampToInt64(errorLogEntries)
            };
        }

        /// <summary>Parses a 512-byte ATA SMART VendorSpecific attribute block (12-byte entries starting at offset 2).</summary>
        public static List<SmartAttribute> ParseAtaSmartVendorSpecific(byte[] vendorData)
        {
            return ParseAtaSmartVendorSpecific(vendorData, null);
        }

        static List<SmartAttribute> ParseAtaSmartVendorSpecific(byte[] vendorData, Dictionary<byte, byte> thresholds)
        {
            var result = new List<SmartAttribute>();
            if (vendorData == null || vendorData.Length < 14) return result;

            var ci = CultureInfo.CurrentCulture;
            for (int i = 0; i < 30; i++)
            {
                int off = 2 + (i * 12);
                if (off + 12 > vendorData.Length) break;

                byte id = vendorData[off];
                if (id == 0) break;

                int current = vendorData[off + 3];
                int worst = vendorData[off + 4];
                int threshold = 0;
                if (thresholds != null)
                {
                    byte th;
                    if (thresholds.TryGetValue(id, out th)) threshold = th;
                }

                ulong rawVal = ReadUInt48LE(vendorData, off + 5);
                byte rawLowByte = vendorData[off + 5];

                string name;
                string what;
                string impact;
                DescribeAtaAttribute(id, out name, out what, out impact);

                string rawText;
                if (id == 0xC2 || id == 0xBE)
                    rawText = rawLowByte.ToString(ci) + " °C";
                else if (id == 0x09)
                    rawText = rawVal.ToString("N0", ci) + " h";
                else
                    rawText = rawVal.ToString("N0", ci);

                string riskText = "Info";
                string statusText = "Info";
                string rec = "Informational wear or usage counter; compare trends over time.";

                if (threshold > 0 && current > 0 && current <= threshold)
                {
                    riskText = "RISKY";
                    statusText = "Threshold";
                    rec = "Back up important data immediately and plan to replace this drive.";
                }
                else if (id == 0xC5 || id == 0xC6 || id == 0xBB)
                {
                    if (rawVal > 0)
                    {
                        riskText = "RISKY";
                        statusText = "Warning";
                        rec = "Non-zero unreadable or pending sectors indicate media degradation. Back up data and run surface diagnostics.";
                    }
                    else
                    {
                        riskText = "Safe";
                        statusText = "OK";
                        rec = "Zero errors reported.";
                    }
                }
                else if (id == 0x05 || id == 0xC4 || id == 0x0A)
                {
                    if (rawVal > 16)
                    {
                        riskText = "RISKY";
                        statusText = "Critical";
                        rec = "High reallocated sector/event or spin retry count. Back up data promptly and consider replacing the drive.";
                    }
                    else if (rawVal > 0)
                    {
                        riskText = "Optional";
                        statusText = "Watch";
                        rec = "Monitor this count. If it continues climbing, back up data and replace the drive.";
                    }
                    else
                    {
                        riskText = "Safe";
                        statusText = "OK";
                        rec = "Zero events reported.";
                    }
                }
                else if (id == 0xC2 || id == 0xBE)
                {
                    if (rawLowByte >= 70)
                    {
                        riskText = "RISKY";
                        statusText = "Hot";
                        rec = "Drive temperature is very high. Improve case airflow or add cooling.";
                    }
                    else if (rawLowByte >= 55)
                    {
                        riskText = "Optional";
                        statusText = "Warm";
                        rec = "Drive is running warm under load; check dust filters and airflow.";
                    }
                    else
                    {
                        riskText = "Safe";
                        statusText = "OK";
                        rec = "Operating within normal temperature limits.";
                    }
                }
                else if (id == 0xE7 || id == 0xE9)
                {
                    if (current > 0 && current <= 10)
                    {
                        riskText = "RISKY";
                        statusText = "Low Life";
                        rec = "Rated SSD endurance is nearly exhausted. Back up data and plan replacement.";
                    }
                    else if (current > 0 && current <= 30)
                    {
                        riskText = "Optional";
                        statusText = "Aging";
                        rec = "SSD endurance is getting low; keep regular backups current.";
                    }
                    else
                    {
                        riskText = "Safe";
                        statusText = "OK";
                        rec = "Healthy remaining endurance.";
                    }
                }
                else if (id == 0xC7 || id == 0xBC)
                {
                    if (rawVal > 0)
                    {
                        riskText = "Optional";
                        statusText = "Watch";
                        rec = "Often caused by a loose or faulty SATA cable or unstable power. Reseat or swap the cable if rising.";
                    }
                    else
                    {
                        riskText = "Safe";
                        statusText = "OK";
                        rec = "No interface communication errors.";
                    }
                }
                else if (id == 0x01)
                {
                    riskText = "Info";
                    statusText = "Info";
                    rec = "Note: Seagate and some vendors pack internal counters into raw read error rate; judge by normalized value vs threshold.";
                }

                result.Add(new SmartAttribute
                {
                    IdHex = "0x" + id.ToString("X2"),
                    Name = name,
                    Current = current,
                    Worst = worst,
                    Threshold = threshold,
                    RawValueText = rawText,
                    StatusText = statusText,
                    RiskText = riskText,
                    TooltipTitle = "0x" + id.ToString("X2") + " — " + name,
                    TooltipWhat = what,
                    TooltipImpact = impact,
                    TooltipRecommendation = rec,
                    TooltipPaths = "Current: " + current + "   Worst: " + worst + "   Threshold: " + (threshold > 0 ? threshold.ToString(ci) : "—") + "   Raw: " + rawText
                });
            }

            return result;
        }

        /// <summary>Scans physical drives and collects health/SMART information across 4 read-only layers.</summary>
        public static List<PhysicalDiskInfo> ScanAll(CancellationToken ct)
        {
            var metas = new Dictionary<int, InternalDiskMeta>();

            // Layer 1a: Win32_DiskDrive inventory + PNP IDs
            ProbeWin32DiskDrives(metas, ct);
            ct.ThrowIfCancellationRequested();

            // Layer 1b: Map drive letters via partitions
            MapDriveLetters(metas, ct);
            ct.ThrowIfCancellationRequested();

            // Layer 1c: MSFT_PhysicalDisk for MediaType, BusType, HealthStatus, friendly name/firmware/serial
            ProbeMsftPhysicalDisk(metas, ct);
            ct.ThrowIfCancellationRequested();

            // Layer 2: NVMe Health Log Page 0x02 via DeviceIoControl
            foreach (var kv in metas.OrderBy(k => k.Key).ToList())
            {
                ct.ThrowIfCancellationRequested();
                var m = kv.Value;
                if (m.IsVirtual) continue;
                bool tryNvme =
                    string.Equals(m.Info.BusType, "NVMe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Info.BusType, "RAID", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Info.BusType, "Unknown", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(m.Info.BusType) ||
                    (m.Info.Model != null && m.Info.Model.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0);
                if (!tryNvme) continue;

                NvmeHealthData nvme = TryReadNvmeHealthLog(m.Info.DeviceIndex);
                if (nvme != null)
                {
                    ApplyNvmeData(m, nvme);
                }
            }

            // Layer 3: MSFT_StorageReliabilityCounter
            ProbeStorageReliabilityCounters(metas, ct);
            ct.ThrowIfCancellationRequested();

            // Layer 4: ATA SMART via root\wmi
            ProbeAtaSmart(metas, ct);
            ct.ThrowIfCancellationRequested();

            var list = new List<PhysicalDiskInfo>();
            foreach (var kv in metas.OrderBy(k => k.Key))
            {
                FinalizeDisk(kv.Value);
                list.Add(kv.Value.Info);
            }
            return list;
        }

        public static string FormatHealthText(IList<PhysicalDiskInfo> disks)
        {
            var sb = new StringBuilder();
            sb.AppendLine(AppInfo.Name + " — Drive Health & SMART Report");
            sb.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Mode: " + (AppInfo.IsAdmin ? "Administrator" : "Standard user (some SMART probes may be unavailable)"));
            sb.AppendLine(new string('-', 72));

            if (disks == null || disks.Count == 0)
            {
                sb.AppendLine("No physical drives detected.");
                return sb.ToString();
            }

            foreach (var d in disks)
            {
                sb.AppendLine("Disk " + d.DeviceIndex + ": " + d.Model + "  [" + d.MediaBusText + "]");
                sb.AppendLine("  Letters:   " + d.DriveLetters + "   Size: " + d.SizeText);
                sb.AppendLine("  Health:    " + d.HealthStatus + " (" + d.HealthPercentText + ")   Temp: " + d.TemperatureText);
                sb.AppendLine("  Power-On:  " + d.PowerOnHoursText + "   Host Writes: " + d.TotalHostWritesText + "   Host Reads: " + d.TotalHostReadsText);
                sb.AppendLine("  Serial:    " + OrDash(d.SerialNumber) + "   Firmware: " + OrDash(d.FirmwareVersion));
                sb.AppendLine("  Source:    " + d.SmartSource);
                if (d.Attributes != null && d.Attributes.Count > 0)
                {
                    sb.AppendLine("  SMART / Health Attributes:");
                    foreach (var a in d.Attributes)
                    {
                        sb.AppendFormat("    {0,-6} {1,-34} {2,-9} Cur:{3,3} Wst:{4,3} Thr:{5,3} Raw:{6}",
                            a.IdHex, Trunc(a.Name, 34), a.StatusText, a.Current, a.Worst, a.Threshold, a.RawValueText);
                        sb.AppendLine();
                    }
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        public static void ExportHealthHtml(string path, IList<PhysicalDiskInfo> disks)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"/>");
            sb.AppendLine("<title>" + Fmt.Html(AppInfo.Name) + " — Drive Health Report</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',sans-serif;margin:24px;background:#f5f6f8;color:#1b1b1b;}");
            sb.AppendLine("h1{margin:0 0 4px 0;font-size:22px;} .meta{color:#5a5a5a;margin-bottom:18px;font-size:13px;}");
            sb.AppendLine(".card{background:#fff;border:1px solid #d0d5dd;border-radius:8px;padding:16px;margin-bottom:18px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:13px;margin-top:10px;}");
            sb.AppendLine("th,td{padding:6px 8px;border-bottom:1px solid #e5e7eb;text-align:left;}");
            sb.AppendLine("th{background:#f0f2f5;font-weight:600;} td.num,th.num{text-align:right;}");
            sb.AppendLine(".badge{display:inline-block;padding:2px 8px;border-radius:10px;font-size:11.5px;font-weight:600;}");
            sb.AppendLine(".Safe{background:#e3f5e8;color:#1a7f37;} .Optional{background:#fff3cd;color:#8a5a00;} .RISKY{background:#fde7e9;color:#c62828;} .Info{background:#e6f0fa;color:#1f5f99;}");
            sb.AppendLine(".kv{display:flex;flex-wrap:wrap;gap:14px;font-size:13px;margin:8px 0 10px 0;}");
            sb.AppendLine(".kv span b{color:#5a5a5a;font-weight:600;}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h1>" + Fmt.Html(AppInfo.Name) + " — Drive Health &amp; SMART Report</h1>");
            sb.AppendLine("<div class=\"meta\">Generated " + Fmt.Html(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) + " &middot; Mode: " + (AppInfo.IsAdmin ? "Administrator" : "Standard User") + "</div>");

            if (disks == null || disks.Count == 0)
            {
                sb.AppendLine("<div class=\"card\">No physical drives detected.</div>");
            }
            else
            {
                foreach (var d in disks)
                {
                    string cls = BadgeClass(d.RiskText);
                    sb.AppendLine("<div class=\"card\">");
                    sb.AppendLine("<h2 style=\"margin:0 0 6px 0;font-size:16px;\">Disk " + d.DeviceIndex + " &mdash; " + Fmt.Html(d.Model) +
                        " <span class=\"badge " + cls + "\">" + Fmt.Html(d.HealthStatus + " (" + d.HealthPercentText + ")") + "</span></h2>");
                    sb.AppendLine("<div class=\"kv\">");
                    sb.AppendLine("<span><b>Letters:</b> " + Fmt.Html(d.DriveLetters) + "</span>");
                    sb.AppendLine("<span><b>Type:</b> " + Fmt.Html(d.MediaBusText) + "</span>");
                    sb.AppendLine("<span><b>Size:</b> " + Fmt.Html(d.SizeText) + "</span>");
                    sb.AppendLine("<span><b>Temp:</b> " + Fmt.Html(d.TemperatureText) + "</span>");
                    sb.AppendLine("<span><b>Power-On:</b> " + Fmt.Html(d.PowerOnHoursText) + "</span>");
                    sb.AppendLine("<span><b>Host Writes:</b> " + Fmt.Html(d.TotalHostWritesText) + "</span>");
                    sb.AppendLine("<span><b>Host Reads:</b> " + Fmt.Html(d.TotalHostReadsText) + "</span>");
                    sb.AppendLine("<span><b>Serial:</b> " + Fmt.Html(OrDash(d.SerialNumber)) + "</span>");
                    sb.AppendLine("<span><b>Firmware:</b> " + Fmt.Html(OrDash(d.FirmwareVersion)) + "</span>");
                    sb.AppendLine("<span><b>Source:</b> " + Fmt.Html(d.SmartSource) + "</span>");
                    sb.AppendLine("</div>");

                    if (d.Attributes != null && d.Attributes.Count > 0)
                    {
                        sb.AppendLine("<table><thead><tr><th>ID</th><th>Attribute</th><th>Status</th><th class=\"num\">Current</th><th class=\"num\">Worst</th><th class=\"num\">Threshold</th><th class=\"num\">Raw Value</th></tr></thead><tbody>");
                        foreach (var a in d.Attributes)
                        {
                            sb.AppendLine("<tr>");
                            sb.AppendLine("<td style=\"font-family:Consolas,monospace;\">" + Fmt.Html(a.IdHex) + "</td>");
                            sb.AppendLine("<td>" + Fmt.Html(a.Name) + "</td>");
                            sb.AppendLine("<td><span class=\"badge " + BadgeClass(a.RiskText) + "\">" + Fmt.Html(a.StatusText) + "</span></td>");
                            sb.AppendLine("<td class=\"num\">" + a.Current + "</td>");
                            sb.AppendLine("<td class=\"num\">" + a.Worst + "</td>");
                            sb.AppendLine("<td class=\"num\">" + a.Threshold + "</td>");
                            sb.AppendLine("<td class=\"num\" style=\"font-family:Consolas,monospace;\">" + Fmt.Html(a.RawValueText) + "</td>");
                            sb.AppendLine("</tr>");
                        }
                        sb.AppendLine("</tbody></table>");
                    }
                    else
                    {
                        sb.AppendLine("<div class=\"meta\" style=\"margin:6px 0 0 0;\">No detailed SMART attributes available for this drive.</div>");
                    }
                    sb.AppendLine("</div>");
                }
            }
            sb.AppendLine("</body></html>");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        static string BadgeClass(string risk)
        {
            if (risk == "Safe") return "Safe";
            if (risk == "Optional") return "Optional";
            if (risk == "RISKY") return "RISKY";
            return "Info";
        }

        static void ProbeWin32DiskDrives(Dictionary<int, InternalDiskMeta> metas, CancellationToken ct)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\cimv2",
                    "SELECT Index, DeviceID, Model, SerialNumber, FirmwareRevision, Size, InterfaceType, MediaType, PNPDeviceID, Status FROM Win32_DiskDrive"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            int? idx = ToIntNullable(mo["Index"]);
                            if (idx == null) continue;

                            var meta = GetOrCreateMeta(metas, idx.Value);
                            var d = meta.Info;
                            meta.DeviceIdPath = SafeStr(mo["DeviceID"]);
                            meta.PnpDeviceId = SafeStr(mo["PNPDeviceID"]);
                            d.Model = FirstNonEmpty(d.Model, SafeStr(mo["Model"]));
                            d.SerialNumber = FirstNonEmpty(d.SerialNumber, SafeStr(mo["SerialNumber"]));
                            d.FirmwareVersion = FirstNonEmpty(d.FirmwareVersion, SafeStr(mo["FirmwareRevision"]));
                            long? sz = ToLongNullable(mo["Size"]);
                            if (sz != null && sz.Value > 0) d.SizeBytes = sz.Value;

                            string iface = SafeStr(mo["InterfaceType"]);
                            if (string.Equals(iface, "USB", StringComparison.OrdinalIgnoreCase)) d.BusType = "USB";
                            else if (d.BusType == "Unknown" && iface.Length > 0) d.BusType = iface;

                            string wmiMedia = SafeStr(mo["MediaType"]);
                            if (wmiMedia.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                meta.IsVirtual = true;
                                d.MediaType = "Virtual";
                            }
                            string wmiStatus = SafeStr(mo["Status"]);
                            if (wmiStatus.Length > 0 && meta.WmiHealthStatus.Length == 0)
                            {
                                if (string.Equals(wmiStatus, "OK", StringComparison.OrdinalIgnoreCase))
                                    meta.WmiHealthStatus = "Healthy";
                                else if (wmiStatus.IndexOf("Pred Fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         string.Equals(wmiStatus, "Error", StringComparison.OrdinalIgnoreCase))
                                    meta.WmiHealthStatus = "Unhealthy";
                                else if (string.Equals(wmiStatus, "Degraded", StringComparison.OrdinalIgnoreCase))
                                    meta.WmiHealthStatus = "Warning";
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth Win32_DiskDrive", e); }
        }

        static void MapDriveLetters(Dictionary<int, InternalDiskMeta> metas, CancellationToken ct)
        {
            var partToDisk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var diskToLetters = new Dictionary<int, List<string>>();

            try
            {
                using (var s = new ManagementObjectSearcher(@"root\cimv2",
                    "SELECT Antecedent, Dependent FROM Win32_DiskDriveToDiskPartition"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            string ant = ExtractQuotedValue(SafeStr(mo["Antecedent"]));
                            string dep = ExtractQuotedValue(SafeStr(mo["Dependent"]));
                            int idx = ParsePhysicalDriveIndex(ant);
                            if (idx >= 0 && dep.Length > 0) partToDisk[dep] = idx;
                        }
                    }
                }

                using (var s = new ManagementObjectSearcher(@"root\cimv2",
                    "SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            string part = ExtractQuotedValue(SafeStr(mo["Antecedent"]));
                            string logical = ExtractQuotedValue(SafeStr(mo["Dependent"]));
                            int idx;
                            if (part.Length > 0 && logical.Length > 0 && partToDisk.TryGetValue(part, out idx))
                            {
                                List<string> letters;
                                if (!diskToLetters.TryGetValue(idx, out letters))
                                {
                                    letters = new List<string>();
                                    diskToLetters[idx] = letters;
                                }
                                string l = logical.ToUpperInvariant();
                                if (!letters.Contains(l)) letters.Add(l);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth DriveLetterMap", e); }

            foreach (var kv in diskToLetters)
            {
                InternalDiskMeta meta;
                if (metas.TryGetValue(kv.Key, out meta))
                {
                    kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
                    meta.Info.DriveLetters = string.Join(", ", kv.Value);
                }
            }
        }

        static void ProbeMsftPhysicalDisk(Dictionary<int, InternalDiskMeta> metas, CancellationToken ct)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                    "SELECT DeviceId, FriendlyName, Model, SerialNumber, FirmwareVersion, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            int idx;
                            if (!int.TryParse(SafeStr(mo["DeviceId"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out idx))
                                continue;

                            var meta = GetOrCreateMeta(metas, idx);
                            var d = meta.Info;

                            string model = FirstNonEmpty(SafeStr(mo["FriendlyName"]), SafeStr(mo["Model"]));
                            if (model.Length > 0) d.Model = model;
                            d.SerialNumber = FirstNonEmpty(d.SerialNumber, SafeStr(mo["SerialNumber"]));
                            d.FirmwareVersion = FirstNonEmpty(d.FirmwareVersion, SafeStr(mo["FirmwareVersion"]));

                            long? sz = ToLongNullable(mo["Size"]);
                            if (sz != null && sz.Value > 0) d.SizeBytes = sz.Value;

                            int? mediaCode = ToIntNullable(mo["MediaType"]);
                            if (mediaCode != null)
                            {
                                string mt = MapMediaType(mediaCode.Value);
                                if (mt != "Unspecified") d.MediaType = mt;
                            }

                            int? busCode = ToIntNullable(mo["BusType"]);
                            if (busCode != null)
                            {
                                d.BusType = MapBusType(busCode.Value);
                                if (busCode.Value == 15 || busCode.Value == 16) meta.IsVirtual = true;
                            }

                            if (d.Model.IndexOf("Virtual Disk", StringComparison.OrdinalIgnoreCase) >= 0)
                                meta.IsVirtual = true;
                            if (meta.IsVirtual && d.MediaType == "Unknown")
                                d.MediaType = "Virtual";

                            int? healthCode = ToIntNullable(mo["HealthStatus"]);
                            if (healthCode != null)
                            {
                                meta.WmiHealthStatus = MapHealthStatus(healthCode.Value);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth MSFT_PhysicalDisk", e); }
        }

        static NvmeHealthData TryReadNvmeHealthLog(int deviceIndex)
        {
            string devPath = @"\\.\PhysicalDrive" + deviceIndex;
            IntPtr h = CreateFile(devPath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE)
            {
                h = CreateFile(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE) return null;
            }

            try
            {
                uint[] propIds = { StorageAdapterProtocolSpecificProperty, StorageDeviceProtocolSpecificProperty };
                uint[] subValues = { 0u, 0xFFFFFFFFu };
                foreach (uint propId in propIds)
                {
                    foreach (uint subVal in subValues)
                    {
                        NvmeHealthData parsed = QueryNvmeLogOnce(h, propId, subVal);
                        if (parsed != null) return parsed;
                    }
                }
                return null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        static NvmeHealthData QueryNvmeLogOnce(IntPtr h, uint propertyId, uint subValue)
        {
            int protoSize = Marshal.SizeOf(typeof(STORAGE_PROTOCOL_SPECIFIC_DATA));
            const int headerSize = 8; // PropertyId(4)+QueryType(4) == Version(4)+Size(4)
            const int logLen = 512;
            int totalSize = headerSize + protoSize + logLen;

            IntPtr buf = Marshal.AllocHGlobal(totalSize);
            try
            {
                byte[] zero = new byte[totalSize];
                Marshal.Copy(zero, 0, buf, totalSize);

                Marshal.WriteInt32(buf, 0, unchecked((int)propertyId));
                Marshal.WriteInt32(buf, 4, unchecked((int)PropertyStandardQuery));

                var req = new STORAGE_PROTOCOL_SPECIFIC_DATA
                {
                    ProtocolType = ProtocolTypeNvme,
                    DataType = NVMeDataTypeLogPage,
                    ProtocolDataRequestValue = NVMeLogPageHealthInfo,
                    ProtocolDataRequestSubValue = subValue,
                    ProtocolDataOffset = (uint)protoSize,
                    ProtocolDataLength = (uint)logLen
                };
                Marshal.StructureToPtr(req, new IntPtr(buf.ToInt64() + headerSize), false);

                uint returned;
                bool ok = DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, (uint)totalSize, buf, (uint)totalSize, out returned, IntPtr.Zero);
                if (!ok || returned < (uint)(headerSize + protoSize + 192)) return null;

                var resp = (STORAGE_PROTOCOL_SPECIFIC_DATA)Marshal.PtrToStructure(
                    new IntPtr(buf.ToInt64() + headerSize), typeof(STORAGE_PROTOCOL_SPECIFIC_DATA));
                if (resp.ProtocolDataLength < 192 || resp.ProtocolDataOffset == 0) return null;

                long logStart = headerSize + (long)resp.ProtocolDataOffset;
                if (logStart < headerSize + protoSize || logStart + 192 > returned) return null;

                int copyLen = (int)Math.Min(512L, Math.Min((long)resp.ProtocolDataLength, (long)returned - logStart));
                byte[] log = new byte[512];
                Marshal.Copy(new IntPtr(buf.ToInt64() + logStart), log, 0, copyLen);

                // Sanity check: all-zero page means controller/driver returned empty data.
                bool anyNonZero = false;
                for (int i = 0; i < copyLen; i++) { if (log[i] != 0) { anyNonZero = true; break; } }
                if (!anyNonZero) return null;

                return ParseNvmeHealthLog(log);
            }
            catch
            {
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        static void ApplyNvmeData(InternalDiskMeta meta, NvmeHealthData nvme)
        {
            var d = meta.Info;
            meta.HasNvmeLog = true;
            if (d.BusType == "Unknown" || d.BusType == "SCSI" || d.BusType == "RAID" || d.BusType.Length == 0)
                d.BusType = "NVMe";
            if (d.MediaType == "Unknown" || d.MediaType == "Unspecified")
                d.MediaType = "SSD";

            d.TemperatureC = nvme.TemperatureC;
            d.HealthPercent = nvme.HealthPercent;
            d.AvailableSparePercent = nvme.AvailableSparePercent;
            d.TotalHostReadsBytes = nvme.TotalHostReadsBytes;
            d.TotalHostWritesBytes = nvme.TotalHostWritesBytes;
            d.PowerCycles = nvme.PowerCycles;
            d.PowerOnHours = nvme.PowerOnHours;
            d.UnsafeShutdowns = nvme.UnsafeShutdowns;
            d.MediaErrors = nvme.MediaErrors;
            d.Attributes = BuildNvmeAttributes(nvme);
        }

        static List<SmartAttribute> BuildNvmeAttributes(NvmeHealthData n)
        {
            var ci = CultureInfo.CurrentCulture;
            var list = new List<SmartAttribute>();

            Action<string, string, int, int, int, string, string, string, string, string> add =
                (id, name, cur, wst, thr, raw, status, risk, what, rec) =>
                {
                    list.Add(new SmartAttribute
                    {
                        IdHex = id,
                        Name = name,
                        Current = cur,
                        Worst = wst,
                        Threshold = thr,
                        RawValueText = raw,
                        StatusText = status,
                        RiskText = risk,
                        TooltipTitle = id + " — " + name,
                        TooltipWhat = what,
                        TooltipImpact = "Read-only NVMe Log Page 0x02 telemetry reported directly by the SSD controller.",
                        TooltipRecommendation = rec,
                        TooltipPaths = "Raw value: " + raw
                    });
                };

            bool crit = n.CriticalWarning != 0;
            add("0x00", "Critical Warning", crit ? 0 : 100, crit ? 0 : 100, 0,
                "0x" + n.CriticalWarning.ToString("X2"), crit ? "Critical" : "OK", crit ? "RISKY" : "Safe",
                "Bitmask flagging spare exhaustion, temperature faults, reliability degradation, read-only mode, or volatile backup failure.",
                crit ? "Back up data immediately and inspect the drive health." : "No critical controller warnings.");

            string tempRisk = "Info", tempStatus = "Info", tempRec = "Temperature sensor did not report a value.";
            string tempText = "—";
            if (n.TemperatureC.HasValue)
            {
                int t = n.TemperatureC.Value;
                tempText = t.ToString(ci) + " °C";
                if (t >= 75) { tempRisk = "RISKY"; tempStatus = "Hot"; tempRec = "Controller is running very hot; improve airflow or add a heatsink."; }
                else if (t >= 60) { tempRisk = "Optional"; tempStatus = "Warm"; tempRec = "Elevated NVMe temperature under load; monitor cooling."; }
                else { tempRisk = "Safe"; tempStatus = "OK"; tempRec = "Operating within safe temperature range."; }
            }
            add("0x01", "Composite Temperature", n.TemperatureC ?? 0, n.TemperatureC ?? 0, 0,
                tempText, tempStatus, tempRisk,
                "Composite operating temperature reported by the NVMe controller and NAND flash.",
                tempRec);

            bool spareLow = n.AvailableSparePercent < n.AvailableSpareThresholdPercent;
            bool spareWatch = !spareLow && n.AvailableSparePercent <= Math.Max(n.AvailableSpareThresholdPercent + 10, 20);
            add("0x03", "Available Spare", n.AvailableSparePercent, n.AvailableSparePercent, n.AvailableSpareThresholdPercent,
                n.AvailableSparePercent + " %",
                spareLow ? "Critical" : (spareWatch ? "Watch" : "OK"),
                spareLow ? "RISKY" : (spareWatch ? "Optional" : "Safe"),
                "Percentage of remaining spare flash blocks available to replace worn or bad blocks.",
                spareLow ? "Spare capacity is below threshold. Back up data and replace this SSD." : "Healthy spare block reserve.");

            add("0x04", "Available Spare Threshold", n.AvailableSpareThresholdPercent, n.AvailableSpareThresholdPercent, 0,
                n.AvailableSpareThresholdPercent + " %", "Info", "Info",
                "Minimum spare block percentage defined by the manufacturer before a warning triggers.",
                "Reference threshold used to evaluate Available Spare.");

            add("0x05", "Percentage Used (Wear)", n.HealthPercent, n.HealthPercent, 0,
                n.PercentageUsed + " %",
                n.HealthPercent <= 10 ? "Critical" : (n.HealthPercent <= 30 ? "Aging" : "OK"),
                n.HealthPercent <= 10 ? "RISKY" : (n.HealthPercent <= 30 ? "Optional" : "Safe"),
                "Vendor estimate of rated SSD endurance consumed so far. Values over 100% are possible.",
                n.HealthPercent <= 10 ? "Rated write endurance is nearly exhausted; keep backups current and plan replacement." : "Normal SSD wear progression.");

            add("0x20", "Data Units Read", 100, 100, 0,
                Fmt.Size(n.TotalHostReadsBytes) + " (" + n.DataUnitsRead.ToString("N0", ci) + " units)", "Info", "Info",
                "Cumulative host data read from the SSD (each unit = 512,000 bytes).",
                "Lifetime read volume counter.");

            add("0x30", "Data Units Written", 100, 100, 0,
                Fmt.Size(n.TotalHostWritesBytes) + " (" + n.DataUnitsWritten.ToString("N0", ci) + " units)", "Info", "Info",
                "Cumulative host data written to the SSD (each unit = 512,000 bytes / TBW tracking).",
                "Compare against your SSD model's rated TBW endurance.");

            add("0x70", "Power Cycles", 100, 100, 0,
                n.PowerCycles.ToString("N0", ci), "Info", "Info",
                "Total number of times the drive has been powered on.",
                "Informational lifetime usage counter.");

            add("0x80", "Power-On Hours", 100, 100, 0,
                n.PowerOnHours.ToString("N0", ci) + " h", "Info", "Info",
                "Total hours the SSD has been powered on.",
                "Informational lifetime usage counter.");

            add("0x90", "Unsafe Shutdowns", 100, 100, 0,
                n.UnsafeShutdowns.ToString("N0", ci), "Info", "Info",
                "Power losses or hard resets where the controller did not receive a shutdown notification.",
                "Occasional unsafe shutdowns are harmless; frequent ones warrant checking PSU or sleep settings.");

            add("0xA0", "Media & Data Integrity Errors", n.MediaErrors > 0 ? 0 : 100, n.MediaErrors > 0 ? 0 : 100, 0,
                n.MediaErrors.ToString("N0", ci), n.MediaErrors > 0 ? "Warning" : "OK", n.MediaErrors > 0 ? "RISKY" : "Safe",
                "Unrecovered data integrity errors (CRC, uncorrectable ECC, or media failures) detected by the controller.",
                n.MediaErrors > 0 ? "Back up data immediately and check controller/drive replacement." : "Zero media integrity errors.");

            add("0xB0", "Error Log Entries", 100, 100, 0,
                n.ErrorLogEntries.ToString("N0", ci), "Info", "Info",
                "Lifetime count of entries logged to the NVMe Error Information Log (includes benign unsupported commands).",
                "Informational unless paired with media errors or critical warnings.");

            return list;
        }

        static void ProbeStorageReliabilityCounters(Dictionary<int, InternalDiskMeta> metas, CancellationToken ct)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                    "SELECT DeviceId, Temperature, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal, StartStopCycleCount FROM MSFT_StorageReliabilityCounter"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            int idx;
                            if (!int.TryParse(SafeStr(mo["DeviceId"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out idx))
                                continue;

                            InternalDiskMeta meta;
                            if (!metas.TryGetValue(idx, out meta)) continue;

                            var d = meta.Info;
                            meta.HasReliability = true;

                            int? temp = ToIntNullable(mo["Temperature"]);
                            if (d.TemperatureC == null && temp != null && temp.Value > 0 && temp.Value < 150)
                                d.TemperatureC = temp.Value;

                            int? wear = ToIntNullable(mo["Wear"]);
                            if (d.HealthPercent == null && wear != null && wear.Value >= 0 && wear.Value <= 100)
                                d.HealthPercent = Math.Max(0, Math.Min(100, 100 - wear.Value));

                            long? poh = ToLongNullable(mo["PowerOnHours"]);
                            if (d.PowerOnHours == null && poh != null && poh.Value >= 0)
                                d.PowerOnHours = poh.Value;

                            long? rdErr = ToLongNullable(mo["ReadErrorsTotal"]);
                            if (d.ReadErrors == null && rdErr != null && rdErr.Value >= 0)
                                d.ReadErrors = rdErr.Value;

                            long? wrErr = ToLongNullable(mo["WriteErrorsTotal"]);
                            if (d.WriteErrors == null && wrErr != null && wrErr.Value >= 0)
                                d.WriteErrors = wrErr.Value;

                            long? cycles = ToLongNullable(mo["StartStopCycleCount"]);
                            if (d.PowerCycles == null && cycles != null && cycles.Value >= 0)
                                d.PowerCycles = cycles.Value;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth MSFT_StorageReliabilityCounter", e); }
        }

        static void ProbeAtaSmart(Dictionary<int, InternalDiskMeta> metas, CancellationToken ct)
        {
            var thresholdsByInstance = new Dictionary<string, Dictionary<byte, byte>>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictThresholds"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            string inst = SafeStr(mo["InstanceName"]);
                            byte[] raw = mo["VendorSpecific"] as byte[];
                            if (inst.Length == 0 || raw == null || raw.Length < 14) continue;
                            var map = new Dictionary<byte, byte>();
                            for (int i = 0; i < 30; i++)
                            {
                                int off = 2 + (i * 12);
                                if (off + 2 > raw.Length) break;
                                byte id = raw[off];
                                if (id == 0) break;
                                map[id] = raw[off + 1];
                            }
                            thresholdsByInstance[inst] = map;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth ATA Thresholds", e); }

            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            string inst = SafeStr(mo["InstanceName"]);
                            bool predFail = false;
                            object pfObj = mo["PredictFailure"];
                            if (pfObj is bool) predFail = (bool)pfObj;

                            var meta = MatchMetaByInstance(metas.Values, inst);
                            if (meta != null && predFail) meta.PredictFailure = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth ATA FailurePredictStatus", e); }

            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_ATAPISmartData"))
                using (var col = s.Get())
                {
                    foreach (ManagementBaseObject mo in col)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            string inst = SafeStr(mo["InstanceName"]);
                            byte[] raw = mo["VendorSpecific"] as byte[];
                            if (raw == null || raw.Length < 14) continue;

                            var meta = MatchMetaByInstance(metas.Values, inst);
                            if (meta == null || meta.HasNvmeLog) continue;

                            Dictionary<byte, byte> th = null;
                            thresholdsByInstance.TryGetValue(inst, out th);
                            var attrs = ParseAtaSmartVendorSpecific(raw, th);
                            if (attrs.Count == 0) continue;

                            meta.HasAtaSmart = true;
                            meta.Info.Attributes = attrs;
                            ApplyAtaSummaryToMeta(meta, raw, attrs);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Error("DiskHealth ATA SmartData", e); }
        }

        static void ApplyAtaSummaryToMeta(InternalDiskMeta meta, byte[] raw, List<SmartAttribute> attrs)
        {
            var d = meta.Info;
            for (int i = 0; i < 30; i++)
            {
                int off = 2 + (i * 12);
                if (off + 12 > raw.Length) break;
                byte id = raw[off];
                if (id == 0) break;
                byte cur = raw[off + 3];
                ulong val = ReadUInt48LE(raw, off + 5);
                byte low = raw[off + 5];

                if ((id == 0xC2 || id == 0xBE) && d.TemperatureC == null && low > 0 && low < 150)
                    d.TemperatureC = low;
                else if (id == 0x09 && d.PowerOnHours == null)
                    d.PowerOnHours = ClampToInt64(val);
                else if (id == 0x0C && d.PowerCycles == null)
                    d.PowerCycles = ClampToInt64(val);
                else if (id == 0xE7 && d.HealthPercent == null && cur <= 100)
                    d.HealthPercent = cur;
                else if (id == 0xE9 && d.HealthPercent == null && cur > 0 && cur <= 100)
                    d.HealthPercent = cur;
            }
        }

        static InternalDiskMeta MatchMetaByInstance(IEnumerable<InternalDiskMeta> all, string instanceName)
        {
            if (string.IsNullOrWhiteSpace(instanceName)) return null;
            string normInst = NormalizePnp(instanceName);

            // 1. Exact/prefix PNPDeviceID match
            foreach (var m in all)
            {
                if (string.IsNullOrEmpty(m.PnpDeviceId)) continue;
                string normPnp = NormalizePnp(m.PnpDeviceId);
                if (normPnp.Length > 0 &&
                    (normInst.StartsWith(normPnp, StringComparison.OrdinalIgnoreCase) ||
                     normPnp.StartsWith(normInst, StringComparison.OrdinalIgnoreCase)))
                    return m;
            }

            // 2. Normalized model substring match (unique match preferred)
            string instAlpha = OnlyAlnum(instanceName);
            var modelHits = new List<InternalDiskMeta>();
            foreach (var m in all)
            {
                string modelAlpha = OnlyAlnum(m.Info.Model);
                if (modelAlpha.Length >= 5 && instAlpha.IndexOf(modelAlpha, StringComparison.OrdinalIgnoreCase) >= 0)
                    modelHits.Add(m);
            }
            if (modelHits.Count == 1) return modelHits[0];

            // 3. Fallback: if only one non-virtual SATA/non-NVMe drive exists
            var candidates = all.Where(x => !x.IsVirtual && !x.HasNvmeLog && !x.HasAtaSmart).ToList();
            if (candidates.Count == 1) return candidates[0];

            return null;
        }

        static void FinalizeDisk(InternalDiskMeta meta)
        {
            var d = meta.Info;
            var ci = CultureInfo.CurrentCulture;

            if (string.IsNullOrWhiteSpace(d.Model)) d.Model = "Disk " + d.DeviceIndex;
            d.SizeText = d.SizeBytes > 0 ? Fmt.Size(d.SizeBytes) : "—";
            d.MediaBusText = d.MediaType + " / " + d.BusType;
            d.TemperatureText = d.TemperatureC.HasValue ? d.TemperatureC.Value.ToString(ci) + " °C" : "—";
            d.TemperatureRiskText = !d.TemperatureC.HasValue ? "Info"
                : (d.TemperatureC.Value >= 70 ? "RISKY" : (d.TemperatureC.Value >= 55 ? "Optional" : "Safe"));
            d.PowerOnHoursText = d.PowerOnHours.HasValue ? d.PowerOnHours.Value.ToString("N0", ci) + " h" : "—";
            d.TotalHostWritesText = d.TotalHostWritesBytes.HasValue ? Fmt.Size(d.TotalHostWritesBytes.Value) : "—";
            d.TotalHostReadsText = d.TotalHostReadsBytes.HasValue ? Fmt.Size(d.TotalHostReadsBytes.Value) : "—";
            d.HealthPercentText = d.HealthPercent.HasValue ? d.HealthPercent.Value + "%" : "—";

            // Build source label
            var srcs = new List<string>();
            if (meta.HasNvmeLog) srcs.Add("NVMe Log 0x02");
            if (meta.HasAtaSmart) srcs.Add("ATA SMART");
            if (meta.HasReliability) srcs.Add("WMI Reliability");
            if (srcs.Count == 0)
                d.SmartSource = AppInfo.IsAdmin ? "Basic Inventory" : "Basic (Run as Admin for SMART)";
            else
                d.SmartSource = string.Join(" + ", srcs);

            // Fallback attributes when only MSFT_StorageReliabilityCounter populated data
            if (d.Attributes.Count == 0 && meta.HasReliability)
            {
                AddReliabilityFallbackAttrs(d);
            }

            // Compute HealthStatus
            bool hasRiskyAttr = d.Attributes.Any(a => a.RiskText == "RISKY");
            bool hasWatchAttr = d.Attributes.Any(a => a.RiskText == "Optional");
            if (meta.PredictFailure ||
                string.Equals(meta.WmiHealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase) ||
                (d.HealthPercent.HasValue && d.HealthPercent.Value <= 10))
            {
                d.HealthStatus = "Unhealthy";
            }
            else if (hasRiskyAttr ||
                     string.Equals(meta.WmiHealthStatus, "Warning", StringComparison.OrdinalIgnoreCase) ||
                     (d.HealthPercent.HasValue && d.HealthPercent.Value <= 30) ||
                     (d.MediaErrors.HasValue && d.MediaErrors.Value > 0) ||
                     (d.TemperatureC.HasValue && d.TemperatureC.Value >= 70))
            {
                d.HealthStatus = "Warning";
            }
            else if (string.Equals(meta.WmiHealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase) ||
                     meta.HasNvmeLog || meta.HasAtaSmart || meta.HasReliability)
            {
                d.HealthStatus = hasWatchAttr ? "Warning" : "Healthy";
            }
            else
            {
                d.HealthStatus = "Unknown";
            }

            if (d.HealthStatus == "Healthy") d.RiskText = "Safe";
            else if (d.HealthStatus == "Warning") d.RiskText = "Optional";
            else if (d.HealthStatus == "Unhealthy") d.RiskText = "RISKY";
            else d.RiskText = "Info";

            if (d.HealthPercentText == "—") d.HealthPercentText = d.HealthStatus;
            else d.HealthPercentText = d.HealthPercent.Value + "% " + d.HealthStatus;

            // Hover card properties
            d.TooltipTitle = "Disk " + d.DeviceIndex + " — " + d.Model;
            d.TooltipWhat = d.MediaBusText + " (" + d.SizeText + ") mounted as " + d.DriveLetters + ". Source: " + d.SmartSource + ".";
            d.TooltipImpact = d.HealthStatus == "Unhealthy"
                ? "Immediate risk of data loss or drive failure detected."
                : (d.HealthStatus == "Warning"
                    ? "One or more SMART counters, temperatures, or wear levels deserve attention."
                    : "No failing health indicators were reported in this read-only probe.");
            d.TooltipRecommendation = d.HealthStatus == "Unhealthy"
                ? "Back up all important files immediately and replace this drive."
                : (d.HealthStatus == "Warning"
                    ? "Keep backups current and inspect the SMART attributes below."
                    : (srcs.Count == 0 && !AppInfo.IsAdmin
                        ? "Re-run as Administrator to read NVMe / ATA SMART health telemetry."
                        : "Drive looks healthy. Re-check periodically."));
            d.TooltipPaths = "Serial: " + OrDash(d.SerialNumber) + "   Firmware: " + OrDash(d.FirmwareVersion) +
                             (d.PowerOnHours.HasValue ? "   Power-On: " + d.PowerOnHoursText : "") +
                             (d.TotalHostWritesBytes.HasValue ? "   Writes: " + d.TotalHostWritesText : "");
        }

        static void AddReliabilityFallbackAttrs(PhysicalDiskInfo d)
        {
            var ci = CultureInfo.CurrentCulture;
            if (d.TemperatureC.HasValue)
            {
                d.Attributes.Add(new SmartAttribute
                {
                    IdHex = "TEMP", Name = "Temperature", Current = d.TemperatureC.Value, Worst = d.TemperatureC.Value, Threshold = 0,
                    RawValueText = d.TemperatureText, StatusText = d.TemperatureRiskText == "Safe" ? "OK" : (d.TemperatureRiskText == "Optional" ? "Warm" : "Hot"),
                    RiskText = d.TemperatureRiskText,
                    TooltipTitle = "Temperature (WMI Reliability)",
                    TooltipWhat = "Operating temperature reported via MSFT_StorageReliabilityCounter.",
                    TooltipImpact = "Sustained high temperatures accelerate SSD/HDD wear.",
                    TooltipRecommendation = "Keep adequate airflow across storage drives.",
                    TooltipPaths = d.TemperatureText
                });
            }
            if (d.HealthPercent.HasValue)
            {
                string risk = d.HealthPercent.Value <= 10 ? "RISKY" : (d.HealthPercent.Value <= 30 ? "Optional" : "Safe");
                d.Attributes.Add(new SmartAttribute
                {
                    IdHex = "WEAR", Name = "Health / Remaining Life", Current = d.HealthPercent.Value, Worst = d.HealthPercent.Value, Threshold = 0,
                    RawValueText = (100 - d.HealthPercent.Value) + " % used",
                    StatusText = risk == "Safe" ? "OK" : (risk == "Optional" ? "Aging" : "Critical"),
                    RiskText = risk,
                    TooltipTitle = "Wear / Remaining Life (WMI Reliability)",
                    TooltipWhat = "Estimated remaining drive endurance derived from MSFT_StorageReliabilityCounter.Wear.",
                    TooltipImpact = "Lower remaining life indicates approaching rated write endurance.",
                    TooltipRecommendation = "Maintain regular backups as wear approaches 100%.",
                    TooltipPaths = (100 - d.HealthPercent.Value) + " % worn"
                });
            }
            if (d.PowerOnHours.HasValue)
            {
                d.Attributes.Add(new SmartAttribute
                {
                    IdHex = "POH", Name = "Power-On Hours", Current = 100, Worst = 100, Threshold = 0,
                    RawValueText = d.PowerOnHoursText, StatusText = "Info", RiskText = "Info",
                    TooltipTitle = "Power-On Hours (WMI Reliability)",
                    TooltipWhat = "Cumulative hours powered on.", TooltipImpact = "Informational counter.",
                    TooltipRecommendation = "Track over time.", TooltipPaths = d.PowerOnHoursText
                });
            }
            if (d.ReadErrors.HasValue)
            {
                d.Attributes.Add(new SmartAttribute
                {
                    IdHex = "RERR", Name = "Read Errors Total", Current = d.ReadErrors.Value > 0 ? 0 : 100, Worst = 100, Threshold = 0,
                    RawValueText = d.ReadErrors.Value.ToString("N0", ci),
                    StatusText = d.ReadErrors.Value > 0 ? "Watch" : "OK",
                    RiskText = d.ReadErrors.Value > 0 ? "Optional" : "Safe",
                    TooltipTitle = "Read Errors Total (WMI Reliability)",
                    TooltipWhat = "Cumulative read errors reported by Windows storage stack.",
                    TooltipImpact = "Rising read errors can indicate failing media or cabling.",
                    TooltipRecommendation = "Back up data if increasing.", TooltipPaths = d.ReadErrors.Value.ToString("N0", ci)
                });
            }
            if (d.WriteErrors.HasValue)
            {
                d.Attributes.Add(new SmartAttribute
                {
                    IdHex = "WERR", Name = "Write Errors Total", Current = d.WriteErrors.Value > 0 ? 0 : 100, Worst = 100, Threshold = 0,
                    RawValueText = d.WriteErrors.Value.ToString("N0", ci),
                    StatusText = d.WriteErrors.Value > 0 ? "Watch" : "OK",
                    RiskText = d.WriteErrors.Value > 0 ? "Optional" : "Safe",
                    TooltipTitle = "Write Errors Total (WMI Reliability)",
                    TooltipWhat = "Cumulative write errors reported by Windows storage stack.",
                    TooltipImpact = "Rising write errors indicate controller, cable, or media instability.",
                    TooltipRecommendation = "Back up data if increasing.", TooltipPaths = d.WriteErrors.Value.ToString("N0", ci)
                });
            }
        }

        static void DescribeAtaAttribute(byte id, out string name, out string what, out string impact)
        {
            switch (id)
            {
                case 0x01:
                    name = "Raw Read Error Rate";
                    what = "Rate of hardware read errors reported while reading data from the drive surface or flash.";
                    impact = "Vendor-specific encoding; rising normalized drops can warn of surface or read-head trouble.";
                    return;
                case 0x05:
                    name = "Reallocated Sectors Count";
                    what = "Count of bad sectors remapped to spare reserve sectors.";
                    impact = "Shows physical media wear; rapidly increasing counts warn of impending failure.";
                    return;
                case 0x09:
                    name = "Power-On Hours";
                    what = "Total cumulative hours the drive has been powered on.";
                    impact = "Informational measure of age and duty cycle.";
                    return;
                case 0x0A:
                    name = "Spin Retry Count";
                    what = "Retries needed for an HDD spindle to reach full operating speed.";
                    impact = "Indicates mechanical motor/bearing wear or weak power supply.";
                    return;
                case 0x0C:
                    name = "Power Cycle Count";
                    what = "Number of full power on/off cycles.";
                    impact = "Informational lifetime usage metric.";
                    return;
                case 0xB1:
                    name = "Wear Range Delta";
                    what = "Difference in wear leveling cycles between the most- and least-worn NAND blocks.";
                    impact = "Indicates wear-leveling balance across SSD flash memory.";
                    return;
                case 0xB4:
                    name = "Unused Reserved Block Count";
                    what = "Number of spare reserve flash blocks remaining on the SSD.";
                    impact = "Running out of reserve blocks prevents remapping future worn cells.";
                    return;
                case 0xBB:
                    name = "Reported Uncorrectable Errors";
                    what = "Number of read errors that could not be recovered using hardware ECC.";
                    impact = "Strong indicator of media or controller defects; risk of data corruption.";
                    return;
                case 0xBC:
                    name = "Command Timeout";
                    what = "Count of aborted operations due to drive timeout.";
                    impact = "Often points to power, SATA cable, or controller stability issues.";
                    return;
                case 0xBE:
                    name = "Airflow Temperature";
                    what = "Internal airflow or enclosure temperature near the drive.";
                    impact = "Sustained excessive heat shortens drive lifespan.";
                    return;
                case 0xC2:
                    name = "Temperature";
                    what = "Current operating temperature reported by the drive sensor.";
                    impact = "Sustained heat above 55–70 °C accelerates wear or triggers throttling.";
                    return;
                case 0xC4:
                    name = "Reallocation Event Count";
                    what = "Count of sector remap operations (both successful and failed).";
                    impact = "Indicates ongoing media defects requiring spare sector substitution.";
                    return;
                case 0xC5:
                    name = "Current Pending Sector Count";
                    what = "Unstable sectors waiting to be remapped on the next write or read recovery.";
                    impact = "High risk of unreadable files and imminent drive failure.";
                    return;
                case 0xC6:
                    name = "Offline Uncorrectable Sector Count";
                    what = "Sectors that could not be corrected during offline diagnostics.";
                    impact = "Indicates permanent surface defects or degraded NAND blocks.";
                    return;
                case 0xC7:
                    name = "UltraDMA CRC Error Count";
                    what = "Interface data transmission errors detected via CRC checksums.";
                    impact = "Usually caused by a degraded or loose SATA cable rather than bad media.";
                    return;
                case 0xE7:
                    name = "SSD Life Left";
                    what = "Estimated remaining SSD flash endurance percentage (100 = new, 0 = worn out).";
                    impact = "Low values indicate the drive is nearing rated write endurance.";
                    return;
                case 0xE9:
                    name = "Media Wearout Indicator";
                    what = "Normalized SSD NAND endurance counter (typically drops from 100 toward 1).";
                    impact = "Reflects cumulative flash program/erase wear.";
                    return;
                case 0xF1:
                    name = "Total LBAs Written";
                    what = "Lifetime volume written to the drive (units vary by vendor, often 512 B or 32 MiB).";
                    impact = "Informational write-volume tracking.";
                    return;
                case 0xF2:
                    name = "Total LBAs Read";
                    what = "Lifetime volume read from the drive (units vary by vendor).";
                    impact = "Informational read-volume tracking.";
                    return;
                default:
                    name = "Attribute 0x" + id.ToString("X2");
                    what = "Vendor-specific SMART attribute reported by the drive firmware.";
                    impact = "Compare normalized Current against Threshold to spot degradation.";
                    return;
            }
        }

        static InternalDiskMeta GetOrCreateMeta(Dictionary<int, InternalDiskMeta> metas, int idx)
        {
            InternalDiskMeta m;
            if (!metas.TryGetValue(idx, out m))
            {
                m = new InternalDiskMeta { Info = new PhysicalDiskInfo { DeviceIndex = idx } };
                metas[idx] = m;
            }
            return m;
        }

        static string MapMediaType(int code)
        {
            switch (code)
            {
                case 3: return "HDD";
                case 4: return "SSD";
                case 5: return "SCM";
                default: return "Unspecified";
            }
        }

        static string MapBusType(int code)
        {
            switch (code)
            {
                case 1: return "SCSI";
                case 2: return "ATAPI";
                case 3: return "ATA";
                case 4: return "1394";
                case 5: return "SSA";
                case 6: return "Fibre Channel";
                case 7: return "USB";
                case 8: return "RAID";
                case 9: return "iSCSI";
                case 10: return "SAS";
                case 11: return "SATA";
                case 12: return "SD";
                case 13: return "MMC";
                case 15: return "Virtual";
                case 16: return "Storage Spaces";
                case 17: return "NVMe";
                case 18: return "SCM";
                case 19: return "UFS";
                default: return "Unknown";
            }
        }

        static string MapHealthStatus(int code)
        {
            switch (code)
            {
                case 0: return "Healthy";
                case 1: return "Warning";
                case 2: return "Unhealthy";
                default: return "Unknown";
            }
        }

        static ulong ReadUInt64LE(byte[] buf, int off)
        {
            return (ulong)buf[off]
                | ((ulong)buf[off + 1] << 8)
                | ((ulong)buf[off + 2] << 16)
                | ((ulong)buf[off + 3] << 24)
                | ((ulong)buf[off + 4] << 32)
                | ((ulong)buf[off + 5] << 40)
                | ((ulong)buf[off + 6] << 48)
                | ((ulong)buf[off + 7] << 56);
        }

        static ulong ReadUInt48LE(byte[] buf, int off)
        {
            return (ulong)buf[off]
                | ((ulong)buf[off + 1] << 8)
                | ((ulong)buf[off + 2] << 16)
                | ((ulong)buf[off + 3] << 24)
                | ((ulong)buf[off + 4] << 32)
                | ((ulong)buf[off + 5] << 40);
        }

        static long ClampToInt64(ulong v)
        {
            return v > (ulong)long.MaxValue ? long.MaxValue : (long)v;
        }

        static long DataUnitsToBytes(ulong units)
        {
            const ulong UnitBytes = 512000UL;
            if (units > ((ulong)long.MaxValue / UnitBytes)) return long.MaxValue;
            return (long)(units * UnitBytes);
        }

        static string SafeStr(object o) { return o == null ? "" : o.ToString().Trim(); }
        static string FirstNonEmpty(string a, string b) { return !string.IsNullOrWhiteSpace(a) ? a : (b ?? "").Trim(); }
        static string OrDash(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s; }
        static string Trunc(string s, int max) { s = s ?? ""; return s.Length <= max ? s : s.Substring(0, max - 1) + "…"; }

        static int? ToIntNullable(object o)
        {
            if (o == null) return null;
            try { return Convert.ToInt32(o, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        static long? ToLongNullable(object o)
        {
            if (o == null) return null;
            try { return Convert.ToInt64(o, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        static string ExtractQuotedValue(string wmiRef)
        {
            if (string.IsNullOrEmpty(wmiRef)) return "";
            int q1 = wmiRef.IndexOf('"');
            int q2 = wmiRef.LastIndexOf('"');
            if (q1 < 0 || q2 <= q1) return "";
            return wmiRef.Substring(q1 + 1, q2 - q1 - 1).Replace(@"\\", @"\");
        }

        static int ParsePhysicalDriveIndex(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return -1;
            var m = Regex.Match(deviceId, @"PHYSICALDRIVE(\d+)", RegexOptions.IgnoreCase);
            int idx;
            if (m.Success && int.TryParse(m.Groups[1].Value, out idx)) return idx;
            return -1;
        }

        static string NormalizePnp(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            int us = s.LastIndexOf('_');
            if (us > 0 && us >= s.Length - 3)
            {
                bool digits = true;
                for (int i = us + 1; i < s.Length; i++) { if (!char.IsDigit(s[i])) { digits = false; break; } }
                if (digits) s = s.Substring(0, us);
            }
            return s;
        }

        static string OnlyAlnum(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }
    }
}
