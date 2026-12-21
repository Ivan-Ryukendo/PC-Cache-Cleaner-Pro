using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class HibernationInfo
    {
        public bool Enabled { get; set; }
        public string HiberFileType { get; set; }
        public bool FastStartupEnabled { get; set; }
        public long HiberfilBytes { get; set; }
        public string HiberfilText { get; set; }
        public string StatusText { get; set; }

        public HibernationInfo()
        {
            HiberFileType = "Off";
            HiberfilText = "0 B";
            StatusText = "";
        }
    }

    public class ShadowCopyEntry
    {
        public string Id { get; set; }
        public DateTime Created { get; set; }
        public string CreatedText { get; set; }
        public string Volume { get; set; }

        public ShadowCopyEntry()
        {
            Id = "";
            CreatedText = "Unknown";
            Volume = "";
        }
    }

    public class ShadowStorageInfo
    {
        public long UsedBytes { get; set; }
        public long AllocatedBytes { get; set; }
        public long MaxBytes { get; set; }
        public string UsedText { get; set; }
        public string AllocatedText { get; set; }
        public string MaxText { get; set; }
        public string StatusText { get; set; }
        public List<ShadowCopyEntry> Shadows { get; set; }

        public ShadowStorageInfo()
        {
            UsedText = "0 B";
            AllocatedText = "0 B";
            MaxText = "Not configured";
            StatusText = "";
            Shadows = new List<ShadowCopyEntry>();
        }
    }

    public class CompactOsInfo
    {
        public bool IsCompact { get; set; }
        public string StatusText { get; set; }

        public CompactOsInfo()
        {
            StatusText = "";
        }
    }

    public class VhdxEntry : ObservableObject
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public long SizeBytes { get; set; }
        public string SizeText { get; set; }
        public string Kind { get; set; }
        public string RiskText { get; set; }

        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }

        public VhdxEntry()
        {
            Name = "";
            Path = "";
            SizeText = "0 B";
            Kind = "Virtual Disk";
            RiskText = "Optional";
            TooltipTitle = "";
            TooltipWhat = "";
            TooltipImpact = "";
            TooltipRecommendation = "";
            TooltipPaths = "";
        }
    }

    public class TrimStatusInfo
    {
        public bool NtfsTrimEnabled { get; set; }
        public string StatusText { get; set; }

        public TrimStatusInfo()
        {
            StatusText = "";
        }
    }

    /// <summary>
    /// Built-in Windows storage overhead management: Hibernation, VSS Shadow Copies,
    /// CompactOS / LZX folder compression, .vhdx compaction via diskpart, and SSD TRIM/Retrim.
    /// </summary>
    public static class SystemStorageManager
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSize(string lpFileName, out uint lpFileSizeHigh);

        const uint INVALID_FILE_SIZE = 0xFFFFFFFF;

        static readonly Regex SizeValRx = new Regex(
            @"(?<num>[\d][\d.,]*)\s*(?<unit>PB|TB|GB|MB|KB|BYTES?|B)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex UsedSpaceRx = new Regex(
            @"Used\s+Shadow\s+Copy\s+Storage\s+space\s*:\s*(?<val>[^\r\n(]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex AllocSpaceRx = new Regex(
            @"Allocated\s+Shadow\s+Copy\s+Storage\s+space\s*:\s*(?<val>[^\r\n(]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex MaxSpaceRx = new Regex(
            @"Maximum\s+Shadow\s+Copy\s+Storage\s+space\s*:\s*(?<val>[^\r\n(]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex ShadowIdRx = new Regex(
            @"Shadow\s+Copy\s+ID\s*:\s*(?<id>\{[0-9a-fA-F-]{36}\})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex CreationTimeRx = new Regex(
            @"creation\s+time\s*:\s*(?<dt>[^\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex OrigVolumeRx = new Regex(
            @"Original\s+Volume\s*:\s*(?:\((?<vol>[A-Za-z]:\\?)\)|(?<vol2>[A-Za-z]:\\?))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex GuidExactRx = new Regex(
            @"^\{[0-9a-fA-F-]{36}\}$",
            RegexOptions.Compiled);

        static readonly Regex NtfsTrimRx = new Regex(
            @"NTFS\s+DisableDeleteNotify\s*=\s*(?<val>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex GenericTrimRx = new Regex(
            @"DisableDeleteNotify\s*=\s*(?<val>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly HashSet<string> LzxBlockedSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "system32", "winsxs", "syswow64", "$recycle.bin", "system volume information",
            "boot", "efi", "recovery", "config.msi", "msocache"
        };

        // ------------------------------------------------------------------
        // 1. Hibernation (hiberfil.sys)
        // ------------------------------------------------------------------

        public static HibernationInfo GetHibernationInfo()
        {
            var info = new HibernationInfo();
            string sys = AppInfo.SystemDrive;
            string hiberPath = sys + @"\hiberfil.sys";

            long bytes = 0;
            try
            {
                var fi = new FileInfo(hiberPath);
                if (fi.Exists) bytes = fi.Length;
            }
            catch { }

            if (bytes <= 0)
            {
                try
                {
                    var li = Native.GetFileLinkInfo(hiberPath);
                    if (li.Valid && li.FileSize > 0) bytes = li.FileSize;
                }
                catch { }
            }

            info.HiberfilBytes = bytes;
            info.HiberfilText = bytes > 0 ? Fmt.Size(bytes) : "0 B (not present)";

            int? hiberEnabledReg = null;
            int? hiberTypeReg = null;
            int? hiberBootReg = null;

            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (var power = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power"))
                    {
                        if (power != null)
                        {
                            hiberEnabledReg = ReadDword(power.GetValue("HibernateEnabled"));
                            hiberTypeReg = ReadDword(power.GetValue("HiberFileType"));
                        }
                    }

                    using (var sessPower = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                    {
                        if (sessPower != null)
                        {
                            hiberBootReg = ReadDword(sessPower.GetValue("HiberbootEnabled"));
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("GetHibernationInfo registry", e);
            }

            info.FastStartupEnabled = hiberBootReg.HasValue && hiberBootReg.Value != 0;

            bool enabled = hiberEnabledReg.HasValue ? (hiberEnabledReg.Value != 0) : (bytes > 0);
            info.Enabled = enabled;

            if (!enabled)
            {
                info.HiberFileType = "Off";
                info.StatusText = bytes > 0
                    ? "Hibernation is disabled in registry, though hiberfil.sys (" + info.HiberfilText + ") still exists."
                    : "Hibernation is Off (hiberfil.sys removed). Fast Startup is inactive.";
            }
            else if (hiberTypeReg.HasValue && hiberTypeReg.Value == 1)
            {
                info.HiberFileType = "Reduced";
                info.StatusText = "Reduced mode (" + info.HiberfilText + ") — Fast Startup " +
                    (info.FastStartupEnabled ? "enabled" : "available") + "; full Hibernate disabled.";
            }
            else
            {
                info.HiberFileType = "Full";
                info.StatusText = "Full mode (" + info.HiberfilText + ") — supports Hibernate and Fast Startup (" +
                    (info.FastStartupEnabled ? "on" : "off") + ").";
            }

            return info;
        }

        public static bool SetHibernationMode(string mode, out string output)
        {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            if (m != "off" && m != "reduced" && m != "full")
            {
                output = "Invalid hibernation mode '" + mode + "'. Expected 'off', 'reduced', or 'full'.";
                return false;
            }

            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to modify hibernation settings.";
                return false;
            }

            Log.Write("SYSSTORAGE powercfg hibernation mode=" + m);

            if (m == "off")
            {
                int c;
                output = Proc.Run("powercfg.exe", "/h off", 30000, out c).Trim();
                if (string.IsNullOrEmpty(output))
                    output = c == 0 ? "Hibernation disabled (powercfg /h off)." : "powercfg exited with code " + c + ".";
                Log.Write("SYSSTORAGE powercfg /h off exit=" + c);
                return c == 0;
            }

            int cOn;
            string outOn = Proc.Run("powercfg.exe", "/h on", 30000, out cOn).Trim();
            if (cOn != 0)
            {
                output = "powercfg /h on failed (exit " + cOn + "): " + outOn;
                Log.Write("SYSSTORAGE " + output);
                return false;
            }

            string typeArg = m == "reduced" ? "/h /type reduced" : "/h /type full";
            int cType;
            string outType = Proc.Run("powercfg.exe", typeArg, 30000, out cType).Trim();
            var sb = new StringBuilder();
            if (outOn.Length > 0) sb.AppendLine(outOn);
            if (outType.Length > 0) sb.AppendLine(outType);
            output = sb.ToString().Trim();
            if (string.IsNullOrEmpty(output))
                output = cType == 0
                    ? "Hibernation set to " + (m == "reduced" ? "Reduced" : "Full") + " mode (powercfg " + typeArg + ")."
                    : "powercfg " + typeArg + " exited with code " + cType + ".";
            Log.Write("SYSSTORAGE powercfg " + typeArg + " exit=" + cType);
            return cType == 0;
        }

        // ------------------------------------------------------------------
        // 2. Shadow Copies (VSS / System Restore)
        // ------------------------------------------------------------------

        public static ShadowStorageInfo ParseVssShadowStorage(string output)
        {
            var info = new ShadowStorageInfo();
            string text = output ?? "";
            string lower = text.ToLowerInvariant();

            Match mUsed = UsedSpaceRx.Match(text);
            Match mAlloc = AllocSpaceRx.Match(text);
            Match mMax = MaxSpaceRx.Match(text);

            if (!mUsed.Success && !mAlloc.Success && !mMax.Success)
            {
                if (lower.Contains("permission") || lower.Contains("access is denied") || lower.Contains("elevated"))
                {
                    info.StatusText = "Administrator privileges are required to inspect shadow copy storage.";
                }
                else if (lower.Contains("no items found") || lower.Contains("no shadow copy"))
                {
                    info.StatusText = "No shadow copy storage configured for this drive.";
                }
                else if (string.IsNullOrWhiteSpace(text))
                {
                    info.StatusText = "No output from vssadmin.";
                }
                else
                {
                    info.StatusText = FirstLine(text);
                }
                return info;
            }

            if (mUsed.Success)
            {
                info.UsedBytes = Math.Max(0, ParseHumanSizeBytes(mUsed.Groups["val"].Value));
                info.UsedText = Fmt.Size(info.UsedBytes);
            }
            if (mAlloc.Success)
            {
                info.AllocatedBytes = Math.Max(0, ParseHumanSizeBytes(mAlloc.Groups["val"].Value));
                info.AllocatedText = Fmt.Size(info.AllocatedBytes);
            }
            if (mMax.Success)
            {
                long maxVal = ParseHumanSizeBytes(mMax.Groups["val"].Value);
                info.MaxBytes = maxVal;
                info.MaxText = maxVal < 0 ? "Unbounded" : Fmt.Size(maxVal);
            }

            info.StatusText = "Used: " + info.UsedText + " | Allocated: " + info.AllocatedText + " | Max: " + info.MaxText;
            return info;
        }

        static List<ShadowCopyEntry> ParseVssShadows(string output)
        {
            var list = new List<ShadowCopyEntry>();
            if (string.IsNullOrWhiteSpace(output)) return list;

            string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            ShadowCopyEntry current = null;
            DateTime pendingCreated = DateTime.MinValue;
            string pendingCreatedText = "Unknown";

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (line.IndexOf("Contents of shadow copy set ID", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (current != null && !string.IsNullOrEmpty(current.Id))
                    {
                        list.Add(current);
                        current = null;
                    }
                    pendingCreated = DateTime.MinValue;
                    pendingCreatedText = "Unknown";
                    continue;
                }

                Match mTime = CreationTimeRx.Match(line);
                if (mTime.Success)
                {
                    string rawDt = mTime.Groups["dt"].Value.Trim();
                    DateTime dt;
                    if (DateTime.TryParse(rawDt, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out dt) ||
                        DateTime.TryParse(rawDt, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt))
                    {
                        pendingCreated = dt;
                        pendingCreatedText = dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
                    }
                    else
                    {
                        pendingCreated = DateTime.MinValue;
                        pendingCreatedText = rawDt;
                    }
                    if (current != null && current.Created == DateTime.MinValue && pendingCreated != DateTime.MinValue)
                    {
                        current.Created = pendingCreated;
                        current.CreatedText = pendingCreatedText;
                    }
                    continue;
                }

                Match mId = ShadowIdRx.Match(line);
                if (mId.Success)
                {
                    if (current != null && !string.IsNullOrEmpty(current.Id))
                        list.Add(current);
                    current = new ShadowCopyEntry
                    {
                        Id = mId.Groups["id"].Value,
                        Created = pendingCreated,
                        CreatedText = pendingCreatedText
                    };
                    continue;
                }

                if (current != null)
                {
                    Match mVol = OrigVolumeRx.Match(line);
                    if (mVol.Success)
                    {
                        string v = mVol.Groups["vol"].Success ? mVol.Groups["vol"].Value : mVol.Groups["vol2"].Value;
                        current.Volume = v.ToUpperInvariant();
                    }
                }
            }

            if (current != null && !string.IsNullOrEmpty(current.Id))
                list.Add(current);

            return list.OrderByDescending(s => s.Created).ToList();
        }

        public static ShadowStorageInfo GetShadowInfo(string drive)
        {
            string d = NormalizeDrive(drive);
            if (d == null)
            {
                return new ShadowStorageInfo { StatusText = "Invalid drive letter." };
            }

            int codeStorage;
            string storageOut = Proc.Run("vssadmin.exe", "list shadowstorage /for=" + d, 30000, out codeStorage);
            var info = ParseVssShadowStorage(storageOut);

            int codeShadows;
            string shadowsOut = Proc.Run("vssadmin.exe", "list shadows /for=" + d, 30000, out codeShadows);
            if (codeShadows == 0 || shadowsOut.IndexOf("Shadow Copy ID", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Shadows = ParseVssShadows(shadowsOut);
            }
            else if (info.Shadows == null)
            {
                info.Shadows = new List<ShadowCopyEntry>();
            }

            if (info.Shadows.Count > 0)
            {
                info.StatusText = info.Shadows.Count + " shadow copy(s) found — " + info.StatusText;
            }
            return info;
        }

        public static bool ResizeShadowMax(string drive, int maxGb, out string output)
        {
            string d = NormalizeDrive(drive);
            if (d == null)
            {
                output = "Invalid drive letter: " + drive;
                return false;
            }

            if (maxGb < 2)
            {
                output = "Refused: shadow copy max size must be at least 2 GB (requested " + maxGb + " GB).";
                return false;
            }

            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to resize shadow copy storage.";
                return false;
            }

            string args = "resize shadowstorage /for=" + d + " /on=" + d + " /maxsize=" + maxGb + "GB";
            Log.Write("SYSSTORAGE vssadmin " + args);
            int code;
            output = Proc.Run("vssadmin.exe", args, 60000, out code).Trim();
            Log.Write("SYSSTORAGE vssadmin resize exit=" + code);
            return code == 0;
        }

        public static bool DeleteOldestShadowsKeepLatest(string drive, out int deleted, out string output)
        {
            deleted = 0;
            string d = NormalizeDrive(drive);
            if (d == null)
            {
                output = "Invalid drive letter: " + drive;
                return false;
            }

            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to delete shadow copies.";
                return false;
            }

            int codeList;
            string listOut = Proc.Run("vssadmin.exe", "list shadows /for=" + d, 30000, out codeList);
            var shadows = ParseVssShadows(listOut);
            if (shadows.Count < 2)
            {
                output = "At least 2 shadow copies are required before pruning (found " + shadows.Count + "). The latest shadow copy is always kept.";
                return false;
            }

            if (shadows.Any(s => s.Created == DateTime.MinValue))
            {
                output = "Refused: could not reliably parse creation timestamps for all shadow copies, so the newest copy cannot be guaranteed.";
                return false;
            }

            // Oldest first; strictly exclude the newest entry.
            var ascending = shadows.OrderBy(s => s.Created).ToList();
            ShadowCopyEntry keep = ascending[ascending.Count - 1];
            var toDelete = ascending.Take(ascending.Count - 1).ToList();

            var sb = new StringBuilder();
            sb.AppendLine("Keeping latest shadow copy: " + keep.Id + " (" + keep.CreatedText + ")");

            foreach (var s in toDelete)
            {
                if (string.Equals(s.Id, keep.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!GuidExactRx.IsMatch(s.Id ?? ""))
                {
                    sb.AppendLine("Skipped unexpected shadow ID: " + s.Id);
                    continue;
                }

                int codeDel;
                string delOut = Proc.Run("vssadmin.exe", "delete shadows /shadow=" + s.Id + " /quiet", 60000, out codeDel).Trim();
                if (codeDel == 0)
                {
                    deleted++;
                    sb.AppendLine("Deleted " + s.Id + " (" + s.CreatedText + ")");
                }
                else
                {
                    sb.AppendLine("Failed " + s.Id + " (exit " + codeDel + "): " + FirstLine(delOut));
                }
            }

            output = sb.ToString().Trim();
            Log.Write("SYSSTORAGE prune shadows drive=" + d + " deleted=" + deleted + " kept=" + keep.Id);
            return deleted > 0;
        }

        // ------------------------------------------------------------------
        // 3. CompactOS & LZX Folder Compression
        // ------------------------------------------------------------------

        public static CompactOsInfo ParseCompactOsQuery(string output)
        {
            string text = (output ?? "").Trim();
            string lower = text.ToLowerInvariant();

            if (lower.Contains("not in the compact state") || lower.Contains("is not compact"))
            {
                return new CompactOsInfo
                {
                    IsCompact = false,
                    StatusText = "Not compact (standard uncompressed Windows OS binaries)."
                };
            }

            if (lower.Contains("in the compact state") || lower.Contains("already compact"))
            {
                return new CompactOsInfo
                {
                    IsCompact = true,
                    StatusText = "CompactOS enabled (OS binaries are compressed to save disk space)."
                };
            }

            if (lower.Contains("access is denied") || lower.Contains("privilege"))
            {
                return new CompactOsInfo
                {
                    IsCompact = false,
                    StatusText = "Administrator privileges are required to query CompactOS state."
                };
            }

            return new CompactOsInfo
            {
                IsCompact = false,
                StatusText = text.Length == 0 ? "Unable to determine CompactOS state." : FirstLine(text)
            };
        }

        public static CompactOsInfo GetCompactOsInfo()
        {
            string outText = Proc.Run("compact.exe", "/CompactOS:query", 30000);
            return ParseCompactOsQuery(outText);
        }

        public static bool SetCompactOs(bool enable, out string output)
        {
            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to change CompactOS state.";
                return false;
            }

            string args = enable ? "/CompactOS:always" : "/CompactOS:never";
            Log.Write("SYSSTORAGE compact.exe " + args);
            int code;
            output = Proc.Run("compact.exe", args, 30 * 60 * 1000, out code).Trim();
            Log.Write("SYSSTORAGE compact.exe " + args + " exit=" + code);
            return code == 0;
        }

        public static bool CompressFolderLzx(string folderPath, CancellationToken ct, IProgress<string> prog, out long beforeBytes, out long afterBytes, out string err)
        {
            beforeBytes = 0;
            afterBytes = 0;
            err = "";

            if (string.IsNullOrWhiteSpace(folderPath))
            {
                err = "Folder path is empty.";
                return false;
            }

            string trimmed = folderPath.Trim();
            if (trimmed.StartsWith(@"\\") || trimmed.Length < 3 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            {
                err = "Only local drive folders are allowed for LZX compression.";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed).TrimEnd('\\');
            }
            catch (Exception e)
            {
                err = "Invalid folder path: " + e.Message;
                return false;
            }

            if (full.Length <= 3)
            {
                err = "Refused: cannot compress an entire drive root (" + full + ").";
                return false;
            }

            if (CleanGuard.IsExcluded(full))
            {
                err = "Refused: folder is excluded by Settings > Exclusions.";
                return false;
            }

            string[] segs = full.Substring(3).Split('\\');
            foreach (string seg in segs)
            {
                if (LzxBlockedSegs.Contains(seg))
                {
                    err = "Refused: protected Windows/system folder '" + seg + "'.";
                    return false;
                }
            }

            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir))
            {
                string wn = Path.GetFullPath(winDir).TrimEnd('\\');
                if (full.Equals(wn, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(wn + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    err = "Refused: cannot LZX-compress inside the Windows directory.";
                    return false;
                }
            }

            if (!Directory.Exists(full))
            {
                err = "Folder does not exist: " + full;
                return false;
            }

            try
            {
                if (CleanGuard.IsReparse(new DirectoryInfo(full)))
                {
                    err = "Refused: reparse point (junction/symlink) folders are not supported.";
                    return false;
                }
            }
            catch (Exception e)
            {
                err = "Could not inspect folder attributes: " + e.Message;
                return false;
            }

            if (prog != null) prog.Report("Measuring disk footprint before LZX compression...");
            beforeBytes = MeasureCompressedDirBytes(full, ct);

            if (prog != null) prog.Report("Compressing " + full + " with LZX...");
            Log.Write("SYSSTORAGE LZX compress start: " + full);

            int exitCode;
            string runOut = RunCancellable("compact.exe", "/c /s:\"" + full + "\" /exe:lzx", 45 * 60 * 1000, ct, prog, out exitCode);
            if (ct.IsCancellationRequested)
            {
                err = "Stopped by user.";
                return false;
            }

            if (prog != null) prog.Report("Measuring disk footprint after LZX compression...");
            afterBytes = MeasureCompressedDirBytes(full, ct);

            Log.Write("SYSSTORAGE LZX compress exit=" + exitCode + " before=" + beforeBytes + " after=" + afterBytes);
            if (exitCode != 0)
            {
                err = string.IsNullOrWhiteSpace(runOut)
                    ? "compact.exe exited with code " + exitCode + "."
                    : LastLines(runOut, 6);
                return false;
            }

            return true;
        }

        // ------------------------------------------------------------------
        // 4. Virtual Disk (.vhdx) Discovery & Compaction
        // ------------------------------------------------------------------

        public static List<VhdxEntry> FindVirtualDisks(IEnumerable<string> drives)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<VhdxEntry>();
            var roots = new List<KeyValuePair<string, int>>();

            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
            string user = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
            string progData = Environment.GetEnvironmentVariable("ProgramData") ?? "";
            string pub = Environment.GetEnvironmentVariable("PUBLIC") ?? "";

            Action<string, int> addRoot = (path, depth) =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    if (Directory.Exists(path))
                        roots.Add(new KeyValuePair<string, int>(path, depth));
                }
                catch { }
            };

            if (local.Length > 0)
            {
                addRoot(Path.Combine(local, "wsl"), 3);
                addRoot(Path.Combine(local, @"Docker\wsl"), 3);
                addRoot(Path.Combine(local, "Docker"), 2);
                string pkgs = Path.Combine(local, "Packages");
                if (Directory.Exists(pkgs))
                {
                    try
                    {
                        foreach (var pkg in new DirectoryInfo(pkgs).EnumerateDirectories())
                        {
                            if (CleanGuard.IsReparse(pkg)) continue;
                            string ls = Path.Combine(pkg.FullName, "LocalState");
                            if (Directory.Exists(ls)) addRoot(ls, 2);
                            string lc = Path.Combine(pkg.FullName, @"LocalCache\Local");
                            if (Directory.Exists(lc)) addRoot(lc, 2);
                        }
                    }
                    catch { }
                }
            }

            if (user.Length > 0)
            {
                addRoot(Path.Combine(user, ".docker"), 2);
                addRoot(Path.Combine(user, "Virtual Machines"), 3);
                addRoot(Path.Combine(user, "Hyper-V"), 3);
            }

            if (progData.Length > 0)
                addRoot(Path.Combine(progData, @"Microsoft\Windows\Virtual Hard Disks"), 3);

            if (pub.Length > 0)
                addRoot(Path.Combine(pub, @"Documents\Hyper-V\Virtual Hard Disks"), 3);

            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var virt = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization"))
                {
                    if (virt != null)
                    {
                        string defPath = virt.GetValue("DefaultVirtualHardDiskPath") as string;
                        addRoot(defPath, 3);
                    }
                }
            }
            catch { }

            var resolvedDrives = Drives.Resolve(drives, drives == null);
            string[] commonNames = { "WSL", "WSL2", "Docker", "DockerData", "Hyper-V", "VMs", "Virtual Hard Disks", "Virtual Machines" };
            foreach (string drv in resolvedDrives)
            {
                string root = drv + "\\";
                // Direct root-level .vhdx only (depth 0)
                ScanVhdxBounded(root, 0, seen, results);
                foreach (string name in commonNames)
                {
                    addRoot(Path.Combine(root, name), 3);
                }
            }

            foreach (var r in roots)
            {
                ScanVhdxBounded(r.Key, r.Value, seen, results);
            }

            return results.OrderByDescending(v => v.SizeBytes).ToList();
        }

        static void ScanVhdxBounded(string rootDir, int maxDepth, HashSet<string> seen, List<VhdxEntry> results)
        {
            var stack = new Stack<KeyValuePair<string, int>>();
            stack.Push(new KeyValuePair<string, int>(rootDir, 0));
            int visitedDirs = 0;
            const int MaxDirsPerRoot = 400;

            while (stack.Count > 0 && visitedDirs < MaxDirsPerRoot)
            {
                var cur = stack.Pop();
                visitedDirs++;

                DirectoryInfo di;
                try
                {
                    di = new DirectoryInfo(cur.Key);
                    if (!di.Exists || CleanGuard.IsReparse(di)) continue;
                }
                catch { continue; }

                try
                {
                    foreach (var fi in di.EnumerateFiles("*.vhdx"))
                    {
                        try
                        {
                            if (CleanGuard.IsReparse(fi)) continue;
                            string full = Path.GetFullPath(fi.FullName);
                            if (!seen.Add(full)) continue;
                            results.Add(BuildVhdxEntry(fi, full));
                        }
                        catch { }
                    }
                }
                catch { }

                if (cur.Value >= maxDepth) continue;

                try
                {
                    foreach (var sub in di.EnumerateDirectories())
                    {
                        try
                        {
                            if (CleanGuard.IsReparse(sub)) continue;
                            string name = sub.Name;
                            if (name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                                continue;
                            stack.Push(new KeyValuePair<string, int>(sub.FullName, cur.Value + 1));
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        static VhdxEntry BuildVhdxEntry(FileInfo fi, string fullPath)
        {
            string kind = ClassifyVhdx(fullPath);
            long sz = 0;
            try { sz = fi.Length; } catch { }
            string sizeText = Fmt.Size(sz);
            string shutHint;
            if (kind == "WSL2") shutHint = "Run 'wsl --shutdown' before compacting.";
            else if (kind == "Docker") shutHint = "Quit Docker Desktop and run 'wsl --shutdown' before compacting.";
            else if (kind == "WSA") shutHint = "Shut down Windows Subsystem for Android before compacting.";
            else shutHint = "Power off the owning virtual machine before compacting.";

            return new VhdxEntry
            {
                Name = fi.Name,
                Path = fullPath,
                SizeBytes = sz,
                SizeText = sizeText,
                Kind = kind,
                RiskText = "Optional",
                TooltipTitle = fi.Name + " (" + kind + ")",
                TooltipWhat = "Dynamically expanding virtual hard disk (" + sizeText + ") that does not automatically shrink when files inside it are deleted.",
                TooltipImpact = "diskpart attaches the disk read-only and compacts zeroed free blocks without deleting files inside the virtual disk. Fails safely if the disk is currently mounted or in use.",
                TooltipRecommendation = shutHint + " Administrator privileges required.",
                TooltipPaths = fullPath
            };
        }

        static string ClassifyVhdx(string fullPath)
        {
            string lower = (fullPath ?? "").ToLowerInvariant();
            if (lower.Contains("docker")) return "Docker";
            if (lower.Contains("windowssubsystemforandroid") || lower.Contains(@"\wsa\")) return "WSA";
            if (lower.Contains(@"\wsl\") || lower.Contains(@"\wsl2\") || lower.EndsWith(@"\ext4.vhdx")) return "WSL2";
            if (lower.Contains("hyper-v") || lower.Contains("virtual hard disks") || lower.Contains("virtual machines")) return "Hyper-V";
            return "Virtual Disk";
        }

        public static bool CompactVhdx(string vhdxPath, out long beforeBytes, out long afterBytes, out string output)
        {
            beforeBytes = 0;
            afterBytes = 0;
            output = "";

            if (string.IsNullOrWhiteSpace(vhdxPath))
            {
                output = "Virtual disk path is empty.";
                return false;
            }

            string trimmed = vhdxPath.Trim();
            if (trimmed.Contains("\"") || trimmed.Contains("\r") || trimmed.Contains("\n"))
            {
                output = "Refused: virtual disk path contains unsupported characters.";
                return false;
            }

            if (trimmed.StartsWith(@"\\") || trimmed.Length < 4 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            {
                output = "Refused: only local .vhdx file paths are supported.";
                return false;
            }

            string full;
            try { full = Path.GetFullPath(trimmed); }
            catch (Exception e) { output = "Invalid path: " + e.Message; return false; }

            if (!full.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase))
            {
                output = "Refused: only .vhdx virtual disk files are supported.";
                return false;
            }

            if (CleanGuard.IsExcluded(full))
            {
                output = "Refused: path is excluded by Settings > Exclusions.";
                return false;
            }

            if (!File.Exists(full))
            {
                output = "File not found: " + full;
                return false;
            }

            try
            {
                var fi = new FileInfo(full);
                if (CleanGuard.IsReparse(fi))
                {
                    output = "Refused: reparse point virtual disks are not supported.";
                    return false;
                }
                beforeBytes = fi.Length;
            }
            catch (Exception e)
            {
                output = "Could not read file size: " + e.Message;
                return false;
            }

            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to run diskpart compaction.";
                return false;
            }

            string scriptPath = Path.Combine(Path.GetTempPath(), "cleanpc-compact-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var script = new StringBuilder();
                script.AppendLine("select vdisk file=\"" + full + "\"");
                script.AppendLine("attach vdisk readonly");
                script.AppendLine("compact vdisk");
                script.AppendLine("detach vdisk");
                script.AppendLine("exit");
                File.WriteAllText(scriptPath, script.ToString(), new UTF8Encoding(false));

                Log.Write("SYSSTORAGE diskpart compact start: " + full);
                int code;
                output = Proc.Run("diskpart.exe", "/s \"" + scriptPath + "\"", 30 * 60 * 1000, out code).Trim();
                Log.Write("SYSSTORAGE diskpart compact exit=" + code);

                try { afterBytes = new FileInfo(full).Length; }
                catch { afterBytes = beforeBytes; }

                string lower = (output ?? "").ToLowerInvariant();
                bool textError = lower.Contains("encountered an error") ||
                                 lower.Contains("virtual disk service error") ||
                                 lower.Contains("failed to");
                return code == 0 && !textError;
            }
            catch (Exception e)
            {
                output = "diskpart failed: " + e.Message;
                afterBytes = beforeBytes;
                Log.Error("CompactVhdx", e);
                return false;
            }
            finally
            {
                try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
            }
        }

        // ------------------------------------------------------------------
        // 5. SSD TRIM Status & Retrim
        // ------------------------------------------------------------------

        public static TrimStatusInfo ParseDisableDeleteNotify(string output)
        {
            string text = (output ?? "").Trim();
            Match m = NtfsTrimRx.Match(text);
            if (!m.Success) m = GenericTrimRx.Match(text);

            if (!m.Success)
            {
                return new TrimStatusInfo
                {
                    NtfsTrimEnabled = false,
                    StatusText = text.Length == 0 ? "Unable to query TRIM status." : FirstLine(text)
                };
            }

            string val = m.Groups["val"].Value;
            bool enabled = val == "0";
            return new TrimStatusInfo
            {
                NtfsTrimEnabled = enabled,
                StatusText = enabled
                    ? "TRIM enabled (NTFS DisableDeleteNotify = 0)."
                    : "TRIM disabled (NTFS DisableDeleteNotify = " + val + ")."
            };
        }

        public static TrimStatusInfo GetTrimStatus()
        {
            string outText = Proc.Run("fsutil.exe", "behavior query DisableDeleteNotify", 20000);
            return ParseDisableDeleteNotify(outText);
        }

        public static bool RunSsdRetrim(string driveLetter, out string output)
        {
            string d = NormalizeDrive(driveLetter);
            if (d == null)
            {
                output = "Invalid drive letter: " + driveLetter;
                return false;
            }

            if (!AppInfo.IsAdmin)
            {
                output = "Administrator privileges are required to run SSD Retrim.";
                return false;
            }

            PhysicalDiskInfo matched = FindDiskForDrive(d);
            if (matched == null)
            {
                output = "Refused: could not map " + d + " to a physical disk via MSFT_PhysicalDisk / DiskHealthScanner.";
                return false;
            }

            if (string.Equals(matched.MediaType, "HDD", StringComparison.OrdinalIgnoreCase))
            {
                output = "Refused: " + d + " is reported as a rotational HDD (" + matched.Model + "). TRIM is only supported on SSD/NVMe drives.";
                return false;
            }

            bool isSsdOrNvme =
                string.Equals(matched.MediaType, "SSD", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matched.MediaType, "SCM", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matched.BusType, "NVMe", StringComparison.OrdinalIgnoreCase);

            if (!isSsdOrNvme)
            {
                output = "Refused: " + d + " (" + matched.Model + ") could not be verified as SSD/NVMe (reported: " + matched.MediaBusText + ").";
                return false;
            }

            Log.Write("SYSSTORAGE defrag /L drive=" + d + " model=" + matched.Model);
            int code;
            output = Proc.Run("defrag.exe", d + " /L", 10 * 60 * 1000, out code).Trim();
            Log.Write("SYSSTORAGE defrag /L exit=" + code);
            return code == 0;
        }

        static PhysicalDiskInfo FindDiskForDrive(string driveColon)
        {
            try
            {
                var disks = DiskHealthScanner.ScanAll(CancellationToken.None);
                foreach (var disk in disks)
                {
                    if (string.IsNullOrWhiteSpace(disk.DriveLetters)) continue;
                    string[] parts = disk.DriveLetters.Split(',');
                    foreach (string p in parts)
                    {
                        string norm = NormalizeDrive(p);
                        if (string.Equals(norm, driveColon, StringComparison.OrdinalIgnoreCase))
                            return disk;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("FindDiskForDrive", e);
            }
            return null;
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        static int? ReadDword(object val)
        {
            if (val == null) return null;
            try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        static string NormalizeDrive(string drive)
        {
            if (string.IsNullOrWhiteSpace(drive)) return null;
            string t = drive.Trim();
            if (!char.IsLetter(t[0])) return null;
            return char.ToUpperInvariant(t[0]) + ":";
        }

        static long ParseHumanSizeBytes(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string s = raw.Trim();
            if (s.IndexOf("UNBOUNDED", StringComparison.OrdinalIgnoreCase) >= 0) return -1;

            Match m = SizeValRx.Match(s);
            if (!m.Success) return 0;

            string numStr = m.Groups["num"].Value.Trim();
            string unit = m.Groups["unit"].Value.ToUpperInvariant();

            double val;
            if (!TryParseFlexibleDouble(numStr, unit, out val) || val < 0) return 0;

            double mult = 1.0;
            if (unit == "KB") mult = 1024.0;
            else if (unit == "MB") mult = 1024.0 * 1024.0;
            else if (unit == "GB") mult = 1024.0 * 1024.0 * 1024.0;
            else if (unit == "TB") mult = 1024.0 * 1024.0 * 1024.0 * 1024.0;
            else if (unit == "PB") mult = 1024.0 * 1024.0 * 1024.0 * 1024.0 * 1024.0;

            double bytes = val * mult;
            if (bytes >= long.MaxValue) return long.MaxValue;
            return (long)Math.Round(bytes);
        }

        static bool TryParseFlexibleDouble(string numStr, string unit, out double value)
        {
            value = 0;
            string n = numStr;
            int lastDot = n.LastIndexOf('.');
            int lastComma = n.LastIndexOf(',');

            if (lastDot >= 0 && lastComma >= 0)
            {
                if (lastComma > lastDot)
                    n = n.Replace(".", "").Replace(',', '.');
                else
                    n = n.Replace(",", "");
            }
            else if (lastComma >= 0)
            {
                int after = n.Length - lastComma - 1;
                bool isBytesUnit = unit == "B" || unit == "BYTE" || unit == "BYTES";
                if (isBytesUnit || (after == 3 && n.IndexOf(',') == lastComma && n.Substring(0, lastComma).Length <= 3))
                    n = n.Replace(",", "");
                else
                    n = n.Replace(',', '.');
            }

            return double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        static long MeasureCompressedDirBytes(string rootDir, CancellationToken ct)
        {
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(rootDir);

            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) break;
                string cur = stack.Pop();
                DirectoryInfo di;
                try
                {
                    di = new DirectoryInfo(cur);
                    if (!di.Exists || CleanGuard.IsReparse(di)) continue;
                }
                catch { continue; }

                try
                {
                    foreach (var fi in di.EnumerateFiles())
                    {
                        if (ct.IsCancellationRequested) break;
                        try
                        {
                            if (CleanGuard.IsReparse(fi)) continue;
                            total += GetCompressedBytes(fi);
                        }
                        catch { }
                    }
                }
                catch { }

                try
                {
                    foreach (var sub in di.EnumerateDirectories())
                    {
                        try
                        {
                            if (!CleanGuard.IsReparse(sub))
                                stack.Push(sub.FullName);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return total;
        }

        static long GetCompressedBytes(FileInfo fi)
        {
            try
            {
                uint high;
                uint low = GetCompressedFileSize(Native.ToLongPath(fi.FullName), out high);
                if (low == INVALID_FILE_SIZE && Marshal.GetLastWin32Error() != 0)
                    return fi.Length;
                return ((long)high << 32) | low;
            }
            catch
            {
                try { return fi.Length; } catch { return 0; }
            }
        }

        static string RunCancellable(string file, string args, int timeoutMs, CancellationToken ct, IProgress<string> prog, out int exitCode)
        {
            exitCode = -1;
            var sb = new StringBuilder();
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,
                    StandardErrorEncoding = Encoding.Default
                };
                using (var p = Process.Start(psi))
                {
                    int lines = 0;
                    p.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null) return;
                        lock (sb) sb.AppendLine(e.Data);
                        if (prog != null && (lines++ % 25 == 0) && !string.IsNullOrWhiteSpace(e.Data))
                            prog.Report(e.Data.Trim());
                    };
                    p.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data != null) lock (sb) sb.AppendLine(e.Data);
                    };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    int waited = 0;
                    while (!p.WaitForExit(200))
                    {
                        waited += 200;
                        if (ct.IsCancellationRequested)
                        {
                            try { p.Kill(); } catch { }
                            return "[cancelled]";
                        }
                        if (waited >= timeoutMs)
                        {
                            try { p.Kill(); } catch { }
                            lock (sb) return sb + "\r\n[timed out]";
                        }
                    }
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    lock (sb) return sb.ToString();
                }
            }
            catch (Exception e)
            {
                return "[failed to start " + file + ": " + e.Message + "]";
            }
        }

        static string FirstLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string[] lines = s.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            return lines.Length > 0 ? lines[0].Trim() : s.Trim();
        }

        static string LastLines(string s, int count)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string[] lines = s.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length <= count) return string.Join(Environment.NewLine, lines);
            return string.Join(Environment.NewLine, lines.Skip(lines.Length - count).ToArray());
        }
    }
}
