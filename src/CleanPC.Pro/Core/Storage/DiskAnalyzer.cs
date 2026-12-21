using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    public class DiskNode : ObservableObject
    {
        string _fullPath;
        ItemExplanation _explanation;

        public string Name { get; set; }

        public string FullPath
        {
            get
            {
                if (_fullPath != null) return _fullPath;
                return BuildFullPath();
            }
            set { _fullPath = value; }
        }

        public bool IsDir { get; set; }
        public long SizeBytes { get; set; }
        public long AllocatedBytes { get; set; }
        public long FileCount { get; set; }
        public long FolderCount { get; set; }
        public double PercentOfParent { get; set; }
        public double PercentOfDrive { get; set; }
        public string Extension { get; set; }
        public string Category { get; set; }
        public string ColorHex { get; set; }
        public DateTime LastModified { get; set; }
        public DiskNode Parent { get; set; }
        public List<DiskNode> Children { get; set; }

        // Display helpers
        public string SizeText { get { return Fmt.Size(SizeBytes); } }
        public string AllocatedText { get { return Fmt.Size(AllocatedBytes); } }
        public string PercentText
        {
            get
            {
                if (PercentOfDrive > 0 && PercentOfDrive < 0.1) return "<0.1%";
                return PercentOfDrive.ToString("0.0") + "%";
            }
        }
        public string ModifiedText
        {
            get { return LastModified == DateTime.MinValue ? "—" : LastModified.ToString("yyyy-MM-dd"); }
        }
        public string FileCountText
        {
            get { return IsDir ? FileCount.ToString("N0") : "—"; }
        }
        public string ParentPath
        {
            get { return Parent != null ? Parent.FullPath : ""; }
        }

        public string RiskText
        {
            get
            {
                if (IsDir)
                {
                    string fp = FullPath;
                    if (string.IsNullOrEmpty(fp) || fp.Length <= 3) return "Protected";
                    string why;
                    return CleanGuard.CheckUserFile(fp, out why) ? "Info" : "Protected";
                }
                string fWhy;
                if (!CleanGuard.CheckUserFile(FullPath, out fWhy)) return "Protected";
                var exp = GetExplanation();
                if (string.Equals(exp.Badge, "Protected", StringComparison.OrdinalIgnoreCase)) return "Protected";
                if (string.Equals(exp.Badge, "Info", StringComparison.OrdinalIgnoreCase)) return "Info";
                return "Optional";
            }
        }

        // Hover card properties (lazy-computed so scanning 1M+ nodes stays fast and lean)
        public string TooltipTitle { get { return GetExplanation().Title; } }
        public string TooltipWhat { get { return GetExplanation().WhatItDoes; } }
        public string TooltipImpact { get { return GetExplanation().ImpactIfDeleted; } }
        public string TooltipRecommendation { get { return GetExplanation().Recommendation; } }
        public string TooltipPaths { get { return GetExplanation().PathPreview; } }

        internal void InvalidateExplanation()
        {
            _explanation = null;
        }

        internal void RaiseSizeProperties()
        {
            Raise("SizeBytes");
            Raise("AllocatedBytes");
            Raise("FileCount");
            Raise("FolderCount");
            Raise("PercentOfParent");
            Raise("PercentOfDrive");
            Raise("SizeText");
            Raise("AllocatedText");
            Raise("PercentText");
            Raise("FileCountText");
        }

        string BuildFullPath()
        {
            var parts = new List<string>(8);
            var cur = this;
            int guard = 0;
            while (cur != null && guard < 1024)
            {
                if (cur._fullPath != null)
                {
                    var sb = new StringBuilder(cur._fullPath);
                    for (int i = parts.Count - 1; i >= 0; i--)
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\\') sb.Append('\\');
                        sb.Append(parts[i]);
                    }
                    return sb.ToString();
                }
                parts.Add(cur.Name ?? "");
                cur = cur.Parent;
                guard++;
            }
            var fallback = new StringBuilder();
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                if (fallback.Length > 0 && fallback[fallback.Length - 1] != '\\') fallback.Append('\\');
                fallback.Append(parts[i]);
            }
            return fallback.ToString();
        }

        ItemExplanation GetExplanation()
        {
            if (_explanation != null) return _explanation;
            string fp = FullPath ?? "";
            if (IsDir)
            {
                string why;
                bool isProtected = fp.Length <= 3 || !CleanGuard.CheckUserFile(fp, out why);
                _explanation = new ItemExplanation
                {
                    Title = string.IsNullOrEmpty(Name) ? fp : Name,
                    Badge = isProtected ? "Protected" : "Info",
                    WhatItDoes = "Folder containing " + FileCount.ToString("N0") + " file(s) and " + FolderCount.ToString("N0") + " subfolder(s)." +
                                 (string.IsNullOrEmpty(Category) || Category == "Other" ? "" : " Largest share of space: " + Category + "."),
                    ImpactIfDeleted = isProtected
                        ? "Protected system or root location. Double-click to zoom inside and inspect what uses space."
                        : "Double-click to zoom inside. Individual user files can be sent to the Recycle Bin from the list or treemap.",
                    Recommendation = isProtected
                        ? "Inspect subfolders before making changes outside the app."
                        : "Zoom in to find large unused installers, archives, or media files.",
                    PathPreview = fp + "\nAllocated: " + Fmt.Size(AllocatedBytes) + "   Logical: " + Fmt.Size(SizeBytes) +
                                  "   (" + PercentText + " of scan)"
                };
            }
            else
            {
                try
                {
                    _explanation = ItemExplainer.ExplainFile(fp, SizeBytes, LastModified);
                }
                catch
                {
                    _explanation = new ItemExplanation
                    {
                        Title = Name ?? "",
                        Badge = "Optional",
                        WhatItDoes = "File located at " + fp + ".",
                        ImpactIfDeleted = "Sent to the Recycle Bin only (can be restored).",
                        Recommendation = "Review before recycling.",
                        PathPreview = fp
                    };
                }
                string why;
                if (!CleanGuard.CheckUserFile(fp, out why))
                {
                    _explanation.Badge = "Protected";
                    _explanation.Recommendation = "Protected (" + why + "). Cannot be recycled from Disk Analyzer.";
                }
                _explanation.PathPreview = fp + "\nAllocated: " + Fmt.Size(AllocatedBytes) + "   Logical: " + Fmt.Size(SizeBytes) +
                                           "   Modified: " + ModifiedText;
            }
            return _explanation;
        }
    }

    public class ExtensionSummary : ObservableObject
    {
        public string Extension { get; set; }
        public string Category { get; set; }
        public string ColorHex { get; set; }
        public long FileCount { get; set; }
        public long TotalBytes { get; set; }
        public long AllocatedBytes { get; set; }
        public double PercentOfDrive { get; set; }

        public string SizeText { get { return Fmt.Size(TotalBytes); } }
        public string AllocatedText { get { return Fmt.Size(AllocatedBytes); } }
        public string FileCountText { get { return FileCount.ToString("N0"); } }
        public string PercentText
        {
            get
            {
                if (PercentOfDrive > 0 && PercentOfDrive < 0.1) return "<0.1%";
                return PercentOfDrive.ToString("0.0") + "%";
            }
        }
    }

    public class DiskScanResult
    {
        public DiskNode Root { get; set; }
        public List<ExtensionSummary> Extensions { get; set; }
        public string ScanMode { get; set; }
        public long ElapsedMs { get; set; }
        public long TotalFiles { get; set; }
        public long TotalFolders { get; set; }
        public long HardlinkDedupedCount { get; set; }
    }

    /// <summary>
    /// Fast disk space analyzer with a direct read-only NTFS MFT reader (when elevated on a fixed NTFS drive root)
    /// and an automatic FindFirstFileExW fallback for folders, non-NTFS volumes, or standard-user runs.
    /// Zero unsafe code, zero third-party dependencies.
    /// </summary>
    public static class DiskAnalyzer
    {
        // ---- Category classification & muted theme-safe palette ----
        const string CatVideo = "Video";
        const string CatAudio = "Audio";
        const string CatImage = "Image";
        const string CatArchive = "Archive";
        const string CatDiskImage = "Disk Image";
        const string CatDatabase = "Database";
        const string CatExecutable = "Executable";
        const string CatCodeText = "Code/Text";
        const string CatCacheTemp = "Cache/Temp";
        const string CatOther = "Other";

        const string ColorVideo = "#4E79A7";
        const string ColorAudio = "#59A14F";
        const string ColorImage = "#9B6A94";
        const string ColorArchive = "#B8842E";
        const string ColorDiskImage = "#B05555";
        const string ColorDatabase = "#3A8282";
        const string ColorExecutable = "#6469A0";
        const string ColorCodeText = "#5D8772";
        const string ColorCacheTemp = "#947454";
        const string ColorOther = "#6B7280";
        const string ColorFolderDefault = "#4D6073";

        static readonly Dictionary<string, string[]> CategoryMap = BuildCategoryMap();

        static Dictionary<string, string[]> BuildCategoryMap()
        {
            var m = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string[]> add = (cat, hex, exts) =>
            {
                var pair = new[] { cat, hex };
                for (int i = 0; i < exts.Length; i++) m[exts[i]] = pair;
            };
            add(CatVideo, ColorVideo, new[] {
                ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".vob", ".3gp", ".ogv"
            });
            add(CatAudio, ColorAudio, new[] {
                ".mp3", ".wav", ".flac", ".aac", ".ogg", ".opus", ".m4a", ".wma", ".aiff", ".mid", ".midi", ".alac", ".ape"
            });
            add(CatImage, ColorImage, new[] {
                ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".svg", ".ico", ".psd", ".ai", ".raw", ".cr2", ".nef", ".dng", ".exr", ".tga", ".avif"
            });
            add(CatArchive, ColorArchive, new[] {
                ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst", ".cab", ".nupkg", ".vsix", ".crx", ".whl", ".jar", ".war", ".tgz", ".lz4", ".lzma", ".ace"
            });
            add(CatDiskImage, ColorDiskImage, new[] {
                ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".wim", ".esd", ".swm", ".dmg", ".bin", ".cue", ".nrg"
            });
            add(CatDatabase, ColorDatabase, new[] {
                ".db", ".sqlite", ".sqlite3", ".mdb", ".accdb", ".mdf", ".ldf", ".ndf", ".edb", ".vscdb", ".rdb", ".ibd", ".frm", ".db-wal", ".sqlite-wal", ".db-shm"
            });
            add(CatExecutable, ColorExecutable, new[] {
                ".exe", ".dll", ".sys", ".msi", ".msp", ".ocx", ".pyd", ".so", ".dylib", ".lib", ".obj", ".pdb", ".node", ".com", ".scr", ".drv", ".cpl", ".efi"
            });
            add(CatCodeText, ColorCodeText, new[] {
                ".cs", ".cpp", ".c", ".h", ".hpp", ".py", ".js", ".mjs", ".cjs", ".jsx", ".tsx", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf",
                ".md", ".txt", ".csv", ".tsv", ".html", ".htm", ".css", ".scss", ".less", ".sql", ".ps1", ".psm1", ".bat", ".cmd", ".sh", ".rs", ".go", ".java", ".kt",
                ".rb", ".php", ".xaml", ".csproj", ".sln", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".rtf", ".odt", ".ods", ".tex"
            });
            add(CatCacheTemp, ColorCacheTemp, new[] {
                ".tmp", ".temp", ".cache", ".bak", ".old", ".dmp", ".hdmp", ".mdmp", ".log", ".etl", ".evtx", ".chk", ".swp", ".part", ".crdownload", ".partial", ".orig", ".lock"
            });
            return m;
        }

        static void ClassifyExtension(string name, out string ext, out string category, out string colorHex)
        {
            ext = "";
            if (!string.IsNullOrEmpty(name))
            {
                int dot = name.LastIndexOf('.');
                if (dot > 0 && dot < name.Length - 1)
                {
                    int sep = name.LastIndexOf('\\');
                    if (dot > sep) ext = name.Substring(dot).ToLowerInvariant();
                }
            }
            string[] pair;
            if (ext.Length > 0 && CategoryMap.TryGetValue(ext, out pair))
            {
                category = pair[0];
                colorHex = pair[1];
            }
            else
            {
                category = CatOther;
                colorHex = ColorOther;
            }
        }

        static string GetCategoryColor(string category)
        {
            switch (category)
            {
                case CatVideo: return ColorVideo;
                case CatAudio: return ColorAudio;
                case CatImage: return ColorImage;
                case CatArchive: return ColorArchive;
                case CatDiskImage: return ColorDiskImage;
                case CatDatabase: return ColorDatabase;
                case CatExecutable: return ColorExecutable;
                case CatCodeText: return ColorCodeText;
                case CatCacheTemp: return ColorCacheTemp;
                default: return ColorFolderDefault;
            }
        }

        sealed class ExtAccum
        {
            public string Extension;
            public string Category;
            public string ColorHex;
            public long FileCount;
            public long TotalBytes;
            public long AllocatedBytes;
        }

        static ExtAccum GetExtAccum(Dictionary<string, ExtAccum> map, string ext, string category, string colorHex)
        {
            string key = string.IsNullOrEmpty(ext) ? "(no ext)" : ext;
            ExtAccum acc;
            if (!map.TryGetValue(key, out acc))
            {
                acc = new ExtAccum { Extension = key, Category = category, ColorHex = colorHex };
                map[key] = acc;
            }
            return acc;
        }

        // ---- Public API ----

        public static DiskScanResult ScanDriveOrFolder(string rootPath, IProgress<string> prog, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Root path cannot be empty.", "rootPath");

            string normalized = NormalizeRootPath(rootPath);
            if (IsDriveRoot(normalized) && AppInfo.IsAdmin)
            {
                char driveLetter = char.ToUpperInvariant(normalized[0]);
                if (IsFixedNtfsDrive(driveLetter))
                {
                    if (prog != null) prog.Report("Reading NTFS Master File Table on " + driveLetter + ": ...");
                    var mftRes = TryScanNtfsMft(driveLetter, prog, ct);
                    if (mftRes != null) return mftRes;
                    if (prog != null) prog.Report("MFT unavailable; falling back to fast Win32 scan on " + normalized + " ...");
                }
            }

            return ScanWin32Fast(normalized, 65536, prog, ct);
        }

        public static DiskScanResult ScanFolderFallback(string folderPath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be empty.", "folderPath");
            string normalized = NormalizeRootPath(folderPath);
            return ScanWin32Fast(normalized, 0, null, ct);
        }

        /// <summary>Case-insensitive wildcard match supporting '*' (0+ chars) and '?' (1 char). Zero regex overhead.</summary>
        public static bool MatchesWildcard(string text, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            if (text == null) return false;

            int ti = 0, pi = 0;
            int starIdx = -1;
            int matchIdx = 0;
            int tLen = text.Length;
            int pLen = pattern.Length;

            while (ti < tLen)
            {
                if (pi < pLen && (pattern[pi] == '?' || char.ToLowerInvariant(pattern[pi]) == char.ToLowerInvariant(text[ti])))
                {
                    ti++;
                    pi++;
                }
                else if (pi < pLen && pattern[pi] == '*')
                {
                    starIdx = pi;
                    matchIdx = ti;
                    pi++;
                }
                else if (starIdx != -1)
                {
                    pi = starIdx + 1;
                    matchIdx++;
                    ti = matchIdx;
                }
                else
                {
                    return false;
                }
            }

            while (pi < pLen && pattern[pi] == '*') pi++;
            return pi == pLen;
        }

        public static List<DiskNode> SearchFiles(DiskNode root, string wildcardOrQuery, long minBytes, DateTime? modifiedBefore, int maxResults)
        {
            var results = new List<DiskNode>();
            if (root == null) return results;
            if (maxResults <= 0) maxResults = 1000;

            string q = (wildcardOrQuery ?? "").Trim();
            bool matchFullPath = q.IndexOf('\\') >= 0 || q.IndexOf('/') >= 0;
            string pattern;
            if (string.IsNullOrEmpty(q))
                pattern = "*";
            else if (q.IndexOf('*') >= 0 || q.IndexOf('?') >= 0)
                pattern = matchFullPath ? q.Replace('/', '\\') : q;
            else
                pattern = "*" + (matchFullPath ? q.Replace('/', '\\') : q) + "*";

            int collectCap = Math.Max(maxResults * 20, 50000);
            var stack = new Stack<DiskNode>(256);
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node.IsDir)
                {
                    var kids = node.Children;
                    if (kids != null)
                    {
                        for (int i = kids.Count - 1; i >= 0; i--)
                            stack.Push(kids[i]);
                    }
                }
                else
                {
                    if (node.SizeBytes < minBytes) continue;
                    if (modifiedBefore.HasValue && (node.LastModified == DateTime.MinValue || node.LastModified >= modifiedBefore.Value)) continue;
                    string target = matchFullPath ? node.FullPath : node.Name;
                    if (!MatchesWildcard(target, pattern)) continue;
                    results.Add(node);
                    if (results.Count >= collectCap) break;
                }
            }

            results.Sort((a, b) =>
            {
                int cmp = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                if (cmp != 0) return cmp;
                return b.SizeBytes.CompareTo(a.SizeBytes);
            });

            if (results.Count > maxResults) results.RemoveRange(maxResults, results.Count - maxResults);
            return results;
        }

        public static void ExportCsv(string csvPath, DiskNode root, int maxRows)
        {
            if (string.IsNullOrWhiteSpace(csvPath)) throw new ArgumentException("CSV path cannot be empty.", "csvPath");
            if (root == null) throw new ArgumentNullException("root");

            string dir = Path.GetDirectoryName(csvPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            int written = 0;
            using (var sw = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
            {
                sw.WriteLine("Path,Type,Extension,Category,AllocatedBytes,AllocatedSize,LogicalBytes,LogicalSize,PercentOfDrive,Files,Modified");
                var stack = new Stack<DiskNode>(256);
                stack.Push(root);
                while (stack.Count > 0)
                {
                    if (maxRows > 0 && written >= maxRows) break;
                    var n = stack.Pop();
                    sw.Write(Fmt.Csv(n.FullPath)); sw.Write(',');
                    sw.Write(Fmt.Csv(n.IsDir ? "Folder" : "File")); sw.Write(',');
                    sw.Write(Fmt.Csv(n.IsDir ? "" : (n.Extension ?? ""))); sw.Write(',');
                    sw.Write(Fmt.Csv(n.Category ?? "")); sw.Write(',');
                    sw.Write(n.AllocatedBytes); sw.Write(',');
                    sw.Write(Fmt.Csv(n.AllocatedText)); sw.Write(',');
                    sw.Write(n.SizeBytes); sw.Write(',');
                    sw.Write(Fmt.Csv(n.SizeText)); sw.Write(',');
                    sw.Write(n.PercentOfDrive.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); sw.Write(',');
                    sw.Write(n.IsDir ? n.FileCount : 1); sw.Write(',');
                    sw.WriteLine(Fmt.Csv(n.ModifiedText));
                    written++;

                    if (n.IsDir && n.Children != null)
                    {
                        for (int i = n.Children.Count - 1; i >= 0; i--)
                            stack.Push(n.Children[i]);
                    }
                }
            }
        }

        // ---- Tree aggregation & finalization (shared by MFT and Win32 scanners, strictly iterative) ----

        static void FinalizeTreeAndExtensions(DiskNode root, List<DiskNode> dirsOrder, Dictionary<string, ExtAccum> extMap, out List<ExtensionSummary> extensions)
        {
            // Bottom-up pass using reverse BFS/DFS order
            var catTotals = new Dictionary<string, long>(12, StringComparer.Ordinal);
            for (int i = dirsOrder.Count - 1; i >= 0; i--)
            {
                var dir = dirsOrder[i];
                var kids = dir.Children;
                long sizeSum = 0, allocSum = 0, fileSum = 0, folderSum = 0;
                DateTime latest = dir.LastModified;
                catTotals.Clear();

                if (kids != null && kids.Count > 0)
                {
                    for (int k = 0; k < kids.Count; k++)
                    {
                        var ch = kids[k];
                        sizeSum += ch.SizeBytes;
                        allocSum += ch.AllocatedBytes;
                        if (ch.IsDir)
                        {
                            fileSum += ch.FileCount;
                            folderSum += 1 + ch.FolderCount;
                        }
                        else
                        {
                            fileSum += 1;
                        }
                        if (ch.LastModified > latest) latest = ch.LastModified;
                        string cat = ch.Category;
                        if (!string.IsNullOrEmpty(cat))
                        {
                            long prev;
                            catTotals.TryGetValue(cat, out prev);
                            long w = ch.AllocatedBytes > 0 ? ch.AllocatedBytes : ch.SizeBytes;
                            catTotals[cat] = prev + w;
                        }
                    }

                    kids.Sort((a, b) =>
                    {
                        int cmp = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                        if (cmp != 0) return cmp;
                        return b.SizeBytes.CompareTo(a.SizeBytes);
                    });
                }

                dir.SizeBytes = sizeSum;
                dir.AllocatedBytes = allocSum;
                dir.FileCount = fileSum;
                dir.FolderCount = folderSum;
                dir.LastModified = latest;

                string domCat = "";
                long domBytes = 0;
                foreach (var kv in catTotals)
                {
                    if (kv.Value > domBytes) { domBytes = kv.Value; domCat = kv.Key; }
                }
                dir.Category = string.IsNullOrEmpty(domCat) ? CatOther : domCat;
                dir.ColorHex = GetCategoryColor(dir.Category);
            }

            // Top-down percentage pass
            bool useAlloc = root.AllocatedBytes > 0;
            double rootBasis = useAlloc ? root.AllocatedBytes : root.SizeBytes;
            root.PercentOfDrive = rootBasis > 0 ? 100.0 : 0.0;
            root.PercentOfParent = rootBasis > 0 ? 100.0 : 0.0;

            for (int i = 0; i < dirsOrder.Count; i++)
            {
                var dir = dirsOrder[i];
                var kids = dir.Children;
                if (kids == null) continue;
                double parentBasis = useAlloc ? dir.AllocatedBytes : dir.SizeBytes;
                for (int k = 0; k < kids.Count; k++)
                {
                    var ch = kids[k];
                    double w = useAlloc ? ch.AllocatedBytes : ch.SizeBytes;
                    ch.PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, w * 100.0 / rootBasis) : 0.0;
                    ch.PercentOfParent = parentBasis > 0 ? Math.Min(100.0, w * 100.0 / parentBasis) : 0.0;
                }
            }

            extensions = new List<ExtensionSummary>(extMap.Count);
            foreach (var acc in extMap.Values)
            {
                double w = useAlloc ? acc.AllocatedBytes : acc.TotalBytes;
                extensions.Add(new ExtensionSummary
                {
                    Extension = acc.Extension,
                    Category = acc.Category,
                    ColorHex = acc.ColorHex,
                    FileCount = acc.FileCount,
                    TotalBytes = acc.TotalBytes,
                    AllocatedBytes = acc.AllocatedBytes,
                    PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, w * 100.0 / rootBasis) : 0.0
                });
            }
            extensions.Sort((a, b) =>
            {
                int cmp = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                if (cmp != 0) return cmp;
                return b.TotalBytes.CompareTo(a.TotalBytes);
            });
        }

        // Recomputes ancestor sizes & percentages cleanly after recycling a single file.
        public static void RemoveNodeFromTree(DiskNode root, DiskNode fileNode)
        {
            if (root == null || fileNode == null || fileNode.IsDir) return;
            var parent = fileNode.Parent;
            if (parent == null || parent.Children == null) return;
            if (!parent.Children.Remove(fileNode)) return;

            long dSize = fileNode.SizeBytes;
            long dAlloc = fileNode.AllocatedBytes;
            var cur = parent;
            int guard = 0;
            while (cur != null && guard < 1024)
            {
                cur.SizeBytes = Math.Max(0, cur.SizeBytes - dSize);
                cur.AllocatedBytes = Math.Max(0, cur.AllocatedBytes - dAlloc);
                cur.FileCount = Math.Max(0, cur.FileCount - 1);
                cur.InvalidateExplanation();
                cur = cur.Parent;
                guard++;
            }

            bool useAlloc = root.AllocatedBytes > 0;
            double rootBasis = useAlloc ? root.AllocatedBytes : root.SizeBytes;
            var stack = new Stack<DiskNode>(128);
            stack.Push(root);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                double dw = useAlloc ? d.AllocatedBytes : d.SizeBytes;
                d.PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, dw * 100.0 / rootBasis) : 0.0;
                d.RaiseSizeProperties();
                if (d.Children == null) continue;
                for (int i = 0; i < d.Children.Count; i++)
                {
                    var ch = d.Children[i];
                    double cw = useAlloc ? ch.AllocatedBytes : ch.SizeBytes;
                    ch.PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, cw * 100.0 / rootBasis) : 0.0;
                    ch.PercentOfParent = dw > 0 ? Math.Min(100.0, cw * 100.0 / dw) : 0.0;
                    if (ch.IsDir) stack.Push(ch);
                    else ch.RaiseSizeProperties();
                }
            }
        }

        // ---- Direct NTFS MFT Fast Reader ----

        const uint GENERIC_READ = 0x80000000;
        const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
        const uint OPEN_EXISTING = 3;
        const uint FILE_BEGIN = 0;
        const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;
        const uint FSCTL_GET_RETRIEVAL_POINTERS = 0x00090073;
        const int ERROR_MORE_DATA = 234;
        const int NTFS_USA_STRIDE = 512;
        static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode,
            byte[] lpInBuffer, int nInBufferSize, byte[] lpOutBuffer, int nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(IntPtr hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        struct MftExtent
        {
            public long Lcn;
            public long ClusterCount;
        }

        struct RawMftRecord
        {
            public ulong RecId;
            public ulong ParentId;
            public string Name;
            public long LogicalSize;
            public long AllocatedSize;
            public long LastModFileTime;
            public bool IsDir;
        }

        struct ExtDataPatch
        {
            public ulong BaseRecId;
            public long LogicalSize;
            public long AllocatedSize;
        }

        struct ExtNamePatch
        {
            public ulong BaseRecId;
            public ulong ParentId;
            public string Name;
            public byte Namespace;
        }

        static DiskScanResult TryScanNtfsMft(char driveLetter, IProgress<string> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            string volPath = @"\\.\" + driveLetter + ":";
            IntPtr hVol = CreateFileW(volPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hVol == INVALID_HANDLE || hVol == IntPtr.Zero)
            {
                Log.Write("DiskAnalyzer MFT: could not open " + volPath + " (err=" + Marshal.GetLastWin32Error() + ")");
                return null;
            }

            try
            {
                // 1. FSCTL_GET_NTFS_VOLUME_DATA (96 bytes)
                var volData = new byte[96];
                uint bytesRet;
                if (!DeviceIoControl(hVol, FSCTL_GET_NTFS_VOLUME_DATA, null, 0, volData, volData.Length, out bytesRet, IntPtr.Zero) || bytesRet < 96)
                {
                    Log.Write("DiskAnalyzer MFT: FSCTL_GET_NTFS_VOLUME_DATA failed (err=" + Marshal.GetLastWin32Error() + ")");
                    return null;
                }

                uint bytesPerSector = ReadU32(volData, 40);
                uint bytesPerCluster = ReadU32(volData, 44);
                uint recordSizeU = ReadU32(volData, 48);
                long mftValidDataLength = ReadI64(volData, 56);
                long mftStartLcn = ReadI64(volData, 64);

                if (bytesPerSector < 512 || bytesPerCluster < bytesPerSector || bytesPerCluster > (64 * 1024 * 1024))
                    return null;
                if (recordSizeU < 512 || recordSizeU > 65536 || (recordSizeU % bytesPerSector) != 0)
                    return null;
                if (mftValidDataLength < recordSizeU || mftStartLcn < 0)
                    return null;

                int recordSize = (int)recordSizeU;

                // 2. Get $MFT extents (FSCTL_GET_RETRIEVAL_POINTERS -> record 0 data runs -> contiguous fallback)
                var extents = GetMftExtents(driveLetter, hVol, mftStartLcn, bytesPerCluster, recordSize, mftValidDataLength);
                if (extents == null || extents.Count == 0) return null;

                // 3. Stream raw MFT records in ~1 MB aligned chunks
                int chunkBytes = 1024 * 1024;
                int align = (int)Math.Max((long)recordSize, Math.Min((long)bytesPerCluster, 16L * 1024 * 1024));
                if (chunkBytes < align) chunkBytes = align;
                chunkBytes = (chunkBytes / align) * align;
                if (chunkBytes <= 0) chunkBytes = recordSize;

                var buf = new byte[chunkBytes];
                int estimatedRecs = (int)Math.Min(mftValidDataLength / recordSize, 4000000L);
                var rawRecs = new List<RawMftRecord>(Math.Max(1024, Math.Min(estimatedRecs / 2 + 1024, 2000000)));
                var recToIdx = new Dictionary<ulong, int>(Math.Max(1024, Math.Min(estimatedRecs / 2 + 1024, 2000000)));
                var extDataPatches = new List<ExtDataPatch>();
                var extNamePatches = new List<ExtNamePatch>();

                long hardlinkDeduped = 0;
                long validFileHeaders = 0;
                ulong curRecId = 0;
                long bytesProcessed = 0;
                long lastReport = 0;

                for (int ei = 0; ei < extents.Count && bytesProcessed < mftValidDataLength; ei++)
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = extents[ei];
                    if (ext.ClusterCount <= 0) continue;

                    long extBytes = ext.ClusterCount * (long)bytesPerCluster;
                    if (ext.Lcn < 0)
                    {
                        // Sparse extent in $MFT
                        long skip = Math.Min(extBytes, mftValidDataLength - bytesProcessed);
                        curRecId += (ulong)(skip / recordSize);
                        bytesProcessed += skip;
                        continue;
                    }

                    long diskOffset = ext.Lcn * (long)bytesPerCluster;
                    long remainingInExtent = Math.Min(extBytes, mftValidDataLength - bytesProcessed);
                    // Round up to sector/record multiple if needed
                    long alignMask = bytesPerSector - 1;
                    long readRemaining = (remainingInExtent + alignMask) & ~alignMask;

                    while (readRemaining > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        int toRead = (int)Math.Min(readRemaining, chunkBytes);
                        if (toRead < recordSize) break;
                        // Ensure multiple of sector size (chunkBytes and readRemaining are aligned)
                        toRead = (toRead / (int)bytesPerSector) * (int)bytesPerSector;

                        long newPos;
                        if (!SetFilePointerEx(hVol, diskOffset, out newPos, FILE_BEGIN))
                            return null;

                        uint actuallyRead;
                        if (!ReadFile(hVol, buf, (uint)toRead, out actuallyRead, IntPtr.Zero) || actuallyRead == 0)
                        {
                            // Bail out if the very beginning failed; otherwise continue
                            if (validFileHeaders == 0) return null;
                            break;
                        }

                        int recsInChunk = (int)(actuallyRead / (uint)recordSize);
                        for (int r = 0; r < recsInChunk; r++)
                        {
                            int off = r * recordSize;
                            ulong thisId = curRecId++;
                            if (bytesProcessed >= mftValidDataLength) break;
                            bytesProcessed += recordSize;

                            if (!ValidateAndFixupRecord(buf, off, recordSize)) continue;
                            validFileHeaders++;

                            ushort flags = ReadU16(buf, off + 22);
                            if ((flags & 0x01) == 0) continue; // Not in use
                            bool isDir = (flags & 0x02) != 0;

                            // Skip NTFS reserved metadata records except root directory (5)
                            if (thisId < 16 && thisId != 5) continue;

                            ulong baseRef = ReadU64(buf, off + 32) & 0x0000FFFFFFFFFFFFUL;
                            int linkExtras;
                            ParsedMftAttrs pa;
                            if (!ParseRecordAttributes(buf, off, recordSize, out pa, out linkExtras))
                                continue;

                            if (baseRef != 0)
                            {
                                if (pa.HasUnnamedData && pa.LowestVcn == 0)
                                    extDataPatches.Add(new ExtDataPatch { BaseRecId = baseRef, LogicalSize = pa.DataLogical, AllocatedSize = pa.DataAllocated });
                                if (pa.HasName)
                                    extNamePatches.Add(new ExtNamePatch { BaseRecId = baseRef, ParentId = pa.ParentId, Name = pa.Name, Namespace = pa.NameSpace });
                                continue;
                            }

                            if (thisId == 5)
                            {
                                pa.Name = driveLetter + ":";
                                pa.ParentId = 5;
                                pa.HasName = true;
                                isDir = true;
                            }
                            if (!pa.HasName) continue;

                            if (!isDir && linkExtras > 0) hardlinkDeduped += linkExtras;

                            var rec = new RawMftRecord
                            {
                                RecId = thisId,
                                ParentId = pa.ParentId,
                                Name = pa.Name,
                                LogicalSize = isDir ? 0 : pa.DataLogical,
                                AllocatedSize = isDir ? 0 : pa.DataAllocated,
                                LastModFileTime = pa.HasStdModTime ? pa.StdModTime : pa.NameModTime,
                                IsDir = isDir
                            };
                            recToIdx[thisId] = rawRecs.Count;
                            rawRecs.Add(rec);
                        }

                        diskOffset += actuallyRead;
                        readRemaining -= actuallyRead;

                        if (prog != null && (bytesProcessed - lastReport >= 32L * 1024 * 1024))
                        {
                            lastReport = bytesProcessed;
                            int pct = (int)Math.Min(99, bytesProcessed * 100 / Math.Max(1L, mftValidDataLength));
                            prog.Report(string.Format("Reading NTFS MFT on {0}: {1}% ({2:N0} entries)...", driveLetter, pct, rawRecs.Count));
                        }
                    }
                }

                if (validFileHeaders == 0 || !recToIdx.ContainsKey(5))
                    return null;

                // Apply extension record patches
                for (int i = 0; i < extDataPatches.Count; i++)
                {
                    var p = extDataPatches[i];
                    int idx;
                    if (recToIdx.TryGetValue(p.BaseRecId, out idx))
                    {
                        var r = rawRecs[idx];
                        if (!r.IsDir && (p.LogicalSize > r.LogicalSize || p.AllocatedSize > r.AllocatedSize))
                        {
                            r.LogicalSize = p.LogicalSize;
                            r.AllocatedSize = p.AllocatedSize;
                            rawRecs[idx] = r;
                        }
                    }
                }
                for (int i = 0; i < extNamePatches.Count; i++)
                {
                    var p = extNamePatches[i];
                    int idx;
                    if (recToIdx.TryGetValue(p.BaseRecId, out idx))
                    {
                        var r = rawRecs[idx];
                        if (string.IsNullOrEmpty(r.Name) && !string.IsNullOrEmpty(p.Name))
                        {
                            r.Name = p.Name;
                            r.ParentId = p.ParentId;
                            rawRecs[idx] = r;
                        }
                    }
                }

                ct.ThrowIfCancellationRequested();
                if (prog != null) prog.Report("Building folder tree for " + driveLetter + @":\ ...");

                // 4. Build DiskNode tree iteratively from root record 5
                var nodes = new DiskNode[rawRecs.Count];
                var extMap = new Dictionary<string, ExtAccum>(256, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < rawRecs.Count; i++)
                {
                    var r = rawRecs[i];
                    var dt = FileTimeToLocalDateTime(r.LastModFileTime);
                    if (r.IsDir)
                    {
                        nodes[i] = new DiskNode
                        {
                            Name = r.Name,
                            IsDir = true,
                            LastModified = dt,
                            Category = CatOther,
                            ColorHex = ColorFolderDefault
                        };
                    }
                    else
                    {
                        string ext, cat, hex;
                        ClassifyExtension(r.Name, out ext, out cat, out hex);
                        nodes[i] = new DiskNode
                        {
                            Name = r.Name,
                            IsDir = false,
                            SizeBytes = r.LogicalSize,
                            AllocatedBytes = r.AllocatedSize,
                            LastModified = dt,
                            Extension = ext,
                            Category = cat,
                            ColorHex = hex
                        };
                    }
                }

                int rootIdx = recToIdx[5];
                var rootNode = nodes[rootIdx];
                rootNode.Name = driveLetter + @":\";
                rootNode.FullPath = driveLetter + @":\";

                for (int i = 0; i < rawRecs.Count; i++)
                {
                    if (i == rootIdx) continue;
                    var r = rawRecs[i];
                    int pIdx;
                    if (!recToIdx.TryGetValue(r.ParentId, out pIdx)) continue;
                    if (pIdx == i) continue;
                    var parent = nodes[pIdx];
                    if (!parent.IsDir) continue;
                    var child = nodes[i];
                    child.Parent = parent;
                    if (parent.Children == null) parent.Children = new List<DiskNode>(4);
                    parent.Children.Add(child);
                }

                // Walk reachable nodes from root to avoid orphan cycles (e.g. $Extend or deleted subtrees)
                var dirsOrder = new List<DiskNode>(Math.Max(64, rawRecs.Count / 8));
                var queue = new Queue<DiskNode>(256);
                var visitedDirs = new HashSet<DiskNode>();
                visitedDirs.Add(rootNode);
                queue.Enqueue(rootNode);
                long totalFiles = 0;
                long totalFolders = 0;

                while (queue.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var d = queue.Dequeue();
                    if (d != rootNode && d.Parent != null)
                    {
                        // Cache FullPath on directories only (saves hundreds of MBs vs caching on every file)
                        string pFull = d.Parent.FullPath;
                        d.FullPath = (pFull.EndsWith("\\") ? pFull : pFull + "\\") + d.Name;
                    }
                    dirsOrder.Add(d);
                    var kids = d.Children;
                    if (kids == null) continue;
                    for (int k = 0; k < kids.Count; k++)
                    {
                        var ch = kids[k];
                        if (ch.IsDir)
                        {
                            if (visitedDirs.Add(ch))
                            {
                                totalFolders++;
                                queue.Enqueue(ch);
                            }
                        }
                        else
                        {
                            totalFiles++;
                            var acc = GetExtAccum(extMap, ch.Extension, ch.Category, ch.ColorHex);
                            acc.FileCount++;
                            acc.TotalBytes += ch.SizeBytes;
                            acc.AllocatedBytes += ch.AllocatedBytes;
                        }
                    }
                }

                List<ExtensionSummary> extList;
                FinalizeTreeAndExtensions(rootNode, dirsOrder, extMap, out extList);

                sw.Stop();
                return new DiskScanResult
                {
                    Root = rootNode,
                    Extensions = extList,
                    ScanMode = "NTFS MFT",
                    ElapsedMs = sw.ElapsedMilliseconds,
                    TotalFiles = totalFiles,
                    TotalFolders = totalFolders,
                    HardlinkDedupedCount = hardlinkDeduped
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Error("DiskAnalyzer TryScanNtfsMft", e);
                return null;
            }
            finally
            {
                CloseHandle(hVol);
            }
        }

        static List<MftExtent> GetMftExtents(char driveLetter, IntPtr hVol, long mftStartLcn, uint bytesPerCluster, int recordSize, long mftValidDataLength)
        {
            // Method A: FSCTL_GET_RETRIEVAL_POINTERS on \\.\C:\$MFT
            var list = TryGetRetrievalPointers(@"\\.\" + driveLetter + @":\$MFT");
            if (list != null && list.Count > 0) return list;

            // Method B: Parse $MFT record 0's non-resident unnamed $DATA attribute runlist directly from raw volume
            list = TryReadMftRecord0Extents(hVol, mftStartLcn, bytesPerCluster, recordSize);
            if (list != null && list.Count > 0) return list;

            // Method C: Single contiguous extent fallback
            long totalClusters = (mftValidDataLength + bytesPerCluster - 1) / bytesPerCluster;
            if (totalClusters > 0 && mftStartLcn >= 0)
                return new List<MftExtent> { new MftExtent { Lcn = mftStartLcn, ClusterCount = totalClusters } };

            return null;
        }

        static List<MftExtent> TryGetRetrievalPointers(string mftPath)
        {
            IntPtr hMft = CreateFileW(mftPath, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hMft == INVALID_HANDLE || hMft == IntPtr.Zero) return null;
            try
            {
                var result = new List<MftExtent>();
                var inBuf = new byte[8];
                var outBuf = new byte[64 * 1024];
                long startVcn = 0;

                for (int iter = 0; iter < 1024; iter++)
                {
                    WriteI64(inBuf, 0, startVcn);
                    uint ret;
                    bool ok = DeviceIoControl(hMft, FSCTL_GET_RETRIEVAL_POINTERS, inBuf, inBuf.Length, outBuf, outBuf.Length, out ret, IntPtr.Zero);
                    int err = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && err != ERROR_MORE_DATA) return null;
                    if (ret < 16) return null;

                    uint count = ReadU32(outBuf, 0);
                    long curVcn = ReadI64(outBuf, 8);
                    int pos = 16;
                    for (uint i = 0; i < count && pos + 16 <= ret; i++)
                    {
                        long nextVcn = ReadI64(outBuf, pos);
                        long lcn = ReadI64(outBuf, pos + 8);
                        pos += 16;
                        long clusters = nextVcn - curVcn;
                        if (clusters > 0)
                            result.Add(new MftExtent { Lcn = lcn, ClusterCount = clusters });
                        curVcn = nextVcn;
                    }
                    if (ok) break;
                    startVcn = curVcn;
                }
                return result.Count > 0 ? result : null;
            }
            catch { return null; }
            finally { CloseHandle(hMft); }
        }

        static List<MftExtent> TryReadMftRecord0Extents(IntPtr hVol, long mftStartLcn, uint bytesPerCluster, int recordSize)
        {
            try
            {
                var buf = new byte[recordSize];
                long off = mftStartLcn * (long)bytesPerCluster;
                long newPos;
                if (!SetFilePointerEx(hVol, off, out newPos, FILE_BEGIN)) return null;
                uint read;
                if (!ReadFile(hVol, buf, (uint)recordSize, out read, IntPtr.Zero) || read < recordSize) return null;
                if (!ValidateAndFixupRecord(buf, 0, recordSize)) return null;

                int firstAttr = ReadU16(buf, 20);
                int pos = firstAttr;
                while (pos + 8 <= recordSize)
                {
                    uint attrType = ReadU32(buf, pos);
                    if (attrType == 0xFFFFFFFF) break;
                    uint attrLen = ReadU32(buf, pos + 4);
                    if (attrLen < 16 || (long)pos + attrLen > recordSize) break;
                    byte nonRes = buf[pos + 8];
                    byte nameLen = buf[pos + 9];
                    if (attrType == 0x80 && nameLen == 0 && nonRes != 0 && pos + 40 <= pos + attrLen)
                    {
                        int runOff = ReadU16(buf, pos + 32);
                        int p = pos + runOff;
                        int end = pos + (int)attrLen;
                        long curLcn = 0;
                        var extents = new List<MftExtent>();
                        while (p < end)
                        {
                            byte hdr = buf[p++];
                            if (hdr == 0) break;
                            int lenBytes = hdr & 0x0F;
                            int offBytes = (hdr >> 4) & 0x0F;
                            if (lenBytes == 0 || lenBytes > 8 || offBytes > 8 || p + lenBytes + offBytes > end) break;
                            long count = (long)ReadUnsignedLE(buf, p, lenBytes);
                            p += lenBytes;
                            if (offBytes == 0)
                            {
                                if (count > 0) extents.Add(new MftExtent { Lcn = -1, ClusterCount = count });
                            }
                            else
                            {
                                curLcn += ReadSignedLE(buf, p, offBytes);
                                p += offBytes;
                                if (count > 0) extents.Add(new MftExtent { Lcn = curLcn, ClusterCount = count });
                            }
                        }
                        return extents.Count > 0 ? extents : null;
                    }
                    pos += (int)attrLen;
                }
            }
            catch { }
            return null;
        }

        static bool ValidateAndFixupRecord(byte[] buf, int offset, int recordSize)
        {
            if (offset + 48 > buf.Length) return false;
            if (buf[offset] != (byte)'F' || buf[offset + 1] != (byte)'I' || buf[offset + 2] != (byte)'L' || buf[offset + 3] != (byte)'E')
                return false;

            ushort usaOffset = ReadU16(buf, offset + 4);
            ushort usaCount = ReadU16(buf, offset + 6);
            int maxSectors = recordSize / NTFS_USA_STRIDE;
            if (usaCount < 2 || usaOffset < 42 || usaOffset + usaCount * 2 > recordSize || usaCount - 1 > maxSectors)
                return false;

            ushort usn = ReadU16(buf, offset + usaOffset);
            for (int i = 1; i < usaCount; i++)
            {
                int fixPos = offset + i * NTFS_USA_STRIDE - 2;
                if (ReadU16(buf, fixPos) != usn) return false;
                int srcPos = offset + usaOffset + i * 2;
                buf[fixPos] = buf[srcPos];
                buf[fixPos + 1] = buf[srcPos + 1];
            }
            return true;
        }

        struct ParsedMftAttrs
        {
            public bool HasName;
            public ulong ParentId;
            public string Name;
            public byte NameSpace;
            public long NameModTime;
            public bool HasStdModTime;
            public long StdModTime;
            public bool HasUnnamedData;
            public long LowestVcn;
            public long DataLogical;
            public long DataAllocated;
        }

        static int NamespaceRank(byte ns)
        {
            // Prefer Win32&DOS (3) and Win32 (1) over POSIX (0), and DOS 8.3 (2) last
            switch (ns)
            {
                case 3: return 4;
                case 1: return 3;
                case 0: return 2;
                default: return 1;
            }
        }

        static bool ParseRecordAttributes(byte[] buf, int offset, int recordSize, out ParsedMftAttrs pa, out int hardlinkExtras)
        {
            pa = new ParsedMftAttrs();
            hardlinkExtras = 0;

            ushort firstAttr = ReadU16(buf, offset + 20);
            int recEnd = offset + recordSize;
            int pos = offset + firstAttr;
            if (firstAttr < 42 || pos >= recEnd) return false;

            int bestRank = 0;
            int nonDosNames = 0;

            while (pos + 8 <= recEnd)
            {
                uint attrType = ReadU32(buf, pos);
                if (attrType == 0xFFFFFFFF) break;
                uint attrLen = ReadU32(buf, pos + 4);
                if (attrLen < 16 || (long)pos + attrLen > recEnd) break;

                byte nonResident = buf[pos + 8];
                byte nameLen = buf[pos + 9];
                int attrEnd = pos + (int)attrLen;

                if (attrType == 0x10 && nonResident == 0 && pos + 24 <= attrEnd) // $STANDARD_INFORMATION
                {
                    uint cLen = ReadU32(buf, pos + 16);
                    ushort cOff = ReadU16(buf, pos + 20);
                    int sp = pos + cOff;
                    if (cLen >= 16 && sp + 16 <= attrEnd)
                    {
                        pa.StdModTime = ReadI64(buf, sp + 8);
                        pa.HasStdModTime = true;
                    }
                }
                else if (attrType == 0x30 && nonResident == 0 && pos + 24 <= attrEnd) // $FILE_NAME
                {
                    uint cLen = ReadU32(buf, pos + 16);
                    ushort cOff = ReadU16(buf, pos + 20);
                    int fp = pos + cOff;
                    if (cLen >= 66 && fp + 66 <= attrEnd)
                    {
                        byte fnLen = buf[fp + 64];
                        byte ns = buf[fp + 65];
                        if (fp + 66 + fnLen * 2 <= attrEnd)
                        {
                            if (ns != 2) nonDosNames++;
                            int rank = NamespaceRank(ns);
                            if (!pa.HasName || rank > bestRank)
                            {
                                pa.HasName = true;
                                bestRank = rank;
                                pa.NameSpace = ns;
                                pa.ParentId = ReadU64(buf, fp) & 0x0000FFFFFFFFFFFFUL;
                                pa.NameModTime = ReadI64(buf, fp + 16);
                                pa.Name = Encoding.Unicode.GetString(buf, fp + 66, fnLen * 2);
                            }
                        }
                    }
                }
                else if (attrType == 0x80 && nameLen == 0) // Unnamed default $DATA stream
                {
                    if (nonResident == 0)
                    {
                        if (pos + 24 <= attrEnd)
                        {
                            pa.HasUnnamedData = true;
                            pa.LowestVcn = 0;
                            pa.DataLogical = ReadU32(buf, pos + 16);
                            pa.DataAllocated = 0; // Resident in MFT record
                        }
                    }
                    else
                    {
                        if (pos + 56 <= attrEnd)
                        {
                            long lowestVcn = ReadI64(buf, pos + 16);
                            if (lowestVcn == 0)
                            {
                                ushort attrFlags = ReadU16(buf, pos + 12);
                                long alloc = ReadI64(buf, pos + 40);
                                long data = ReadI64(buf, pos + 48);
                                if (alloc < 0) alloc = 0;
                                if (data < 0) data = 0;
                                // Compressed (0x0001) or Sparse (0x8000) stream stores true allocated bytes at +64
                                if ((attrFlags & 0x8001) != 0 && pos + 72 <= attrEnd)
                                {
                                    long comp = ReadI64(buf, pos + 64);
                                    if (comp >= 0 && (alloc == 0 || comp <= alloc)) alloc = comp;
                                }
                                pa.HasUnnamedData = true;
                                pa.LowestVcn = 0;
                                pa.DataLogical = data;
                                pa.DataAllocated = alloc;
                            }
                        }
                    }
                }

                pos = attrEnd;
            }

            if (nonDosNames > 1) hardlinkExtras = nonDosNames - 1;
            return true;
        }

        // ---- Fast Win32 FindFirstFileExW Fallback ----

        const int FindExInfoBasic = 1;
        const int FindExSearchNameMatch = 0;
        const int FIND_FIRST_EX_LARGE_FETCH = 2;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x200;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const uint FILE_ATTRIBUTE_COMPRESSED = 0x800;

        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public FILETIME ftCreationTime;
            public FILETIME ftLastAccessTime;
            public FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData,
            int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

        static DiskScanResult ScanWin32Fast(string normalizedRoot, long hardlinkMinBytes, IProgress<string> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            if (!Directory.Exists(normalizedRoot))
                throw new DirectoryNotFoundException("Folder not found: " + normalizedRoot);

            string rootName = IsDriveRoot(normalizedRoot) ? normalizedRoot : Path.GetFileName(normalizedRoot.TrimEnd('\\'));
            if (string.IsNullOrEmpty(rootName)) rootName = normalizedRoot;

            var rootNode = new DiskNode
            {
                Name = rootName,
                FullPath = normalizedRoot,
                IsDir = true,
                Category = CatOther,
                ColorHex = ColorFolderDefault
            };

            var stack = new Stack<DiskNode>(256);
            var dirsOrder = new List<DiskNode>(1024);
            var extMap = new Dictionary<string, ExtAccum>(256, StringComparer.OrdinalIgnoreCase);
            var seenInodes = new HashSet<string>(StringComparer.Ordinal);
            stack.Push(rootNode);

            long totalFiles = 0;
            long totalFolders = 0;
            long hardlinkDeduped = 0;
            long lastReport = 0;

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var curDir = stack.Pop();
                dirsOrder.Add(curDir);
                string curPath = curDir.FullPath;

                bool hotspotDir = curPath.IndexOf(@"\WinSxS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  curPath.IndexOf(@"\pnpm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  curPath.IndexOf(@"\uv\", StringComparison.OrdinalIgnoreCase) >= 0;

                string searchPattern = Native.ToLongPath(curPath.TrimEnd('\\') + @"\*");
                WIN32_FIND_DATAW fd;
                IntPtr hFind = FindFirstFileExW(searchPattern, FindExInfoBasic, out fd, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                if (hFind == INVALID_HANDLE || hFind == IntPtr.Zero) continue;

                try
                {
                    do
                    {
                        string name = fd.cFileName;
                        if (string.IsNullOrEmpty(name) || name == "." || name == "..") continue;
                        uint attrs = fd.dwFileAttributes;
                        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) continue;

                        if ((attrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            if (string.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string childPath = (curPath.EndsWith("\\") ? curPath : curPath + "\\") + name;
                            var sub = new DiskNode
                            {
                                Name = name,
                                FullPath = childPath,
                                IsDir = true,
                                LastModified = FileTimeToLocalDateTime(((long)fd.ftLastWriteTime.dwHighDateTime << 32) | fd.ftLastWriteTime.dwLowDateTime),
                                Parent = curDir,
                                Category = CatOther,
                                ColorHex = ColorFolderDefault
                            };
                            if (curDir.Children == null) curDir.Children = new List<DiskNode>(8);
                            curDir.Children.Add(sub);
                            totalFolders++;
                            stack.Push(sub);
                        }
                        else
                        {
                            long logical = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                            long alloc = logical;
                            string childPath = (curPath.EndsWith("\\") ? curPath : curPath + "\\") + name;

                            if ((attrs & (FILE_ATTRIBUTE_COMPRESSED | FILE_ATTRIBUTE_SPARSE_FILE)) != 0)
                            {
                                uint hi;
                                uint lo = GetCompressedFileSizeW(Native.ToLongPath(childPath), out hi);
                                if (!(lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0))
                                    alloc = ((long)hi << 32) | lo;
                            }

                            if (logical >= hardlinkMinBytes || hotspotDir)
                            {
                                var link = Native.GetFileLinkInfo(childPath);
                                if (link.Valid && link.LinkCount > 1)
                                {
                                    string key = link.VolumeSerial.ToString("X8") + ":" + link.FileIndex.ToString("X16");
                                    if (!seenInodes.Add(key))
                                    {
                                        alloc = 0;
                                        hardlinkDeduped++;
                                    }
                                }
                            }

                            string ext, cat, hex;
                            ClassifyExtension(name, out ext, out cat, out hex);
                            var fNode = new DiskNode
                            {
                                Name = name,
                                IsDir = false,
                                SizeBytes = logical,
                                AllocatedBytes = alloc,
                                LastModified = FileTimeToLocalDateTime(((long)fd.ftLastWriteTime.dwHighDateTime << 32) | fd.ftLastWriteTime.dwLowDateTime),
                                Extension = ext,
                                Category = cat,
                                ColorHex = hex,
                                Parent = curDir
                            };
                            if (curDir.Children == null) curDir.Children = new List<DiskNode>(8);
                            curDir.Children.Add(fNode);
                            totalFiles++;

                            var acc = GetExtAccum(extMap, ext, cat, hex);
                            acc.FileCount++;
                            acc.TotalBytes += logical;
                            acc.AllocatedBytes += alloc;
                        }
                    } while (FindNextFileW(hFind, out fd));
                }
                finally
                {
                    FindClose(hFind);
                }

                if (prog != null && (totalFiles - lastReport >= 10000))
                {
                    lastReport = totalFiles;
                    prog.Report(string.Format("Scanning {0} ({1:N0} files)...", Fmt.Mid(curPath, 54), totalFiles));
                }
            }

            List<ExtensionSummary> extList;
            FinalizeTreeAndExtensions(rootNode, dirsOrder, extMap, out extList);

            sw.Stop();
            return new DiskScanResult
            {
                Root = rootNode,
                Extensions = extList,
                ScanMode = "Fast Win32 Scan",
                ElapsedMs = sw.ElapsedMilliseconds,
                TotalFiles = totalFiles,
                TotalFolders = totalFolders,
                HardlinkDedupedCount = hardlinkDeduped
            };
        }

        // ---- Small helpers ----

        static string NormalizeRootPath(string p)
        {
            string s = p.Trim().Replace('/', '\\');
            if (s.Length == 2 && s[1] == ':') return char.ToUpperInvariant(s[0]) + @":\";
            if (s.Length == 3 && s[1] == ':' && s[2] == '\\') return char.ToUpperInvariant(s[0]) + @":\";
            try { s = Path.GetFullPath(s).TrimEnd('\\'); } catch { s = s.TrimEnd('\\'); }
            if (s.Length == 2 && s[1] == ':') return s + "\\";
            return s;
        }

        static bool IsDriveRoot(string p)
        {
            return p != null && p.Length == 3 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z')) && p[1] == ':' && p[2] == '\\';
        }

        static bool IsFixedNtfsDrive(char letter)
        {
            try
            {
                var di = new DriveInfo(letter.ToString());
                return di.IsReady && di.DriveType == DriveType.Fixed &&
                       string.Equals(di.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static DateTime FileTimeToLocalDateTime(long ft)
        {
            if (ft <= 0 || ft > 2650467743999999999L) return DateTime.MinValue;
            try { return DateTime.FromFileTime(ft); }
            catch { return DateTime.MinValue; }
        }

        static ushort ReadU16(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        static ulong ReadU64(byte[] b, int o)
        {
            uint lo = ReadU32(b, o);
            uint hi = ReadU32(b, o + 4);
            return ((ulong)hi << 32) | lo;
        }

        static long ReadI64(byte[] b, int o)
        {
            return unchecked((long)ReadU64(b, o));
        }

        static void WriteI64(byte[] b, int o, long v)
        {
            ulong u = unchecked((ulong)v);
            for (int i = 0; i < 8; i++)
                b[o + i] = (byte)((u >> (i * 8)) & 0xFF);
        }

        static ulong ReadUnsignedLE(byte[] b, int o, int len)
        {
            ulong v = 0;
            for (int i = 0; i < len; i++)
                v |= ((ulong)b[o + i]) << (i * 8);
            return v;
        }

        static long ReadSignedLE(byte[] b, int o, int len)
        {
            ulong v = ReadUnsignedLE(b, o, len);
            if (len > 0 && len < 8 && (b[o + len - 1] & 0x80) != 0)
            {
                ulong mask = ~((1UL << (len * 8)) - 1UL);
                v |= mask;
            }
            return unchecked((long)v);
        }
    }
}
