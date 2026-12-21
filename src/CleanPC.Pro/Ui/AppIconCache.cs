using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Microsoft.Win32;

namespace CleanPC.Pro.Ui
{
    public enum AppIconFallback
    {
        App,
        Folder,
        File,
        Shield
    }

    public sealed class AppIconRequest
    {
        public string Key;
        public string ExplicitIcon;     // DisplayIcon ("path.exe,0" or "path.ico")
        public string ExePath;          // Direct exe/lnk/msi/ico/dll path
        public string Command;          // Command line (Run key, UninstallString)
        public string FolderPath;       // InstallLocation / portable folder / cache folder
        public string AppxLocation;     // UWP/MSIX InstallLocation containing AppxManifest.xml
        public string Extension;        // ".mp4", ".iso", etc. (uses SHGFI_USEFILEATTRIBUTES)
        public string AppNameHint;      // App/Target/Owner name for registry lookup
        public AppIconFallback Fallback = AppIconFallback.App;
        public bool IsDir;
    }

    /// <summary>
    /// Lightweight, zero-NuGet, zero-disk-storage Win32/UWP icon fetcher &amp; bounded LRU cache (max 500 frozen 24x24 BitmapSources).
    /// Always calls DestroyIcon and freezes every BitmapSource so it is safe across UI &amp; worker threads and releases cleanly via Clear().
    /// </summary>
    public static class AppIconCache
    {
        const int MaxCacheEntries = 500;
        const int DecodeSize = 24;

        const uint SHGFI_ICON = 0x000000100;
        const uint SHGFI_SMALLICON = 0x000000001;
        const uint SHGFI_LARGEICON = 0x000000000;
        const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
        const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        static readonly HashSet<string> PerFileIconExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".lnk", ".ico", ".cpl", ".scr", ".url"
        };

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        // LRU cache
        sealed class LruEntry
        {
            public string Key;
            public BitmapSource Image;
            public LinkedListNode<string> Node;
        }

        static readonly object CacheGate = new object();
        static readonly Dictionary<string, LruEntry> Cache = new Dictionary<string, LruEntry>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<string> LruOrder = new LinkedList<string>();

        // Lazy name -> exe/icon registry built once in memory on background thread
        static readonly object RegGate = new object();
        static Dictionary<string, string> _nameToIcon;
        static List<KeyValuePair<string, string>> _keywordPairs;
        static bool _regBuilt;

        // Cached generic fallbacks
        static BitmapSource _fallbackApp;
        static BitmapSource _fallbackFolder;
        static BitmapSource _fallbackFile;
        static BitmapSource _fallbackShield;

        // Bounded 2-worker background queue so rapid scrolling never floods ThreadPool
        sealed class PendingJob
        {
            public AppIconRequest Request;
            public List<Action<BitmapSource>> Callbacks = new List<Action<BitmapSource>>(1);
        }

        static readonly object QueueGate = new object();
        static readonly Dictionary<string, PendingJob> InFlightJobs = new Dictionary<string, PendingJob>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentQueue<string> JobQueue = new ConcurrentQueue<string>();
        static readonly SemaphoreSlim JobSignal = new SemaphoreSlim(0);
        static int _workersStarted;

        static AppIconCache()
        {
            VolumeIndexCache.Released += Clear;
        }

        public static int CachedCount
        {
            get { lock (CacheGate) return Cache.Count; }
        }

        public static void Clear()
        {
            lock (CacheGate)
            {
                Cache.Clear();
                LruOrder.Clear();
            }
            lock (RegGate)
            {
                _nameToIcon = null;
                _keywordPairs = null;
                _regBuilt = false;
            }
        }

