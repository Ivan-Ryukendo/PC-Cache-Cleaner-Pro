using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    /// <summary>Single file, folder, or registry entry recorded by <see cref="InstallMonitorSession"/>.</summary>
    public class InstallTraceItem : ObservableObject
    {
        bool _isChecked;
        /// <summary>Starts false so the user explicitly reviews every item before uninstalling.</summary>
        public bool IsChecked
        {
            get { return _isChecked; }
            set { Set(ref _isChecked, value); }
        }

        /// <summary>"File", "Folder", or "Registry".</summary>
        public string Kind { get; set; } = "File";

        /// <summary>"Added" or "Modified".</summary>
        public string Action { get; set; } = "Added";

        public string Path { get; set; } = "";
        public long SizeBytes { get; set; }

        [ScriptIgnore]
        public string SizeText
        {
            get
            {
                if (string.Equals(Kind, "Registry", StringComparison.OrdinalIgnoreCase)) return "-";
                if (string.Equals(Kind, "Folder", StringComparison.OrdinalIgnoreCase))
                    return SizeBytes > 0 ? Fmt.Size(SizeBytes) : "Folder";
                return Fmt.Size(SizeBytes);
            }
        }

        [ScriptIgnore]
        public string RiskText { get { return "Review"; } }

        [ScriptIgnore]
        public string TooltipTitle
        {
            get
            {
                string leaf = Path ?? "";
                try
                {
                    int idx = leaf.LastIndexOf('\\');
                    if (idx >= 0 && idx + 1 < leaf.Length) leaf = leaf.Substring(idx + 1);
                }
                catch { }
                return (Kind ?? "Item") + " (" + (Action ?? "Changed") + "): " + leaf;
            }
        }

        [ScriptIgnore]
        public string TooltipWhat
        {
            get
            {
                string k = (Kind ?? "item").ToLowerInvariant();
                string a = string.Equals(Action, "Modified", StringComparison.OrdinalIgnoreCase) ? "modified" : "added";
                return "Detected as " + a + " during the monitored install session (" + k + "). Noise paths and background OS churn are filtered out.";
            }
        }

        [ScriptIgnore]
        public string TooltipImpact
        {
            get
            {
                if (string.Equals(Kind, "Registry", StringComparison.OrdinalIgnoreCase))
                    return "A .reg backup is created automatically via Backup Center before any registry key is deleted. If the backup fails, registry deletions are aborted. Deleting a shared key may affect other programs.";
                return "Sent to the Windows Recycle Bin (never permanently deleted directly). Deleting a shared runtime file or dependency may break other installed apps.";
            }
        }

        [ScriptIgnore]
        public string TooltipRecommendation
        {
            get
            {
                if (string.Equals(Action, "Modified", StringComparison.OrdinalIgnoreCase))
                    return "Review carefully — modified items may already have existed before the installer ran.";
                return "Tick only items that clearly belong to the tracked application.";
            }
        }

        [ScriptIgnore]
        public string TooltipPaths { get { return Path ?? ""; } }
    }

    /// <summary>Persisted result of one user-mode install monitoring session.</summary>
    public class InstallTrace
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 12);
        public string Name { get; set; } = "";
        public string InstallerPath { get; set; } = "";
        public string StartedUtc { get; set; } = "";
        public string StoppedUtc { get; set; } = "";

        /// <summary>"USN Journal" or "Snapshot Fallback".</summary>
        public string Mode { get; set; } = InstallMonitor.ModeSnapshotFallback;

        public List<InstallTraceItem> FileItems { get; set; } = new List<InstallTraceItem>();
        public List<InstallTraceItem> RegistryItems { get; set; } = new List<InstallTraceItem>();

        [ScriptIgnore]
        public string TraceFilePath { get; set; } = "";

        [ScriptIgnore]
        public int FileCount { get { return FileItems != null ? FileItems.Count : 0; } }

        [ScriptIgnore]
        public int RegistryCount { get { return RegistryItems != null ? RegistryItems.Count : 0; } }

        [ScriptIgnore]
        public int TotalItems { get { return FileCount + RegistryCount; } }

        [ScriptIgnore]
        public string DisplayDate
        {
            get
            {
                DateTime dt;
                string raw = !string.IsNullOrEmpty(StoppedUtc) ? StoppedUtc : StartedUtc;
                if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out dt))
                {
                    return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
                return raw ?? "";
            }
        }

        [ScriptIgnore]
        public string SummaryText
        {
            get { return TotalItems + " items (" + FileCount + " files/folders, " + RegistryCount + " registry)"; }
        }
    }

    /// <summary>
    /// Pure user-mode install monitor (zero kernel drivers):
    /// uses NTFS USN Change Journal when elevated and available, otherwise a fast metadata snapshot diff.
    /// </summary>
    public static class InstallMonitor
    {
        public const string ModeUsnJournal = "USN Journal";
        public const string ModeSnapshotFallback = "Snapshot Fallback";

        public static string LogsDir { get { return Path.Combine(AppInfo.DataDir, "install-logs"); } }

        static readonly string[] NoisePathMarkers = new[]
        {
            @"\winsxs\",
            @"\softwaredistribution\",
            @"\prefetch\",
            @"\windows\logs\",
            @"\windows\temp\",
            @"\windows\system32\winevt\",
            @"\windows\system32\wbem\",
            @"\windows\system32\config\",
            @"windows defender",
            @"microsoft\windows defender",
            @"programdata\microsoft\search",
            @"chrome\user data",
            @"brave\user data",
            @"edge\user data",
            @"vivaldi\user data",
            @"firefox\profiles",
            @"opera software",
            @"\appdata\local\temp\",
            @"\$recycle.bin\",
            @"\system volume information\",
            @"cleanpc-pro-data",
            @"cleanpc-pro",
            @".t3\logs\"
        };

        static readonly string[] NoiseRegMarkers = new[]
        {
            @"\windows defender",
            @"\microsoft\windows defender",
            @"\microsoft\systemcertificates\",
            @"\microsoft\cryptography\",
            @"\cryptography\",
            @"\microsoft\windows search\",
            @"\microsoft\search\",
            @"\mru\",
            @"mostrecentlyused",
            @"opensavepidlmru",
            @"lastvisitedpidlmru",
            @"runmru",
            @"\recentdocs\",
            @"\typedpaths\",
            @"\typedurls\",
            @"\shell\bags\",
            @"\shell\bagmru\",
            @"\muicache\",
            @"\userassist\",
            @"\cleanpc-pro",
            @"\cleanpc.pro",
            @"\currentversion\explorer\featureusage\",
            @"\currentversion\cloudstore\",
            @"\currentversion\appcompatflags\compatibility assistant\store\",
            @"\currentversion\search\",
            @"\microsoft\inputpersonalization\"
        };

        static readonly string[] TempPrefixes = BuildTempPrefixes();

        static string[] BuildTempPrefixes()
        {
            var list = new List<string>();
            AddTempPrefix(list, SafeGetTempPath());
            AddTempPrefix(list, Environment.GetEnvironmentVariable("TEMP"));
            AddTempPrefix(list, Environment.GetEnvironmentVariable("TMP"));
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static string SafeGetTempPath()
        {
            try { return Path.GetTempPath(); } catch { return null; }
        }

        static void AddTempPrefix(List<string> list, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string p = raw.Replace('/', '\\').TrimEnd('\\') + "\\";
            if (p.Length > 4) list.Add(p);
        }

        static string NormalizePath(string path)
        {
            string p = path.Replace('/', '\\').Trim();
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
            return p;
        }

        /// <summary>Returns true for noisy OS, browser, temp, recycle, or CleanPC-Pro paths that should never pollute traces.</summary>
        public static bool IsNoisePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string p = NormalizePath(path);
            string padded = p.EndsWith("\\", StringComparison.Ordinal) ? p : (p + "\\");

            for (int i = 0; i < TempPrefixes.Length; i++)
            {
                if (padded.StartsWith(TempPrefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
            }

            for (int i = 0; i < NoisePathMarkers.Length; i++)
            {
                if (padded.IndexOf(NoisePathMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>Returns true for noisy Windows Defender, Crypto, Search, MRU, Bags, MuiCache, UserAssist, or CleanPC-Pro keys.</summary>
        public static bool IsNoiseRegKey(string regPath)
        {
            if (string.IsNullOrWhiteSpace(regPath)) return true;
            string p = regPath.Replace('/', '\\').Trim();
            string padded = p.EndsWith("\\", StringComparison.Ordinal) ? p : (p + "\\");

            for (int i = 0; i < NoiseRegMarkers.Length; i++)
            {
                if (padded.IndexOf(NoiseRegMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Returns a sorted list of paths that were added in <paramref name="after"/> or whose token (size/timestamp) changed
        /// relative to <paramref name="before"/>, filtered through <see cref="IsNoisePath"/>.
        /// </summary>
        public static List<string> DiffDirectorySnapshots(IDictionary<string, long> before, IDictionary<string, long> after)
        {
            var result = new List<string>();
            if (after == null || after.Count == 0) return result;

            IDictionary<string, long> lookup = before;
            if (lookup != null)
            {
                var asDict = lookup as Dictionary<string, long>;
                if (asDict == null || asDict.Comparer != StringComparer.OrdinalIgnoreCase)
                {
                    var ci = new Dictionary<string, long>(lookup.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in lookup)
                    {
                        if (!string.IsNullOrEmpty(kv.Key)) ci[kv.Key] = kv.Value;
                    }
                    lookup = ci;
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in after)
            {
                string path = kv.Key;
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (IsNoisePath(path)) continue;
                if (!seen.Add(path)) continue;

                long oldVal;
                if (lookup == null || !lookup.TryGetValue(path, out oldVal) || oldVal != kv.Value)
                    result.Add(path);
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>Probes whether the NTFS USN Change Journal is readable right now on the system drive.</summary>
        public static string DetectAvailableMode()
        {
            ulong journalId;
            long nextUsn, firstUsn;
            return TryQueryUsnJournal(AppInfo.SystemDrive, out journalId, out firstUsn, out nextUsn)
                ? ModeUsnJournal
                : ModeSnapshotFallback;
        }

        public static List<InstallTrace> LoadTraces()
        {
            var list = new List<InstallTrace>();
            try
            {
                if (!Directory.Exists(LogsDir)) return list;
                var files = Directory.GetFiles(LogsDir, "*.json");
                foreach (var f in files)
                {
                    try
                    {
                        var trace = Json.From<InstallTrace>(File.ReadAllText(f, Encoding.UTF8));
                        if (trace == null) continue;
                        if (trace.FileItems == null) trace.FileItems = new List<InstallTraceItem>();
                        if (trace.RegistryItems == null) trace.RegistryItems = new List<InstallTraceItem>();
                        trace.TraceFilePath = f;
                        list.Add(trace);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("load install trace " + f, ex);
                    }
                }
                list.Sort((a, b) => string.Compare(
                    !string.IsNullOrEmpty(b.StoppedUtc) ? b.StoppedUtc : b.StartedUtc,
                    !string.IsNullOrEmpty(a.StoppedUtc) ? a.StoppedUtc : a.StartedUtc,
                    StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                Log.Error("load install traces", ex);
            }
            return list;
        }

        public static bool SaveTrace(InstallTrace trace)
        {
            if (trace == null) return false;
            try
            {
                Directory.CreateDirectory(LogsDir);
                if (string.IsNullOrEmpty(trace.TraceFilePath))
                {
                    DateTime stamp = DateTime.UtcNow;
                    DateTime parsed;
                    if (DateTime.TryParse(trace.StoppedUtc, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out parsed))
                    {
                        stamp = parsed.ToUniversalTime();
                    }
                    string safeName = SanitizeFileName(trace.Name);
                    string baseName = safeName + "-" + stamp.ToString("yyyyMMdd-HHmmss");
                    string candidate = Path.Combine(LogsDir, baseName + ".json");
                    int suffix = 1;
                    while (File.Exists(candidate))
                    {
                        candidate = Path.Combine(LogsDir, baseName + "-" + suffix + ".json");
                        suffix++;
                    }
                    trace.TraceFilePath = candidate;
                }
                return Json.Save(trace.TraceFilePath, trace);
            }
            catch (Exception ex)
            {
                Log.Error("save install trace", ex);
                return false;
            }
        }

        public static bool DeleteTraceFile(InstallTrace trace)
        {
            if (trace == null || string.IsNullOrEmpty(trace.TraceFilePath)) return false;
            try
            {
                string fullLogs = Path.GetFullPath(LogsDir).TrimEnd('\\') + "\\";
                string fullFile = Path.GetFullPath(trace.TraceFilePath);
                if (!fullFile.StartsWith(fullLogs, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Write("InstallMonitor refused to delete trace outside logs dir: " + fullFile);
                    return false;
                }
                if (File.Exists(fullFile))
                {
                    File.Delete(fullFile);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("delete install trace " + trace.TraceFilePath, ex);
                return false;
            }
        }

        /// <summary>
        /// Safely uninstalls user-selected trace items:
        /// files and folders are sent to the Recycle Bin via <see cref="LeftoverGuard.RecycleSafe"/>;
        /// registry keys are backed up via <see cref="BackupCenter.BackupRegKeys"/> FIRST (aborts all registry deletes if backup fails).
        /// </summary>
        public static void UninstallTraceItems(
            IEnumerable<InstallTraceItem> items,
            out int recycledFiles,
            out int deletedRegKeys,
            out BackupEntry regBackup,
            out List<string> errors)
        {
            recycledFiles = 0;
            deletedRegKeys = 0;
            regBackup = null;
            errors = new List<string>();
            if (items == null) return;

            var fileItems = new List<InstallTraceItem>();
            var folderItems = new List<InstallTraceItem>();
            var regPaths = new List<string>();
            var regSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Path)) continue;
                if (string.Equals(item.Kind, "Registry", StringComparison.OrdinalIgnoreCase))
                {
                    if (regSeen.Add(item.Path)) regPaths.Add(item.Path);
                }
                else if (string.Equals(item.Kind, "Folder", StringComparison.OrdinalIgnoreCase))
                {
                    folderItems.Add(item);
                }
                else
                {
                    fileItems.Add(item);
                }
            }

            // 1. Files first, then folders deepest-first, strictly via RecycleSafe.
            foreach (var fi in fileItems.OrderByDescending(x => x.Path.Length))
            {
                if (!File.Exists(fi.Path) && !Directory.Exists(fi.Path))
                {
                    errors.Add("Already removed: " + fi.Path);
                    continue;
                }
                string err;
                if (LeftoverGuard.RecycleSafe(fi.Path, out err)) recycledFiles++;
                else errors.Add(fi.Path + ": " + (string.IsNullOrEmpty(err) ? "could not recycle" : err));
            }

            foreach (var di in folderItems.OrderByDescending(x => x.Path.Length))
            {
                if (!Directory.Exists(di.Path) && !File.Exists(di.Path))
                {
                    errors.Add("Already removed: " + di.Path);
                    continue;
                }
                string err;
                if (LeftoverGuard.RecycleSafe(di.Path, out err)) recycledFiles++;
                else errors.Add(di.Path + ": " + (string.IsNullOrEmpty(err) ? "could not recycle" : err));
            }

            // 2. Registry keys: backup FIRST, abort all deletes if backup fails.
            if (regPaths.Count == 0) return;

            string backupErr;
            bool backedUp = BackupCenter.BackupRegKeys(
                "Install Monitor Uninstall",
                "Backup before removing " + regPaths.Count + " registry key(s) from Install Monitor trace",
                regPaths,
                out regBackup,
                out backupErr);

            if (!backedUp || regBackup == null)
            {
                errors.Add("Registry backup failed — aborted all registry deletions: " + (string.IsNullOrEmpty(backupErr) ? "unknown error" : backupErr));
                return;
            }

            foreach (var rp in regPaths.OrderByDescending(x => x.Length))
            {
                string delErr;
                if (DeleteRegKeyTree(rp, out delErr)) deletedRegKeys++;
                else if (!string.IsNullOrEmpty(delErr)) errors.Add(rp + ": " + delErr);
            }
        }

        static readonly HashSet<string> ProtectedRegRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"HKLM\SOFTWARE",
            @"HKLM\SOFTWARE\WOW6432Node",
            @"HKLM\SOFTWARE\Microsoft",
            @"HKLM\SOFTWARE\Microsoft\Windows",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"HKCU\SOFTWARE",
            @"HKCU\SOFTWARE\Microsoft",
            @"HKCU\SOFTWARE\Microsoft\Windows",
            @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion",
            @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
        };

        static bool DeleteRegKeyTree(string fullRegPath, out string err)
        {
            err = null;
            try
            {
                if (string.IsNullOrWhiteSpace(fullRegPath)) { err = "empty registry path"; return false; }
                string normalized = fullRegPath.Replace('/', '\\').TrimEnd('\\');
                RegistryHive hive;
                string hiveShort;
                string subKey;
                if (!TrySplitRegPath(normalized, out hive, out hiveShort, out subKey) || string.IsNullOrWhiteSpace(subKey))
                {
                    err = "unsupported or root registry path";
                    return false;
                }

                string canonical = hiveShort + "\\" + subKey;
                if (ProtectedRegRoots.Contains(canonical) || !subKey.Contains("\\"))
                {
                    err = "refused to delete protected root registry key";
                    return false;
                }
                if (IsNoiseRegKey(canonical))
                {
                    err = "refused to delete filtered OS/noise registry key";
                    return false;
                }

                var view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                {
                    using (var existing = baseKey.OpenSubKey(subKey, false))
                    {
                        if (existing == null)
                        {
                            err = "already removed";
                            return false;
                        }
                    }
                    baseKey.DeleteSubKeyTree(subKey, false);
                }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        internal static bool TrySplitRegPath(string fullRegPath, out RegistryHive hive, out string hiveShort, out string subKey)
        {
            hive = RegistryHive.CurrentUser;
            hiveShort = null;
            subKey = null;
            if (string.IsNullOrWhiteSpace(fullRegPath)) return false;
            int sep = fullRegPath.IndexOf('\\');
            string prefix = sep < 0 ? fullRegPath : fullRegPath.Substring(0, sep);
            subKey = sep < 0 ? "" : fullRegPath.Substring(sep + 1).Trim('\\');

            if (string.Equals(prefix, "HKLM", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prefix, "HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.LocalMachine; hiveShort = "HKLM"; return true;
            }
            if (string.Equals(prefix, "HKCU", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prefix, "HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.CurrentUser; hiveShort = "HKCU"; return true;
            }
            if (string.Equals(prefix, "HKCR", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prefix, "HKEY_CLASSES_ROOT", StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.ClassesRoot; hiveShort = "HKCR"; return true;
            }
            if (string.Equals(prefix, "HKU", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prefix, "HKEY_USERS", StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.Users; hiveShort = "HKU"; return true;
            }
            return false;
        }

        static string SanitizeFileName(string name)
        {
            string raw = string.IsNullOrWhiteSpace(name) ? "install" : name.Trim();
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            bool prevDash = false;
            foreach (char c in raw)
            {
                bool bad = char.IsWhiteSpace(c) || Array.IndexOf(invalid, c) >= 0 || c == '.' || c == ':';
                if (bad)
                {
                    if (!prevDash && sb.Length > 0) { sb.Append('-'); prevDash = true; }
                }
                else
                {
                    sb.Append(c);
                    prevDash = false;
                }
                if (sb.Length >= 60) break;
            }
            string cleaned = sb.ToString().Trim('-');
            return cleaned.Length == 0 ? "install" : cleaned;
        }

        // ---- NTFS USN Change Journal P/Invoke ----
        const uint GENERIC_READ = 0x80000000;
        const uint FILE_SHARE_ALL = 0x00000001 | 0x00000002 | 0x00000004;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FSCTL_QUERY_USN_JOURNAL = 0x000900F4;
        const uint FSCTL_READ_USN_JOURNAL = 0x000900BB;

        const uint USN_REASON_DATA_OVERWRITE = 0x00000001;
        const uint USN_REASON_DATA_EXTEND = 0x00000002;
        const uint USN_REASON_FILE_CREATE = 0x00000100;
        const uint USN_REASON_RENAME_NEW_NAME = 0x00002000;
        const uint USN_REASON_CLOSE = 0x80000000;

        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct USN_JOURNAL_DATA_V0
        {
            public ulong UsnJournalID;
            public long FirstUsn;
            public long NextUsn;
            public long LowestValidUsn;
            public long MaxUsn;
            public ulong MaximumSize;
            public ulong AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct READ_USN_JOURNAL_DATA_V0
        {
            public long StartUsn;
            public uint ReasonMask;
            public uint ReturnOnlyOnClose;
            public ulong Timeout;
            public ulong BytesToWaitFor;
            public ulong UsnJournalID;
        }

        // Union of LARGE_INTEGER FileId (8), GUID ObjectId (16), and FILE_ID_128 ExtendedFileId (16) => total 24 bytes.
        [StructLayout(LayoutKind.Sequential)]
        struct FILE_ID_DESCRIPTOR
        {
            public uint dwSize;
            public int Type;      // 0 = FileIdType (64-bit NTFS FRN)
            public long FileId;
            public long Reserved;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(
            IntPtr hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, uint nInBufferSize,
            out USN_JOURNAL_DATA_V0 lpOutBuffer, uint nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(
            IntPtr hDevice, uint dwIoControlCode,
            ref READ_USN_JOURNAL_DATA_V0 lpInBuffer, uint nInBufferSize,
            IntPtr lpOutBuffer, uint nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenFileById(
            IntPtr hVolumeHint, ref FILE_ID_DESCRIPTOR lpFileId,
            uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwFlagsAndAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr hObject);

        internal static bool TryQueryUsnJournal(string driveLetter, out ulong journalId, out long firstUsn, out long nextUsn)
        {
            journalId = 0; firstUsn = 0; nextUsn = 0;
            string drive = string.IsNullOrEmpty(driveLetter) ? "C:" : driveLetter.TrimEnd('\\');
            if (drive.Length == 1) drive += ":";
            string volumePath = @"\\.\" + drive;
            IntPtr hVol = CreateFile(volumePath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hVol == INVALID_HANDLE_VALUE || hVol == IntPtr.Zero) return false;
            try
            {
                USN_JOURNAL_DATA_V0 data;
                uint returned;
                if (!DeviceIoControl(hVol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0,
                    out data, (uint)Marshal.SizeOf(typeof(USN_JOURNAL_DATA_V0)), out returned, IntPtr.Zero))
                {
                    return false;
                }
                journalId = data.UsnJournalID;
                firstUsn = data.FirstUsn;
                nextUsn = data.NextUsn;
                return true;
            }
            catch { return false; }
            finally { CloseHandle(hVol); }
        }

        internal static List<InstallTraceItem> ReadUsnChanges(
            string driveLetter, ulong journalId, long startUsn, CancellationToken ct, IProgress<string> prog)
        {
            var items = new List<InstallTraceItem>();
            string drive = string.IsNullOrEmpty(driveLetter) ? "C:" : driveLetter.TrimEnd('\\');
            if (drive.Length == 1) drive += ":";
            string volumePath = @"\\.\" + drive;

            IntPtr hVol = CreateFile(volumePath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hVol == INVALID_HANDLE_VALUE || hVol == IntPtr.Zero)
                throw new IOException("Cannot open volume " + volumePath + " to read USN journal (error " + Marshal.GetLastWin32Error() + ").");

            IntPtr buf = IntPtr.Zero;
            try
            {
                USN_JOURNAL_DATA_V0 current;
                uint ret;
                if (!DeviceIoControl(hVol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0,
                    out current, (uint)Marshal.SizeOf(typeof(USN_JOURNAL_DATA_V0)), out ret, IntPtr.Zero))
                {
                    throw new IOException("USN journal query failed (error " + Marshal.GetLastWin32Error() + ").");
                }
                if (current.UsnJournalID != journalId)
                    throw new IOException("NTFS USN journal ID changed while watching (journal was recreated).");

                long effectiveStart = startUsn < current.FirstUsn ? current.FirstUsn : startUsn;
                if (effectiveStart > startUsn)
                    Log.Write("InstallMonitor USN journal wrapped; clamped start USN from " + startUsn + " to " + effectiveStart);

                long endUsn = current.NextUsn;
                if (effectiveStart >= endUsn) return items;

                const int bufSize = 1024 * 1024;
                buf = Marshal.AllocHGlobal(bufSize);

                var readData = new READ_USN_JOURNAL_DATA_V0
                {
                    StartUsn = effectiveStart,
                    ReasonMask = USN_REASON_FILE_CREATE | USN_REASON_DATA_OVERWRITE | USN_REASON_DATA_EXTEND | USN_REASON_RENAME_NEW_NAME | USN_REASON_CLOSE,
                    ReturnOnlyOnClose = 0,
                    Timeout = 0,
                    BytesToWaitFor = 0,
                    UsnJournalID = journalId
                };

                var frnReasons = new Dictionary<ulong, uint>();
                const int maxUniqueFrns = 200000;
                int loops = 0;

                while (readData.StartUsn < endUsn && loops < 2000 && frnReasons.Count < maxUniqueFrns)
                {
                    ct.ThrowIfCancellationRequested();
                    loops++;
                    uint bytesReturned;
                    if (!DeviceIoControl(hVol, FSCTL_READ_USN_JOURNAL,
                        ref readData, (uint)Marshal.SizeOf(typeof(READ_USN_JOURNAL_DATA_V0)),
                        buf, (uint)bufSize, out bytesReturned, IntPtr.Zero))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == 38 || err == 1181) break; // ERROR_HANDLE_EOF / ERROR_JOURNAL_ENTRY_DELETED
                        throw new IOException("FSCTL_READ_USN_JOURNAL failed (error " + err + ").");
                    }

                    if (bytesReturned <= 8) break;
                    long nextUsn = Marshal.ReadInt64(buf, 0);
                    int offset = 8;

                    while (offset + 60 <= bytesReturned)
                    {
                        uint recordLen = unchecked((uint)Marshal.ReadInt32(buf, offset));
                        if (recordLen < 60 || offset + recordLen > bytesReturned) break;

                        ushort major = unchecked((ushort)Marshal.ReadInt16(buf, offset + 4));
                        if (major == 2)
                        {
                            ulong frn = unchecked((ulong)Marshal.ReadInt64(buf, offset + 8));
                            uint reason = unchecked((uint)Marshal.ReadInt32(buf, offset + 40));
                            uint interesting = reason & (USN_REASON_FILE_CREATE | USN_REASON_DATA_OVERWRITE | USN_REASON_DATA_EXTEND | USN_REASON_RENAME_NEW_NAME);
                            if (interesting != 0 && frn != 0)
                            {
                                uint existing;
                                if (frnReasons.TryGetValue(frn, out existing)) frnReasons[frn] = existing | interesting;
                                else if (frnReasons.Count < maxUniqueFrns) frnReasons[frn] = interesting;
                            }
                        }

                        offset += (int)recordLen;
                    }

                    if (nextUsn <= readData.StartUsn) break;
                    readData.StartUsn = nextUsn;
                    if (prog != null && (loops % 10 == 0))
                        prog.Report("Reading USN journal records (" + frnReasons.Count + " candidate items)...");
                }

                if (prog != null) prog.Report("Resolving " + frnReasons.Count + " changed NTFS file IDs...");

                var pathSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var sb = new StringBuilder(1024);
                int descSize = Marshal.SizeOf(typeof(FILE_ID_DESCRIPTOR));
                int resolved = 0;

                foreach (var kv in frnReasons)
                {
                    ct.ThrowIfCancellationRequested();
                    resolved++;
                    if (prog != null && (resolved % 1000 == 0))
                        prog.Report("Resolving changed paths (" + resolved + " / " + frnReasons.Count + ")...");

                    string fullPath = ResolveFileId(hVol, kv.Key, descSize, sb);
                    if (string.IsNullOrEmpty(fullPath)) continue;
                    if (IsNoisePath(fullPath)) continue;
                    if (!pathSeen.Add(fullPath)) continue;

                    bool isDir = false;
                    long sizeBytes = 0;
                    try
                    {
                        var attrs = File.GetAttributes(Native.ToLongPath(fullPath));
                        isDir = (attrs & FileAttributes.Directory) != 0;
                        if (!isDir) sizeBytes = new FileInfo(Native.ToLongPath(fullPath)).Length;
                    }
                    catch
                    {
                        continue; // Deleted or inaccessible transient item.
                    }

                    bool isAdded = (kv.Value & (USN_REASON_FILE_CREATE | USN_REASON_RENAME_NEW_NAME)) != 0;
                    items.Add(new InstallTraceItem
                    {
                        IsChecked = false,
                        Kind = isDir ? "Folder" : "File",
                        Action = isAdded ? "Added" : "Modified",
                        Path = fullPath,
                        SizeBytes = sizeBytes
                    });
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseHandle(hVol);
            }
            return items;
        }

        static string ResolveFileId(IntPtr hVol, ulong frn, int descSize, StringBuilder sb)
        {
            var desc = new FILE_ID_DESCRIPTOR
            {
                dwSize = (uint)descSize,
                Type = 0, // FileIdType (64-bit)
                FileId = unchecked((long)frn),
                Reserved = 0
            };

            IntPtr hFile = OpenFileById(hVol, ref desc, 0, FILE_SHARE_ALL, IntPtr.Zero,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT);
            if (hFile == INVALID_HANDLE_VALUE || hFile == IntPtr.Zero) return null;
            try
            {
                sb.Length = 0;
                uint n = GetFinalPathNameByHandle(hFile, sb, (uint)sb.Capacity, 0);
                if (n == 0) return null;
                if (n >= (uint)sb.Capacity)
                {
                    var big = new StringBuilder((int)n + 16);
                    n = GetFinalPathNameByHandle(hFile, big, (uint)big.Capacity, 0);
                    if (n == 0 || n >= (uint)big.Capacity) return null;
                    string sBig = big.ToString();
                    return CleanFinalPath(sBig);
                }
                return CleanFinalPath(sb.ToString());
            }
            catch { return null; }
            finally { CloseHandle(hFile); }
        }

        static string CleanFinalPath(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + raw.Substring(8);
            if (raw.StartsWith(@"\\?\", StringComparison.Ordinal))
                raw = raw.Substring(4);
            // Ignore raw \\?\Volume{...} paths without a drive letter.
            if (raw.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) return null;
            return raw;
        }

        // ---- Snapshot Fallback Traversal ----
        internal static string[] GetSnapshotRoots()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            return roots
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.TrimEnd('\\'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        internal static void CaptureDirectorySnapshot(
            CancellationToken ct,
            IProgress<string> prog,
            out Dictionary<string, long> files,
            out HashSet<string> dirs)
        {
            files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = GetSnapshotRoots();
            var stack = new Stack<string>();
            int scannedDirs = 0;

            foreach (var r in roots)
            {
                if (!Directory.Exists(r) || IsNoisePath(r)) continue;
                stack.Push(r);
            }

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string current = stack.Pop();
                if (!visited.Add(current)) continue;
                if (IsNoisePath(current)) continue;

                scannedDirs++;
                if (prog != null && (scannedDirs % 250 == 0))
                    prog.Report("Snapshotting folders (" + scannedDirs + " dirs, " + files.Count + " files)...");

                IEnumerable<FileSystemInfo> entries;
                try
                {
                    var di = new DirectoryInfo(Native.ToLongPath(current));
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    entries = di.EnumerateFileSystemInfos().ToList();
                }
                catch { continue; }

                foreach (var entry in entries)
                {
                    try
                    {
                        var attrs = entry.Attributes;
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;

                        string path = NormalizePath(entry.FullName);
                        if (IsNoisePath(path)) continue;

                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            dirs.Add(path);
                            stack.Push(path);
                        }
                        else
                        {
                            var fi = entry as FileInfo;
                            long size = fi != null ? fi.Length : 0;
                            long ticks = entry.LastWriteTimeUtc.Ticks;
                            long token = unchecked((ticks * 1000003L) ^ size);
                            files[path] = token;
                        }
                    }
                    catch { }
                }
            }
        }

        // ---- Registry Snapshot & Diff ----
        internal static Dictionary<string, long> CaptureRegistrySnapshot(CancellationToken ct)
        {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;

            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 2, map, ct);
            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", 2, map, ct);
            CaptureRegBranch(RegistryHive.CurrentUser, view, "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 2, map, ct);

            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE", 2, map, ct);
            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE\WOW6432Node", 2, map, ct);
            CaptureRegBranch(RegistryHive.CurrentUser, view, "HKCU", @"SOFTWARE", 2, map, ct);

            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", 1, map, ct);
            CaptureRegBranch(RegistryHive.LocalMachine, view, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", 1, map, ct);
            CaptureRegBranch(RegistryHive.CurrentUser, view, "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", 1, map, ct);

            return map;
        }

        static void CaptureRegBranch(
            RegistryHive hive, RegistryView view, string hiveShort, string rootSubKey, int maxDepth,
            Dictionary<string, long> map, CancellationToken ct)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var root = baseKey.OpenSubKey(rootSubKey, false))
                {
                    if (root == null) return;
                    WalkRegKey(root, hiveShort + "\\" + rootSubKey, 0, maxDepth, map, ct);
                }
            }
            catch { }
        }

        static void WalkRegKey(
            RegistryKey key, string fullPath, int depth, int maxDepth,
            Dictionary<string, long> map, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (IsNoiseRegKey(fullPath)) return;

            map[fullPath] = ComputeKeyFingerprint(key);

            if (depth >= maxDepth) return;
            string[] names;
            try { names = key.GetSubKeyNames(); }
            catch { return; }

            foreach (var name in names)
            {
                ct.ThrowIfCancellationRequested();
                string childPath = fullPath + "\\" + name;
                if (IsNoiseRegKey(childPath)) continue;
                try
                {
                    using (var sub = key.OpenSubKey(name, false))
                    {
                        if (sub != null) WalkRegKey(sub, childPath, depth + 1, maxDepth, map, ct);
                    }
                }
                catch { }
            }
        }

        static long ComputeKeyFingerprint(RegistryKey key)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;

            try
            {
                var names = key.GetValueNames();
                Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < names.Length; i++)
                {
                    string n = names[i] ?? "";
                    hash = FnvAppend(hash, prime, n);
                    object val = null;
                    try { val = key.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames); } catch { }
                    if (val != null)
                    {
                        var bytes = val as byte[];
                        if (bytes != null)
                        {
                            for (int b = 0; b < bytes.Length && b < 256; b++)
                            {
                                hash ^= bytes[b];
                                hash *= prime;
                            }
                        }
                        else
                        {
                            var multi = val as string[];
                            if (multi != null)
                            {
                                for (int m = 0; m < multi.Length; m++) hash = FnvAppend(hash, prime, multi[m] ?? "");
                            }
                            else
                            {
                                hash = FnvAppend(hash, prime, Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture) ?? "");
                            }
                        }
                    }
                }
            }
            catch { }

            return unchecked((long)hash);
        }

        static ulong FnvAppend(ulong hash, ulong prime, string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                hash ^= s[i];
                hash *= prime;
            }
            hash ^= '|';
            hash *= prime;
            return hash;
        }
    }

    /// <summary>Holds pre-install state and computes the post-install diff (files, folders, registry).</summary>
    public class InstallMonitorSession
    {
        public string Mode { get; private set; } = InstallMonitor.ModeSnapshotFallback;
        public bool IsRunning { get; private set; }
        public string TraceName { get; private set; } = "";
        public string InstallerPath { get; private set; } = "";
        public DateTime StartedUtc { get; private set; }

        string _driveLetter;
        ulong _usnJournalId;
        long _startUsn;
        Dictionary<string, long> _beforeFiles;
        HashSet<string> _beforeDirs;
        Dictionary<string, long> _beforeReg;

        public void Start(string name, string installerPath, CancellationToken ct, IProgress<string> prog)
        {
            TraceName = string.IsNullOrWhiteSpace(name) ? ("Install " + DateTime.Now.ToString("HH:mm")) : name.Trim();
            InstallerPath = installerPath ?? "";
            _driveLetter = AppInfo.SystemDrive;
            _beforeFiles = null;
            _beforeDirs = null;
            _beforeReg = null;

            long firstUsn, nextUsn;
            ulong journalId;
            if (InstallMonitor.TryQueryUsnJournal(_driveLetter, out journalId, out firstUsn, out nextUsn))
            {
                Mode = InstallMonitor.ModeUsnJournal;
                _usnJournalId = journalId;
                _startUsn = nextUsn;
                if (prog != null) prog.Report("Recording USN Journal baseline (" + _driveLetter + ")...");
            }
            else
            {
                Mode = InstallMonitor.ModeSnapshotFallback;
                if (prog != null) prog.Report("Capturing pre-install folder snapshot...");
                InstallMonitor.CaptureDirectorySnapshot(ct, prog, out _beforeFiles, out _beforeDirs);
            }

            if (prog != null) prog.Report("Capturing pre-install registry baseline...");
            _beforeReg = InstallMonitor.CaptureRegistrySnapshot(ct);

            StartedUtc = DateTime.UtcNow;
            IsRunning = true;
            Log.Write("InstallMonitor started '" + TraceName + "' in mode: " + Mode);
        }

        public InstallTrace StopAndDiff(CancellationToken ct, IProgress<string> prog)
        {
            if (!IsRunning)
                throw new InvalidOperationException("No install monitoring session is currently running.");

            DateTime stoppedUtc = DateTime.UtcNow;
            var fileItems = new List<InstallTraceItem>();
            var regItems = new List<InstallTraceItem>();

            try
            {
                if (string.Equals(Mode, InstallMonitor.ModeUsnJournal, StringComparison.Ordinal))
                {
                    if (prog != null) prog.Report("Reading NTFS USN Journal changes...");
                    fileItems = InstallMonitor.ReadUsnChanges(_driveLetter, _usnJournalId, _startUsn, ct, prog);
                }
                else
                {
                    if (prog != null) prog.Report("Capturing post-install folder snapshot...");
                    Dictionary<string, long> afterFiles;
                    HashSet<string> afterDirs;
                    InstallMonitor.CaptureDirectorySnapshot(ct, prog, out afterFiles, out afterDirs);

                    if (prog != null) prog.Report("Computing file and folder diff...");
                    var changedFiles = InstallMonitor.DiffDirectorySnapshots(_beforeFiles, afterFiles);
                    foreach (var fp in changedFiles)
                    {
                        ct.ThrowIfCancellationRequested();
                        long sizeBytes = 0;
                        try { sizeBytes = new FileInfo(Native.ToLongPath(fp)).Length; } catch { }
                        bool isAdded = _beforeFiles == null || !_beforeFiles.ContainsKey(fp);
                        fileItems.Add(new InstallTraceItem
                        {
                            IsChecked = false,
                            Kind = "File",
                            Action = isAdded ? "Added" : "Modified",
                            Path = fp,
                            SizeBytes = sizeBytes
                        });
                    }

                    foreach (var dp in afterDirs)
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((_beforeDirs != null && _beforeDirs.Contains(dp)) || InstallMonitor.IsNoisePath(dp)) continue;
                        fileItems.Add(new InstallTraceItem
                        {
                            IsChecked = false,
                            Kind = "Folder",
                            Action = "Added",
                            Path = dp,
                            SizeBytes = 0
                        });
                    }
                }

                if (prog != null) prog.Report("Computing registry diff...");
                var afterReg = InstallMonitor.CaptureRegistrySnapshot(ct);
                foreach (var kv in afterReg)
                {
                    ct.ThrowIfCancellationRequested();
                    if (InstallMonitor.IsNoiseRegKey(kv.Key)) continue;
                    long oldHash = 0;
                    bool existed = _beforeReg != null && _beforeReg.TryGetValue(kv.Key, out oldHash);
                    if (!existed || oldHash != kv.Value)
                    {
                        regItems.Add(new InstallTraceItem
                        {
                            IsChecked = false,
                            Kind = "Registry",
                            Action = existed ? "Modified" : "Added",
                            Path = kv.Key,
                            SizeBytes = 0
                        });
                    }
                }

                fileItems.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
                regItems.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));

                var trace = new InstallTrace
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                    Name = TraceName,
                    InstallerPath = InstallerPath,
                    StartedUtc = StartedUtc.ToString("o"),
                    StoppedUtc = stoppedUtc.ToString("o"),
                    Mode = Mode,
                    FileItems = fileItems,
                    RegistryItems = regItems
                };

                Log.Write("InstallMonitor stopped '" + TraceName + "': " + fileItems.Count + " files/folders, " + regItems.Count + " registry keys.");
                return trace;
            }
            finally
            {
                IsRunning = false;
                _beforeFiles = null;
                _beforeDirs = null;
                _beforeReg = null;
            }
        }
    }
}
