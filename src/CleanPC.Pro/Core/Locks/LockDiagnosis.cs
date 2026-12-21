using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    /// <summary>A running program that holds one or more skipped files. Read-only facts plus a little UI state.</summary>
    public class LockHolder : ObservableObject
    {
        public int Pid { get; set; }
        public long StartFileTime { get; set; }    // identity check so a reused PID is never mistaken for this process
        public string Name { get; set; }
        public string ExePath { get; set; }
        public string Service { get; set; }
        public int AppType { get; set; }           // RM_APP_TYPE
        public List<SkipInfo> Files { get; set; } = new List<SkipInfo>();
        public long Bytes { get { return Files.Sum(f => f.Bytes); } }
        public int FileCount { get { return Files.Count; } }
        public string BytesText { get { return "about " + Fmt.Size(Bytes); } }
        public string TypeText { get { return RestartManager.AppTypeText(AppType, Service); } }
        public string TypeAndState { get { return string.IsNullOrEmpty(StateText) ? TypeText : TypeText + " - " + StateText; } }

        public string ProtectedReason { get; set; }     // null = may be offered for closing
        public bool CanClose { get { return string.IsNullOrEmpty(ProtectedReason) && string.IsNullOrEmpty(_state); } }
        public string CloseTip { get { return string.IsNullOrEmpty(ProtectedReason) ? "Ask this program to close (you confirm first; unsaved work can be lost)" : "Not offered: " + ProtectedReason; } }
        public string PathText { get { return string.IsNullOrEmpty(ExePath) ? "(path not readable)" : ExePath; } }

        string _state = ""; public string State { get { return _state; } set { if (Set(ref _state, value ?? "")) { Raise("CanClose"); Raise("StateText"); Raise("TypeAndState"); } } }
        public string StateText { get { return !string.IsNullOrEmpty(_state) ? _state : (string.IsNullOrEmpty(ProtectedReason) ? "" : "Protected: " + ProtectedReason); } }
    }

    public class LockDiagnosisResult
    {
        public List<LockHolder> Holders = new List<LockHolder>();
        /// <summary>Access-denied files that Restart Manager or loaded-module scan confirmed are held by a running process.</summary>
        public List<SkipInfo> ConfirmedLockedAccessDenied = new List<SkipInfo>();
        public int Analysed, NotAnalysed, NoHolderFound, PermissionDeniedCount;
        public string Error;
    }

    /// <summary>Windows Restart Manager (rstrtmgr.dll): asks Windows which running processes hold a file open. Read-only.</summary>
    public static class RestartManager
    {
        const int ERROR_MORE_DATA = 234;

        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint dwSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications, [In] RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[] rgsServiceNames);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint dwSessionHandle);

        public class Holder { public int Pid; public long StartFileTime; public string AppName, Service; public int AppType; }

        public static string AppTypeText(int t, string service)
        {
            switch (t)
            {
                case 1: return "Window app";
                case 2: return "Window (other)";
                case 3: return string.IsNullOrEmpty(service) ? "Windows service" : "Windows service (" + service + ")";
                case 4: return "Windows Explorer";
                case 5: return "Console app";
                case 1000: return "Critical system process";
                default: return "Unknown type";
            }
        }

        /// <summary>Processes that currently hold any of the given files open. Never throws; error text goes to err.</summary>
        public static List<Holder> WhoHolds(IEnumerable<string> files, out string err)
        {
            err = null;
            var result = new List<Holder>();
            uint h; var key = new StringBuilder(64);
            int rc = RmStartSession(out h, 0, key);
            if (rc != 0) { err = "RmStartSession failed (" + rc + ")"; return result; }
            try
            {
                var arr = files.ToArray();
                if (arr.Length == 0) return result;
                rc = RmRegisterResources(h, (uint)arr.Length, arr, 0, null, 0, null);
                if (rc != 0) { err = "RmRegisterResources failed (" + rc + ")"; return result; }
                uint needed = 0, count = 0, reasons = 0;
                rc = RmGetList(h, out needed, ref count, null, ref reasons);
                int guard = 0;
                while (rc == ERROR_MORE_DATA && guard++ < 5)
                {
                    var info = new RM_PROCESS_INFO[needed];
                    count = needed;
                    rc = RmGetList(h, out needed, ref count, info, ref reasons);
                    if (rc == 0)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var p = info[i];
                            long ft = ((long)(uint)p.Process.ProcessStartTime.dwHighDateTime << 32) | (uint)p.Process.ProcessStartTime.dwLowDateTime;
                            result.Add(new Holder { Pid = p.Process.dwProcessId, StartFileTime = ft, AppName = p.strAppName, Service = p.strServiceShortName, AppType = p.ApplicationType });
                        }
                    }
                }
                if (rc != 0 && rc != ERROR_MORE_DATA) err = "RmGetList failed (" + rc + ")";
                else if (rc == ERROR_MORE_DATA) err = "RmGetList kept growing; list incomplete";
            }
            catch (Exception e) { err = e.Message; }
            finally { try { RmEndSession(h); } catch { } }
            return result;
        }

        /// <summary>
        /// Attributes each locked file to the process(es) holding it. One Restart Manager session per file keeps the
        /// per-process file count exact; capped (default 500 files) so a huge skip list cannot stall the UI thread's helper.
        /// </summary>
        public static LockDiagnosisResult Diagnose(IList<SkipInfo> locked, CancellationToken ct, IProgress<string> prog, int maxFiles = 500)
        {
            return Diagnose(locked, null, ct, prog, maxFiles);
        }

        /// <summary>
        /// Attributes locked (sharing violation) AND access-denied skips (memory-mapped DLLs/PYDs/EXEs) to the process(es) holding them.
        /// Uses a batched 50-file Restart Manager pre-filter before per-file sessions, plus a loaded-module fallback for native binaries.
        /// Genuine ACL denials (zero holders found) are counted separately in PermissionDeniedCount.
        /// </summary>
        public static LockDiagnosisResult Diagnose(IList<SkipInfo> locked, IList<SkipInfo> accessDenied, CancellationToken ct, IProgress<string> prog, int maxFiles = 500)
        {
            var res = new LockDiagnosisResult();
            var byKey = new Dictionary<string, LockHolder>();
            var combined = new List<SkipInfo>();
            if (locked != null) combined.AddRange(locked);
            if (accessDenied != null) combined.AddRange(accessDenied);
            var distinct = combined.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            res.NotAnalysed = Math.Max(0, distinct.Count - maxFiles);
            var toCheck = distinct.Take(maxFiles).ToList();
            var stillUnresolvedBinaries = new List<SkipInfo>();

            // Batched pre-filter (50 files per RM session) avoids stalling on hundreds of pure ACL denials.
            const int BatchSize = 50;
            int done = 0;
            for (int b = 0; b < toCheck.Count; b += BatchSize)
            {
                if (ct.IsCancellationRequested) { res.NotAnalysed += toCheck.Count - b; break; }
                var chunk = toCheck.Skip(b).Take(BatchSize).ToList();
                if (prog != null) prog.Report("Asking Windows who holds skipped files (" + (b + 1) + "-" + Math.Min(toCheck.Count, b + chunk.Count) + "/" + toCheck.Count + ")...");
                string berr;
                var bHolders = WhoHolds(chunk.Select(x => x.Path), out berr);
                if (berr != null && res.Error == null) res.Error = berr;
                if (bHolders.Count == 0 && chunk.Count > 1)
                {
                    foreach (var it in chunk)
                    {
                        res.Analysed++;
                        if (it.Kind == SkipKind.AccessDenied)
                        {
                            if (IsNativeBinary(it.Path)) stillUnresolvedBinaries.Add(it);
                            else res.PermissionDeniedCount++;
                        }
                        else res.NoHolderFound++;
                    }
                    done += chunk.Count;
                    continue;
                }
                foreach (var it in chunk)
                {
                    if (ct.IsCancellationRequested) { res.NotAnalysed += toCheck.Count - done; break; }
                    done++;
                    if (prog != null && done % 10 == 1) prog.Report("Identifying locking programs (" + done + "/" + toCheck.Count + ")...");
                    string err;
                    var hs = WhoHolds(new[] { it.Path }, out err);
                    res.Analysed++;
                    if (err != null && res.Error == null) res.Error = err;
                    if (hs.Count == 0)
                    {
                        if (it.Kind == SkipKind.AccessDenied)
                        {
                            if (IsNativeBinary(it.Path)) stillUnresolvedBinaries.Add(it);
                            else res.PermissionDeniedCount++;
                        }
                        else res.NoHolderFound++;
                        continue;
                    }
                    AttachHolders(byKey, res, it, hs);
                }
            }

            // Loaded-module fallback for .dll/.pyd/.exe/.node AccessDenied files RM didn't attribute.
            if (stillUnresolvedBinaries.Count > 0 && !ct.IsCancellationRequested)
            {
                if (prog != null) prog.Report("Checking loaded modules for " + stillUnresolvedBinaries.Count + " binary file(s)...");
                var wanted = new HashSet<string>(stillUnresolvedBinaries.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
                var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (ct.IsCancellationRequested) break;
                        int pid = p.Id;
                        if (pid <= 4) continue;
                        var mods = Native.LoadedModules(pid);
                        if (mods.Count == 0) continue;
                        foreach (var m in mods)
                        {
                            if (!wanted.Contains(m)) continue;
                            var it = stillUnresolvedBinaries.FirstOrDefault(x => string.Equals(x.Path, m, StringComparison.OrdinalIgnoreCase));
                            if (it == null) continue;
                            matched.Add(it.Path);
                            long ft = 0; try { ft = p.StartTime.ToFileTime(); } catch { }
                            AttachHolders(byKey, res, it, new List<Holder> { new Holder { Pid = pid, StartFileTime = ft, AppName = p.ProcessName, AppType = 5 } });
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                foreach (var it in stillUnresolvedBinaries)
                    if (!matched.Contains(it.Path)) res.PermissionDeniedCount++;
            }

            res.Holders.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return res;
        }

        static bool IsNativeBinary(string path)
        {
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                return ext == ".dll" || ext == ".pyd" || ext == ".exe" || ext == ".node" || ext == ".ocx" || ext == ".so";
            }
            catch { return false; }
        }

        static void AttachHolders(Dictionary<string, LockHolder> byKey, LockDiagnosisResult res, SkipInfo it, List<Holder> hs)
        {
            if (it.Kind == SkipKind.AccessDenied)
            {
                if (!res.ConfirmedLockedAccessDenied.Any(x => string.Equals(x.Path, it.Path, StringComparison.OrdinalIgnoreCase)))
                    res.ConfirmedLockedAccessDenied.Add(it);
            }
            foreach (var x in hs)
            {
                string k = x.Pid + ":" + x.StartFileTime;
                LockHolder lh;
                if (!byKey.TryGetValue(k, out lh))
                {
                    lh = new LockHolder { Pid = x.Pid, StartFileTime = x.StartFileTime, Name = x.AppName, Service = x.Service, AppType = x.AppType };
                    Enrich(lh);
                    byKey[k] = lh; res.Holders.Add(lh);
                }
                if (!lh.Files.Any(f => string.Equals(f.Path, it.Path, StringComparison.OrdinalIgnoreCase)))
                    lh.Files.Add(it);
            }
        }

        static void Enrich(LockHolder lh)
        {
            string friendly = lh.Name;
            lh.ExePath = ProcessGuard.ImagePath(lh.Pid);
            string pname = null;
            try { using (var p = Process.GetProcessById(lh.Pid)) pname = p.ProcessName; } catch { }
            if (!string.IsNullOrEmpty(lh.ExePath)) lh.Name = Path.GetFileNameWithoutExtension(lh.ExePath);
            else if (!string.IsNullOrEmpty(pname)) lh.Name = pname;
            else lh.Name = string.IsNullOrEmpty(friendly) ? "PID " + lh.Pid : friendly;
            lh.ProtectedReason = ProcessGuard.ProtectedReason(lh.Pid, lh.Name, lh.ExePath, lh.AppType, lh.Service);
        }
    }
}