        public static BitmapSource GetFallback(AppIconFallback kind)
        {
            switch (kind)
            {
                case AppIconFallback.Folder:
                    if (_fallbackFolder == null)
                        _fallbackFolder = ExtractShellAttributeIcon("folder", FILE_ATTRIBUTE_DIRECTORY) ?? ExtractIndexedIcon("shell32.dll", 3) ?? CreatePlaceholder(0xD9, 0xA8, 0x4E);
                    return _fallbackFolder;
                case AppIconFallback.File:
                    if (_fallbackFile == null)
                        _fallbackFile = ExtractShellAttributeIcon("file.txt", FILE_ATTRIBUTE_NORMAL) ?? ExtractIndexedIcon("shell32.dll", 0) ?? CreatePlaceholder(0x94, 0xA3, 0xB8);
                    return _fallbackFile;
                case AppIconFallback.Shield:
                    if (_fallbackShield == null)
                        _fallbackShield = ExtractIndexedIcon("imageres.dll", 73) ?? ExtractIndexedIcon("shell32.dll", 77) ?? CreatePlaceholder(0x4C, 0xA3, 0xFF);
                    return _fallbackShield;
                default:
                    if (_fallbackApp == null)
                        _fallbackApp = ExtractIndexedIcon("shell32.dll", 2) ?? ExtractShellAttributeIcon("app.exe", FILE_ATTRIBUTE_NORMAL) ?? CreatePlaceholder(0x64, 0x74, 0x8B);
                    return _fallbackApp;
            }
        }

        public static bool TryGetCached(string key, out BitmapSource bmp)
        {
            bmp = null;
            if (string.IsNullOrEmpty(key)) return false;
            lock (CacheGate)
            {
                LruEntry entry;
                if (Cache.TryGetValue(key, out entry))
                {
                    if (entry.Node != null && entry.Node != LruOrder.First)
                    {
                        LruOrder.Remove(entry.Node);
                        LruOrder.AddFirst(entry.Node);
                    }
                    bmp = entry.Image;
                    return true;
                }
            }
            return false;
        }

        static void PutCached(string key, BitmapSource bmp)
        {
            if (string.IsNullOrEmpty(key) || bmp == null) return;
            lock (CacheGate)
            {
                LruEntry existing;
                if (Cache.TryGetValue(key, out existing))
                {
                    existing.Image = bmp;
                    if (existing.Node != LruOrder.First)
                    {
                        LruOrder.Remove(existing.Node);
                        LruOrder.AddFirst(existing.Node);
                    }
                    return;
                }
                while (Cache.Count >= MaxCacheEntries && LruOrder.Last != null)
                {
                    string oldest = LruOrder.Last.Value;
                    LruOrder.RemoveLast();
                    Cache.Remove(oldest);
                }
                var node = LruOrder.AddFirst(key);
                Cache[key] = new LruEntry { Key = key, Image = bmp, Node = node };
            }
        }

