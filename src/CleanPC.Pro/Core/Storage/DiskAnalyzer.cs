using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    public class DiskNode : ObservableObject
    {
        string _fullPath;
        ItemExplanation _explanation;
        List<DiskNode> _children;

        internal VolumeIndex _index;
        internal int _entryIdx = -1;
        internal bool _childrenLoaded;

        public string Name { get; set; }

        public string FullPath
        {
            get
            {
                if (_fullPath != null) return _fullPath;
                if (_index != null && _entryIdx >= 0)
                {
                    _fullPath = _index.BuildPath(_entryIdx);
                    return _fullPath;
                }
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

        public List<DiskNode> Children
        {
            get
            {
                if (_index != null && IsDir && !_childrenLoaded)
                {
                    _childrenLoaded = true;
                    _children = DiskAnalyzer.MaterializeChildren(_index, this);
                }
                return _children;
            }
            set
            {
                _children = value;
                _childrenLoaded = true;
            }
        }

        internal bool HasLoadedChildren { get { return _children != null; } }
        internal List<DiskNode> LoadedChildrenUnsafe { get { return _children; } }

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
        public VolumeIndex Index { get; set; }
    }

    /// <summary>
    /// Fast disk space analyzer backed by the shared compact SoA VolumeIndex (direct NTFS MFT + live USN sync
    /// when elevated, or parallel Win32 FindFirstFileExW fallback). Materializes DiskNode proxies lazily only
    /// for viewed folders and search matches, cutting RAM ~72–85% and eliminating full-tree UI updates.
    /// </summary>
    public static class DiskAnalyzer
    {
        public static DiskScanResult ScanDriveOrFolder(string rootPath, IProgress<string> prog, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Root path cannot be empty.", "rootPath");

            string normalized = VolumeIndexCache.NormalizeRoot(rootPath);
            var index = VolumeIndexCache.GetOrBuild(normalized, false, prog, ct);
            return WrapIndex(index);
        }

        public static DiskScanResult ScanFolderFallback(string folderPath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be empty.", "folderPath");
            string normalized = VolumeIndexCache.NormalizeRoot(folderPath);
            var index = Win32IndexBuilder.Build(normalized, null, ct);
            return WrapIndex(index);
        }

        public static DiskScanResult WrapIndex(VolumeIndex index)
        {
            if (index == null) return null;
            var root = CreateProxy(index, index.RootIdx, null, true);
            string mode = index.ScanMode;
            if (index.IsUsnSynced && !string.IsNullOrEmpty(mode) && mode.IndexOf("USN", StringComparison.OrdinalIgnoreCase) < 0)
                mode += " • Live USN";

            return new DiskScanResult
            {
                Root = root,
                Extensions = index.Extensions ?? new List<ExtensionSummary>(),
                ScanMode = mode,
                ElapsedMs = index.ElapsedMs,
                TotalFiles = index.FileCount,
                TotalFolders = index.DirCount,
                HardlinkDedupedCount = index.HardlinkDedupedCount,
                Index = index
            };
        }

        internal static DiskNode CreateProxy(VolumeIndex index, int entryIdx, DiskNode parent, bool isRoot)
        {
            bool isDir = index.IsDir(entryIdx);
            byte cat = index.GetCategory(entryIdx);
            bool useAlloc = index.AllocSize[index.RootIdx] > 0;
            double rootBasis = useAlloc ? index.AllocSize[index.RootIdx] : index.LogicalSize[index.RootIdx];
            double parentBasis = parent != null ? (useAlloc ? parent.AllocatedBytes : parent.SizeBytes) : rootBasis;
            double w = useAlloc ? index.AllocSize[entryIdx] : index.LogicalSize[entryIdx];

            return new DiskNode
            {
                _index = index,
                _entryIdx = entryIdx,
                _childrenLoaded = !isDir,
                Name = isRoot ? index.RootPath : index.GetName(entryIdx),
                FullPath = isRoot ? index.RootPath : null,
                IsDir = isDir,
                SizeBytes = index.LogicalSize[entryIdx],
                AllocatedBytes = index.AllocSize[entryIdx],
                FileCount = isDir ? index.DirFileCount[entryIdx] : 0,
                FolderCount = isDir ? index.DirFolderCount[entryIdx] : 0,
                PercentOfDrive = isRoot ? (rootBasis > 0 ? 100.0 : 0.0) : (rootBasis > 0 ? Math.Min(100.0, w * 100.0 / rootBasis) : 0.0),
                PercentOfParent = isRoot ? (rootBasis > 0 ? 100.0 : 0.0) : (parentBasis > 0 ? Math.Min(100.0, w * 100.0 / parentBasis) : 0.0),
                Extension = isDir ? "" : index.GetExtension(entryIdx),
                Category = FileCategory.NameOf(cat),
                ColorHex = FileCategory.ColorOf(cat, isDir),
                LastModified = VolumeIndex.UnixSecToLocalDateTime(index.ModTimeSec[entryIdx]),
                Parent = parent
            };
        }

        internal static List<DiskNode> MaterializeChildren(VolumeIndex index, DiskNode parent)
        {
            var kids = new List<DiskNode>();
            if (index == null || parent == null || parent._entryIdx < 0) return kids;

            lock (index.SyncRoot)
            {
                int ch = index.FirstChild[parent._entryIdx];
                while (ch >= 0)
                {
                    if (!index.IsDeleted(ch))
                        kids.Add(CreateProxy(index, ch, parent, false));
                    ch = index.NextSibling[ch];
                }
            }

            kids.Sort((a, b) =>
            {
                int cmp = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                return cmp != 0 ? cmp : b.SizeBytes.CompareTo(a.SizeBytes);
            });
            return kids;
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
            if (root == null) return new List<DiskNode>();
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

            // Fast SoA path — scans 1M files in ~8–25 ms with zero DiskNode / FullPath allocs for non-matching files!
            if (root._index != null)
                return SearchIndex(root._index, root._entryIdx, pattern, matchFullPath, minBytes, modifiedBefore, maxResults);

            var results = new List<DiskNode>();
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
                return cmp != 0 ? cmp : b.SizeBytes.CompareTo(a.SizeBytes);
            });
            if (results.Count > maxResults) results.RemoveRange(maxResults, results.Count - maxResults);
            return results;
        }

        static List<DiskNode> SearchIndex(VolumeIndex index, int startIdx, string pattern, bool matchFullPath, long minBytes, DateTime? modifiedBefore, int maxResults)
        {
            var matched = new List<int>(Math.Min(maxResults * 4, 4096));
            uint modBeforeSec = modifiedBefore.HasValue ? VolumeIndex.DateTimeUtcToUnixSec(modifiedBefore.Value.ToUniversalTime()) : uint.MaxValue;
            int collectCap = Math.Max(maxResults * 20, 50000);

            lock (index.SyncRoot)
            {
                if (startIdx == index.RootIdx)
                {
                    // Single linear pass over compact primitive arrays!
                    int n = index.Count;
                    var flags = index.Flags;
                    var logical = index.LogicalSize;
                    var modSec = index.ModTimeSec;

                    for (int i = 0; i < n; i++)
                    {
                        byte f = flags[i];
                        if ((f & (byte)(VolumeEntryFlags.IsDir | VolumeEntryFlags.IsDeleted | VolumeEntryFlags.IsReparse)) != 0) continue;
                        if (logical[i] < minBytes) continue;
                        if (modifiedBefore.HasValue && (modSec[i] == 0 || modSec[i] >= modBeforeSec)) continue;
                        if (matchFullPath)
                        {
                            if (!MatchesWildcard(index.BuildPath(i), pattern)) continue;
                        }
                        else
                        {
                            if (!index.NameMatchesWildcard(i, pattern)) continue;
                        }
                        matched.Add(i);
                        if (matched.Count >= collectCap) break;
                    }
                }
                else
                {
                    var stack = new Stack<int>(128);
                    stack.Push(startIdx);
                    while (stack.Count > 0)
                    {
                        int d = stack.Pop();
                        int ch = index.FirstChild[d];
                        while (ch >= 0)
                        {
                            byte f = index.Flags[ch];
                            if ((f & (byte)VolumeEntryFlags.IsDeleted) == 0 && (f & (byte)VolumeEntryFlags.IsReparse) == 0)
                            {
                                if ((f & (byte)VolumeEntryFlags.IsDir) != 0) stack.Push(ch);
                                else if (index.LogicalSize[ch] >= minBytes &&
                                         (!modifiedBefore.HasValue || (index.ModTimeSec[ch] != 0 && index.ModTimeSec[ch] < modBeforeSec)))
                                {
                                    bool hit = matchFullPath
                                        ? MatchesWildcard(index.BuildPath(ch), pattern)
                                        : index.NameMatchesWildcard(ch, pattern);
                                    if (hit)
                                    {
                                        matched.Add(ch);
                                        if (matched.Count >= collectCap) break;
                                    }
                                }
                            }
                            ch = index.NextSibling[ch];
                        }
                        if (matched.Count >= collectCap) break;
                    }
                }

                matched.Sort((a, b) =>
                {
                    int cmp = index.AllocSize[b].CompareTo(index.AllocSize[a]);
                    return cmp != 0 ? cmp : index.LogicalSize[b].CompareTo(index.LogicalSize[a]);
                });
                if (matched.Count > maxResults) matched.RemoveRange(maxResults, matched.Count - maxResults);

                var nodes = new List<DiskNode>(matched.Count);
                for (int i = 0; i < matched.Count; i++)
                    nodes.Add(CreateProxy(index, matched[i], null, false));
                return nodes;
            }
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
                if (root._index != null)
                {
                    var index = root._index;
                    lock (index.SyncRoot)
                    {
                        bool useAlloc = index.AllocSize[index.RootIdx] > 0;
                        double rootBasis = useAlloc ? index.AllocSize[index.RootIdx] : index.LogicalSize[index.RootIdx];
                        var stack = new Stack<int>(256);
                        stack.Push(root._entryIdx);
                        while (stack.Count > 0)
                        {
                            if (maxRows > 0 && written >= maxRows) break;
                            int idx = stack.Pop();
                            if (index.IsDeleted(idx)) continue;
                            bool isDir = index.IsDir(idx);
                            long alloc = index.AllocSize[idx];
                            long logical = index.LogicalSize[idx];
                            double pct = rootBasis > 0 ? Math.Min(100.0, (useAlloc ? alloc : logical) * 100.0 / rootBasis) : 0.0;
                            DateTime dt = VolumeIndex.UnixSecToLocalDateTime(index.ModTimeSec[idx]);

                            sw.Write(Fmt.Csv(index.BuildPath(idx))); sw.Write(',');
                            sw.Write(Fmt.Csv(isDir ? "Folder" : "File")); sw.Write(',');
                            sw.Write(Fmt.Csv(isDir ? "" : index.GetExtension(idx))); sw.Write(',');
                            sw.Write(Fmt.Csv(FileCategory.NameOf(index.GetCategory(idx)))); sw.Write(',');
                            sw.Write(alloc); sw.Write(',');
                            sw.Write(Fmt.Csv(Fmt.Size(alloc))); sw.Write(',');
                            sw.Write(logical); sw.Write(',');
                            sw.Write(Fmt.Csv(Fmt.Size(logical))); sw.Write(',');
                            sw.Write(pct.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); sw.Write(',');
                            sw.Write(isDir ? index.DirFileCount[idx] : 1); sw.Write(',');
                            sw.WriteLine(Fmt.Csv(dt == DateTime.MinValue ? "—" : dt.ToString("yyyy-MM-dd")));
                            written++;

                            if (isDir && (!index.IsReparse(idx) || idx == index.RootIdx))
                            {
                                int ch = index.FirstChild[idx];
                                while (ch >= 0) { if (!index.IsDeleted(ch)) stack.Push(ch); ch = index.NextSibling[ch]; }
                            }
                        }
                    }
                    return;
                }

                var nodeStack = new Stack<DiskNode>(256);
                nodeStack.Push(root);
                while (nodeStack.Count > 0)
                {
                    if (maxRows > 0 && written >= maxRows) break;
                    var n = nodeStack.Pop();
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
                            nodeStack.Push(n.Children[i]);
                    }
                }
            }
        }

        /// <summary>O(depth) single-file removal update — updates VolumeIndex &amp; visible proxy chain only (never walks 1M nodes).</summary>
        public static void RemoveNodeFromTree(DiskNode root, DiskNode fileNode)
        {
            if (root == null || fileNode == null || fileNode.IsDir) return;

            if (root._index != null && fileNode._entryIdx >= 0)
            {
                var index = root._index;
                long dSize = fileNode.SizeBytes;
                long dAlloc = fileNode.AllocatedBytes;

                bool deleted = index.ApplySingleFileDelete(fileNode._entryIdx);
                if (!deleted) return;

                // Update ONLY the materialized ancestor proxy chain (O(depth) ~8 hops)
                var cur = fileNode.Parent;
                int guard = 0;
                bool useAlloc = index.AllocSize[index.RootIdx] > 0;
                double rootBasis = useAlloc ? index.AllocSize[index.RootIdx] : index.LogicalSize[index.RootIdx];

                if (cur != null && cur.HasLoadedChildren)
                    cur.LoadedChildrenUnsafe.Remove(fileNode);

                while (cur != null && guard++ < 512)
                {
                    if (cur._entryIdx >= 0)
                    {
                        cur.SizeBytes = index.LogicalSize[cur._entryIdx];
                        cur.AllocatedBytes = index.AllocSize[cur._entryIdx];
                        cur.FileCount = index.DirFileCount[cur._entryIdx];
                    }
                    else
                    {
                        cur.SizeBytes = Math.Max(0, cur.SizeBytes - dSize);
                        cur.AllocatedBytes = Math.Max(0, cur.AllocatedBytes - dAlloc);
                        cur.FileCount = Math.Max(0, cur.FileCount - 1);
                    }
                    double cw = useAlloc ? cur.AllocatedBytes : cur.SizeBytes;
                    cur.PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, cw * 100.0 / rootBasis) : 0.0;
                    cur.InvalidateExplanation();
                    cur.RaiseSizeProperties();
                    if (cur.HasLoadedChildren)
                    {
                        var kids = cur.LoadedChildrenUnsafe;
                        for (int i = 0; i < kids.Count; i++)
                        {
                            var k = kids[i];
                            double kw = useAlloc ? k.AllocatedBytes : k.SizeBytes;
                            k.PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, kw * 100.0 / rootBasis) : 0.0;
                            k.PercentOfParent = cw > 0 ? Math.Min(100.0, kw * 100.0 / cw) : 0.0;
                            k.RaiseSizeProperties();
                        }
                    }
                    cur = cur.Parent;
                }
                if (fileNode.Parent == null)
                {
                    root.SizeBytes = index.LogicalSize[index.RootIdx];
                    root.AllocatedBytes = index.AllocSize[index.RootIdx];
                    root.FileCount = index.DirFileCount[index.RootIdx];
                    root.RaiseSizeProperties();
                }
                return;
            }

            // Legacy non-index tree fallback
            var parent = fileNode.Parent;
            if (parent == null || parent.Children == null) return;
            if (!parent.Children.Remove(fileNode)) return;

            long ls = fileNode.SizeBytes;
            long la = fileNode.AllocatedBytes;
            var p = parent;
            int g = 0;
            while (p != null && g < 1024)
            {
                p.SizeBytes = Math.Max(0, p.SizeBytes - ls);
                p.AllocatedBytes = Math.Max(0, p.AllocatedBytes - la);
                p.FileCount = Math.Max(0, p.FileCount - 1);
                p.InvalidateExplanation();
                p = p.Parent;
                g++;
            }
            bool ua = root.AllocatedBytes > 0;
            double rb = ua ? root.AllocatedBytes : root.SizeBytes;
            var stack = new Stack<DiskNode>(128);
            stack.Push(root);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                double dw = ua ? d.AllocatedBytes : d.SizeBytes;
                d.PercentOfDrive = rb > 0 ? Math.Min(100.0, dw * 100.0 / rb) : 0.0;
                d.RaiseSizeProperties();
                if (d.Children == null) continue;
                for (int i = 0; i < d.Children.Count; i++)
                {
                    var ch = d.Children[i];
                    double cw = ua ? ch.AllocatedBytes : ch.SizeBytes;
                    ch.PercentOfDrive = rb > 0 ? Math.Min(100.0, cw * 100.0 / rb) : 0.0;
                    ch.PercentOfParent = dw > 0 ? Math.Min(100.0, cw * 100.0 / dw) : 0.0;
                    if (ch.IsDir) stack.Push(ch);
                    else ch.RaiseSizeProperties();
                }
            }
        }
    }
}