        /// <summary>Synchronous extraction (used by self-tests &amp; background workers).</summary>
        public static BitmapSource ResolveSync(AppIconRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Key)) return GetFallback(AppIconFallback.App);
            BitmapSource cached;
            if (TryGetCached(req.Key, out cached)) return cached;

            BitmapSource bmp = ExtractIconForRequest(req);
            if (bmp == null) bmp = GetFallback(req.Fallback);
            PutCached(req.Key, bmp);
            return bmp;
        }

        public static void QueueResolve(AppIconRequest req, Action<BitmapSource> onResolved)
        {
            if (req == null || string.IsNullOrEmpty(req.Key) || onResolved == null) return;
            EnsureWorkers();

            lock (QueueGate)
            {
                PendingJob job;
                if (InFlightJobs.TryGetValue(req.Key, out job))
                {
                    job.Callbacks.Add(onResolved);
                    return;
                }
                job = new PendingJob { Request = req };
                job.Callbacks.Add(onResolved);
                InFlightJobs[req.Key] = job;
                JobQueue.Enqueue(req.Key);
            }
            JobSignal.Release();
        }

        static void EnsureWorkers()
        {
            if (Interlocked.CompareExchange(ref _workersStarted, 1, 0) != 0) return;
            for (int i = 0; i < 2; i++)
            {
                var t = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "CleanPC-AppIcon-" + (i + 1)
                };
                t.Priority = ThreadPriority.BelowNormal;
                t.Start();
            }
        }

        static void WorkerLoop()
        {
            while (true)
            {
                try
                {
                    JobSignal.Wait();
                    string key;
                    if (!JobQueue.TryDequeue(out key)) continue;

                    PendingJob job;
                    lock (QueueGate)
                    {
                        if (!InFlightJobs.TryGetValue(key, out job)) continue;
                    }

                    BitmapSource bmp;
                    try { bmp = ResolveSync(job.Request); }
                    catch { bmp = GetFallback(job.Request.Fallback); }

                    List<Action<BitmapSource>> cbs;
                    lock (QueueGate)
                    {
                        InFlightJobs.Remove(key);
                        cbs = job.Callbacks;
                    }
                    if (bmp != null && cbs != null)
                    {
                        for (int i = 0; i < cbs.Count; i++)
                        {
                            try { cbs[i](bmp); } catch { }
                        }
                    }
                }
                catch { }
            }
        }

        // ---- Extraction pipeline ----

        static BitmapSource ExtractIconForRequest(AppIconRequest req)
        {
            // 1. Explicit DisplayIcon ("C:\app\app.exe,0" or "C:\app\icon.ico")
            if (!string.IsNullOrWhiteSpace(req.ExplicitIcon))
            {
                string fPath; int idx;
                if (ParseIconLocation(req.ExplicitIcon, out fPath, out idx))
                {
                    var bmp = LoadIconOrImageFromFile(fPath, idx);
                    if (bmp != null) return bmp;
                }
            }

            // 2. UWP/MSIX AppxManifest logo
            if (!string.IsNullOrWhiteSpace(req.AppxLocation))
            {
                var bmp = TryLoadAppxLogo(req.AppxLocation);
                if (bmp != null) return bmp;
            }

            // 3. Direct exe / shortcut / installer / ico path
            if (!string.IsNullOrWhiteSpace(req.ExePath))
            {
                string clean = ExpandClean(req.ExePath);
                if (!string.IsNullOrEmpty(clean) && File.Exists(clean))
                {
                    string ext = Path.GetExtension(clean) ?? "";
                    if (PerFileIconExts.Contains(ext) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        var bmp = LoadIconOrImageFromFile(clean, 0);
                        if (bmp != null) return bmp;
                    }
                }
            }

            // 4. Command line (Run keys / UninstallString)
            if (!string.IsNullOrWhiteSpace(req.Command))
            {
                string exe = ExtractExeFromCommand(req.Command);
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    var bmp = LoadIconOrImageFromFile(exe, 0);
                    if (bmp != null) return bmp;
                }
            }

            // 5. Name / keyword lookup against lazy in-memory AppIconRegistry (Uninstall + App Paths + Running + PATH tools)
            if (!string.IsNullOrWhiteSpace(req.AppNameHint))
            {
                var bmp = TryLookupRegisteredIcon(req.AppNameHint);
                if (bmp != null) return bmp;
            }

            // 6. Install / portable folder: try folder name match or top-level primary .exe inside folder (only for app rows, not generic dirs)
            if (!string.IsNullOrWhiteSpace(req.FolderPath) && !req.IsDir && Directory.Exists(req.FolderPath))
            {
                string leaf = Path.GetFileName(req.FolderPath.TrimEnd('\\'));
                if (!string.IsNullOrEmpty(leaf))
                {
                    var byLeaf = TryLookupRegisteredIcon(leaf);
                    if (byLeaf != null) return byLeaf;
                }
                string probeExe = FindPrimaryExeInFolder(req.FolderPath, leaf);
                if (!string.IsNullOrEmpty(probeExe))
                {
                    var bmp = LoadIconOrImageFromFile(probeExe, 0);
                    if (bmp != null) return bmp;
                }
            }

            // 7. Generic shell icon by extension (zero disk I/O via SHGFI_USEFILEATTRIBUTES)
            if (!req.IsDir && !string.IsNullOrWhiteSpace(req.Extension))
            {
                string ext = req.Extension.StartsWith(".") ? req.Extension : "." + req.Extension;
                var bmp = ExtractShellAttributeIcon("dummy" + ext, FILE_ATTRIBUTE_NORMAL);
                if (bmp != null) return bmp;
            }

            if (req.IsDir)
            {
                // Try matching folder name to known app icon first for Growing Folders / Leftovers
                if (!string.IsNullOrWhiteSpace(req.AppNameHint))
                {
                    var byHint = TryLookupRegisteredIcon(req.AppNameHint);
                    if (byHint != null) return byHint;
                }
                return GetFallback(AppIconFallback.Folder);
            }

            return GetFallback(req.Fallback);
        }

        // ---- Public parsing helpers (tested by SelfTestPhase7Index) ----

        public static bool ParseIconLocation(string raw, out string filePath, out int iconIndex)
        {
            filePath = "";
            iconIndex = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim();
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int close = s.IndexOf('"', 1);
                if (close > 1)
                {
                    filePath = s.Substring(1, close - 1).Trim();
                    string rest = s.Substring(close + 1).Trim();
                    if (rest.StartsWith(",", StringComparison.Ordinal))
                    {
                        int idx;
                        if (int.TryParse(rest.Substring(1).Trim(), out idx)) iconIndex = idx;
                    }
                }
                else
                {
                    filePath = s.Trim('"');
                }
            }
            else
            {
                int comma = s.LastIndexOf(',');
                if (comma > 0)
                {
                    string maybeIdx = s.Substring(comma + 1).Trim();
                    int idx;
                    if (int.TryParse(maybeIdx, out idx))
                    {
                        filePath = s.Substring(0, comma).Trim().Trim('"');
                        iconIndex = idx;
                    }
                    else
                    {
                        filePath = s.Trim('"');
                    }
                }
                else
                {
                    filePath = s.Trim('"');
                }
            }

            filePath = ExpandClean(filePath);
            return !string.IsNullOrEmpty(filePath);
        }

        public static string ExtractExeFromCommand(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return "";
            string s = Environment.ExpandEnvironmentVariables(cmd.Trim());

            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int close = s.IndexOf('"', 1);
                if (close > 1)
                    return s.Substring(1, close - 1).Trim();
                return s.Trim('"');
            }

            // Look for unquoted executable extension boundary (handles paths containing spaces like C:\Program Files\App\foo.exe --arg)
            string[] exts = { ".exe", ".lnk", ".cpl", ".msc", ".bat", ".cmd", ".scr" };
            int bestEnd = -1;
            foreach (var ext in exts)
            {
                int idx = 0;
                while (idx < s.Length)
                {
                    int found = s.IndexOf(ext, idx, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    int end = found + ext.Length;
                    if (end == s.Length || s[end] == ' ' || s[end] == '\t' || s[end] == '"')
                    {
                        if (bestEnd < 0 || end < bestEnd) bestEnd = end;
                        break;
                    }
                    idx = end;
                }
            }

            string candidate = bestEnd > 0 ? s.Substring(0, bestEnd).Trim() : s.Split(new[] { ' ', '\t' }, 2)[0].Trim();
            if (File.Exists(candidate)) return candidate;

            // Bare executable name -> resolve via PATH or App Paths
            if (candidate.IndexOf('\\') < 0 && candidate.IndexOf('/') < 0)
            {
                string viaPath = ResolveOnPath(candidate);
                if (!string.IsNullOrEmpty(viaPath)) return viaPath;
                if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    viaPath = ResolveOnPath(candidate + ".exe");
                    if (!string.IsNullOrEmpty(viaPath)) return viaPath;
                }
            }
            return candidate;
        }

        static string ResolveOnPath(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in pathEnv.Split(';'))
                {
                    string d = dir.Trim().Trim('"');
                    if (string.IsNullOrEmpty(d)) continue;
                    string full = Path.Combine(d, fileName);
                    if (File.Exists(full)) return full;
                }
            }
            catch { }
            return "";
        }

        static string ExpandClean(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')); }
            catch { return path.Trim().Trim('"'); }
        }

        // ---- Win32 / Image decoding helpers ----

        static BitmapSource LoadIconOrImageFromFile(string path, int iconIndex)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".ico")
                {
                    if (File.Exists(path))
                    {
                        var img = LoadBitmapFile(path);
                        if (img != null) return img;
                    }
                }

                // Shell resource specs like "shell32.dll,31"
                if (path.IndexOf('\\') < 0 && path.IndexOf('/') < 0)
                {
                    string sys = Path.Combine(Environment.SystemDirectory, path);
                    if (File.Exists(sys)) path = sys;
                }
                if (!File.Exists(path)) return null;

                if (iconIndex != 0 || ext == ".dll" || ext == ".exe")
                {
                    var bmp = ExtractIndexedIcon(path, iconIndex);
                    if (bmp != null) return bmp;
                }

                var shfi = new SHFILEINFO();
                IntPtr res = SHGetFileInfoW(path, 0, out shfi, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), SHGFI_ICON | SHGFI_SMALLICON);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try { return HIconToFrozenBitmap(shfi.hIcon); }
                    finally { DestroyIcon(shfi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        static BitmapSource ExtractIndexedIcon(string filePath, int index)
        {
            try
            {
                string p = filePath;
                if (p.IndexOf('\\') < 0 && p.IndexOf('/') < 0)
                    p = Path.Combine(Environment.SystemDirectory, p);
                if (!File.Exists(p)) return null;

                IntPtr[] large = new IntPtr[1];
                IntPtr[] small = new IntPtr[1];
                uint count = ExtractIconExW(p, index, large, small, 1);
                if (count > 0)
                {
                    try
                    {
                        IntPtr h = small[0] != IntPtr.Zero ? small[0] : large[0];
                        if (h != IntPtr.Zero) return HIconToFrozenBitmap(h);
                    }
                    finally
                    {
                        if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
                        if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                    }
                }
            }
            catch { }
            return null;
        }

        static BitmapSource ExtractShellAttributeIcon(string pseudoFileName, uint attrs)
        {
            try
            {
                var shfi = new SHFILEINFO();
                IntPtr res = SHGetFileInfoW(pseudoFileName, attrs, out shfi, (uint)Marshal.SizeOf(typeof(SHFILEINFO)),
                    SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try { return HIconToFrozenBitmap(shfi.hIcon); }
                    finally { DestroyIcon(shfi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        static BitmapSource HIconToFrozenBitmap(IntPtr hIcon)
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(DecodeSize, DecodeSize));
            if (src.CanFreeze) src.Freeze();
            return src;
        }

        static BitmapSource LoadBitmapFile(string path)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = DecodeSize;
                bi.UriSource = new Uri(path, UriKind.Absolute);
                bi.EndInit();
                if (bi.CanFreeze) bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        static BitmapSource CreatePlaceholder(byte r, byte g, byte b)
        {
            int stride = 16 * 4;
            byte[] px = new byte[stride * 16];
            for (int y = 2; y < 14; y++)
            {
                for (int x = 2; x < 14; x++)
                {
                    int o = y * stride + x * 4;
                    px[o] = b; px[o + 1] = g; px[o + 2] = r; px[o + 3] = 255;
                }
            }
            var bmp = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, px, stride);
            if (bmp.CanFreeze) bmp.Freeze();
            return bmp;
        }

        // ---- UWP / MSIX AppxManifest Logo resolver ----

        static BitmapSource TryLoadAppxLogo(string installLocation)
        {
            try
            {
                string manifest = Path.Combine(installLocation, "AppxManifest.xml");
                if (!File.Exists(manifest)) return null;

                var doc = XDocument.Load(manifest);
                var relPaths = new List<string>(3);
                foreach (var el in doc.Descendants())
                {
                    string ln = el.Name.LocalName;
                    if (ln == "VisualElements")
                    {
                        var a44 = el.Attribute("Square44x44Logo");
                        if (a44 != null && !string.IsNullOrWhiteSpace(a44.Value)) relPaths.Add(a44.Value);
                        var a150 = el.Attribute("Square150x150Logo");
                        if (a150 != null && !string.IsNullOrWhiteSpace(a150.Value)) relPaths.Add(a150.Value);
                    }
                    else if (ln == "Logo" && !string.IsNullOrWhiteSpace(el.Value))
                    {
                        relPaths.Add(el.Value.Trim());
                    }
                }

                string[] qualifiers = {
                    ".targetsize-24_altform-unplated",
                    ".targetsize-24",
                    ".targetsize-32_altform-unplated",
                    ".targetsize-32",
                    ".scale-100",
                    ".scale-125",
                    ".scale-150",
                    ".scale-200",
                    ""
                };

                foreach (var rel in relPaths)
                {
                    string full = Path.Combine(installLocation, rel.Replace('/', '\\'));
                    string dir = Path.GetDirectoryName(full);
                    string stem = Path.GetFileNameWithoutExtension(full);
                    string ext = Path.GetExtension(full);
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                    foreach (var q in qualifiers)
                    {
                        string cand = Path.Combine(dir, stem + q + ext);
                        if (File.Exists(cand))
                        {
                            var img = LoadBitmapFile(cand);
                            if (img != null) return img;
                        }
                    }

                    // Fallback wildcard match for any scale/targetsize variant
                    var any = Directory.EnumerateFiles(dir, stem + "*" + ext).FirstOrDefault();
                    if (!string.IsNullOrEmpty(any))
                    {
                        var img = LoadBitmapFile(any);
                        if (img != null) return img;
                    }
                }
            }
            catch { }
            return null;
        }

        // ---- Lazy in-memory AppIconRegistry ----

        static void EnsureRegistry()
        {
            lock (RegGate)
            {
                if (_regBuilt) return;
                _regBuilt = true;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                // Built-in Windows & shell icons for common cleanup targets
                map["recycle bin"] = "shell32.dll,31";
                map["windows"] = "shell32.dll,15";
                map["windows temp"] = "shell32.dll,15";
                map["windows update"] = "shell32.dll,15";
                map["delivery optimization"] = "shell32.dll,15";
                map["thumbnail"] = "imageres.dll,67";
                map["directx"] = "shell32.dll,15";
                map["temp"] = "shell32.dll,15";

                // Uninstall keys
                ReadUninstallIcons(RegistryHive.LocalMachine, RegistryView.Registry64, map);
                ReadUninstallIcons(RegistryHive.LocalMachine, RegistryView.Registry32, map);
                ReadUninstallIcons(RegistryHive.CurrentUser, RegistryView.Registry64, map);
                ReadUninstallIcons(RegistryHive.CurrentUser, RegistryView.Registry32, map);

                // App Paths
                ReadAppPaths(RegistryHive.LocalMachine, map);
                ReadAppPaths(RegistryHive.CurrentUser, map);

                // Running processes
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            string exe = ProcessGuard.ImagePath(p.Id);
                            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                            {
                                string n = p.ProcessName;
                                if (!string.IsNullOrEmpty(n) && !map.ContainsKey(n)) map[n] = exe;
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }

                // Common CLI/dev tools on PATH (maps pnpm/npm -> node, pip/uv -> python, cargo/rustup -> rust, etc.)
                var toolAliases = new[]
                {
                    new[] { "node", "node.exe", "npm", "pnpm", "yarn", "fnm", "npx" },
                    new[] { "python", "python.exe", "pip", "uv", "pytest", "ruff", "mypy" },
                    new[] { "git", "git.exe" },
                    new[] { "cargo", "cargo.exe", "rust", "rustup" },
                    new[] { "go", "go.exe", "golang" },
                    new[] { "dotnet", "dotnet.exe", "nuget" },
                    new[] { "code", "code.cmd", "vscode", "visual studio code" },
                    new[] { "bun", "bun.exe" },
                    new[] { "pwsh", "pwsh.exe", "powershell" }
                };
                foreach (var group in toolAliases)
                {
                    string found = ResolveOnPath(group[1]);
                    if (string.IsNullOrEmpty(found) && group[0] == "code")
                    {
                        string l = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        string codeExe = Path.Combine(l, @"Programs\Microsoft VS Code\Code.exe");
                        if (File.Exists(codeExe)) found = codeExe;
                    }
                    if (!string.IsNullOrEmpty(found))
                    {
                        for (int i = 0; i < group.Length; i++)
                        {
                            if (i == 1) continue;
                            if (!map.ContainsKey(group[i])) map[group[i]] = found;
                        }
                    }
                }

                // Build descending-length keyword pairs for fuzzy app/cache matching (e.g. "Google Chrome (cache)" -> chrome.exe)
                _nameToIcon = map;
                _keywordPairs = map
                    .Where(kv => kv.Key.Length >= 3)
                    .OrderByDescending(kv => kv.Key.Length)
                    .ToList();
            }
        }

        static void ReadUninstallIcons(RegistryHive hive, RegistryView view, Dictionary<string, string> map)
        {
            const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var un = root.OpenSubKey(keyPath, false))
                {
                    if (un == null) return;
                    foreach (var sn in un.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = un.OpenSubKey(sn, false))
                            {
                                if (k == null) continue;
                                string name = (k.GetValue("DisplayName") as string ?? "").Trim();
                                if (name.Length < 2) continue;
                                string icon = (k.GetValue("DisplayIcon") as string ?? "").Trim();
                                if (string.IsNullOrEmpty(icon))
                                {
                                    string loc = (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                                    if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                                        icon = FindPrimaryExeInFolder(loc, name);
                                }
                                if (string.IsNullOrEmpty(icon)) continue;
                                if (!map.ContainsKey(name)) map[name] = icon;
                                // Also index first word/token if distinctive (>=4 chars)
                                string clean = name.Split(new[] { ' ', '-', '(' }, 2)[0].Trim();
                                if (clean.Length >= 4 && !map.ContainsKey(clean)) map[clean] = icon;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static void ReadAppPaths(RegistryHive hive, Dictionary<string, string> map)
        {
            const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default))
                using (var ap = root.OpenSubKey(keyPath, false))
                {
                    if (ap == null) return;
                    foreach (var sn in ap.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = ap.OpenSubKey(sn, false))
                            {
                                if (k == null) continue;
                                string exe = ExpandClean(k.GetValue("") as string ?? "");
                                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) continue;
                                string stem = Path.GetFileNameWithoutExtension(sn);
                                if (!string.IsNullOrEmpty(stem) && stem.Length >= 3 && !map.ContainsKey(stem))
                                    map[stem] = exe;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static BitmapSource TryLookupRegisteredIcon(string nameHint)
        {
            EnsureRegistry();
            string clean = nameHint.Trim();
            string spec;
            lock (RegGate)
            {
                if (!_nameToIcon.TryGetValue(clean, out spec))
                {
                    string lower = clean.ToLowerInvariant();
                    // Strip trailing " (cache)" / " [C:]" / "-updater" noise
                    int pIdx = lower.IndexOf(" (", StringComparison.Ordinal);
                    if (pIdx > 2)
                    {
                        string baseName = clean.Substring(0, pIdx).Trim();
                        _nameToIcon.TryGetValue(baseName, out spec);
                    }
                    if (spec == null && lower.EndsWith("-updater", StringComparison.Ordinal))
                        _nameToIcon.TryGetValue(clean.Substring(0, clean.Length - 8), out spec);
                    if (spec == null)
                    {
                        for (int i = 0; i < _keywordPairs.Count; i++)
                        {
                            var kv = _keywordPairs[i];
                            if (lower.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                spec = kv.Value;
                                break;
                            }
                        }
                    }
                }
            }
            if (string.IsNullOrEmpty(spec)) return null;
            string fp; int idx;
            return ParseIconLocation(spec, out fp, out idx) ? LoadIconOrImageFromFile(fp, idx) : null;
        }

        static string FindPrimaryExeInFolder(string folderPath, string nameHint)
        {
            try
            {
                if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return "";
                string hint = (nameHint ?? "").ToLowerInvariant().Replace(" ", "");
                string first = "";
                foreach (var f in Directory.EnumerateFiles(folderPath, "*.exe"))
                {
                    string fn = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    if (fn.Contains("unins") || fn.Contains("update") || fn.Contains("crash") || fn.Contains("setup")) continue;
                    if (hint.Length >= 3 && fn.Replace(" ", "").Contains(hint)) return f;
                    if (first.Length == 0) first = f;
                }
                return first;
            }
            catch { return ""; }
        }
    }
}
