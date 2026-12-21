using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanPC.Pro
{
    public class EmptyOrShortcutItem : ObservableObject, ITickable
    {
        bool _isChecked;
        public bool IsChecked { get { return _isChecked; } set { Set(ref _isChecked, value); } }
        public string Kind { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string TargetPath { get; set; }
        public string Reason { get; set; }
        public string RiskText { get; set; }

        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }

        public EmptyOrShortcutItem()
        {
            Kind = "";
            Name = "";
            Path = "";
            TargetPath = "";
            Reason = "";
            RiskText = "Review";
            TooltipTitle = "";
            TooltipWhat = "";
            TooltipImpact = "";
            TooltipRecommendation = "";
            TooltipPaths = "";
        }
    }

    /// <summary>
    /// Detects empty folders (bottom-up) and broken .lnk shortcuts.
    /// Every item starts unchecked and cleanup moves items to the Recycle Bin ONLY.
    /// </summary>
    public static class EmptyAndShortcutScanner
    {
        static readonly HashSet<string> SkipDirSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "program files", "program files (x86)", "programdata", "appdata",
            "$recycle.bin", "system volume information", ".git", "node_modules", ".venv",
            "bin", "obj", "cleanpc-pro", "cleanpc-pro-data"
        };

        sealed class DirNode
        {
            public string FullPath;
            public string NormPath;
            public DirNode Parent;
            public bool HasNonEmptyContent;
            public int PendingChildren;
            public int DirectSubdirCount;
        }

        public static List<EmptyOrShortcutItem> ScanEmptyDirs(string rootPath, CancellationToken ct)
        {
            var results = new List<EmptyOrShortcutItem>();
            if (string.IsNullOrWhiteSpace(rootPath)) return results;

            string rootOpen = NormalizeForIo(rootPath);
            string rootNorm = NormalizeForCompare(rootPath);
            if (rootOpen == null || rootNorm == null) return results;

            var warm = VolumeIndexCache.TryGetWarmForPath(rootNorm);
            if (warm != null)
            {
                var fast = TryScanEmptyDirsFromIndex(warm, rootNorm, ct);
                if (fast != null) return fast;
            }

            try
            {
                var rootInfo = new DirectoryInfo(rootOpen);
                if (!rootInfo.Exists || CleanGuard.IsReparse(rootInfo)) return results;
            }
            catch { return results; }

            var allNodes = new List<DirNode>();
            var stack = new Stack<DirNode>();
            var rootNode = new DirNode { FullPath = rootOpen, NormPath = rootNorm };
            stack.Push(rootNode);

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var node = stack.Pop();
                allNodes.Add(node);

                DirectoryInfo di;
                try
                {
                    di = new DirectoryInfo(node.FullPath);
                    if (!di.Exists || CleanGuard.IsReparse(di))
                    {
                        node.HasNonEmptyContent = true;
                        continue;
                    }
                }
                catch
                {
                    node.HasNonEmptyContent = true;
                    continue;
                }

                // Single-pass directory enumeration (replaces separate EnumerateFiles + EnumerateDirectories)
                IEnumerable<FileSystemInfo> entries;
                try { entries = di.EnumerateFileSystemInfos(); }
                catch
                {
                    node.HasNonEmptyContent = true;
                    continue;
                }

                int subDirCount = 0;
                try
                {
                    foreach (var entry in entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((entry.Attributes & FileAttributes.Directory) == 0)
                        {
                            node.HasNonEmptyContent = true;
                            continue;
                        }
                        subDirCount++;
                        bool skipSub = false;
                        try
                        {
                            if (CleanGuard.IsReparse(entry)) skipSub = true;
                            else if (ShouldSkipDir(entry.FullName)) skipSub = true;
                        }
                        catch { skipSub = true; }

                        if (skipSub)
                        {
                            node.HasNonEmptyContent = true;
                            continue;
                        }

                        var child = new DirNode
                        {
                            FullPath = entry.FullName,
                            NormPath = NormalizeForCompare(entry.FullName),
                            Parent = node
                        };
                        node.PendingChildren++;
                        stack.Push(child);
                    }
                }
                catch
                {
                    node.HasNonEmptyContent = true;
                }
                node.DirectSubdirCount = subDirCount;
            }

            // Bottom-up propagation: deepest directories first.
            for (int i = allNodes.Count - 1; i >= 0; i--)
            {
                ct.ThrowIfCancellationRequested();
                var n = allNodes[i];
                bool isEmpty = !n.HasNonEmptyContent && n.PendingChildren == 0;
                if (n.Parent != null)
                {
                    n.Parent.PendingChildren--;
                    if (!isEmpty) n.Parent.HasNonEmptyContent = true;
                }

                if (!isEmpty) continue;
                if (string.Equals(n.NormPath, rootNorm, StringComparison.OrdinalIgnoreCase)) continue;
                if (n.NormPath.Length <= 3) continue;
                if (ShouldSkipDir(n.NormPath)) continue;

                string leaf = Path.GetFileName(n.NormPath);
                bool onlyEmptySubs = n.DirectSubdirCount > 0;
                string reason = onlyEmptySubs
                    ? "Contains only empty subfolder(s)"
                    : "No files or subfolders";

                results.Add(new EmptyOrShortcutItem
                {
                    IsChecked = false,
                    Kind = "Empty Folder",
                    Name = string.IsNullOrEmpty(leaf) ? n.NormPath : leaf,
                    Path = n.NormPath,
                    TargetPath = "—",
                    Reason = reason,
                    RiskText = "Review",
                    TooltipTitle = (string.IsNullOrEmpty(leaf) ? n.NormPath : leaf) + " (Empty Folder)",
                    TooltipWhat = onlyEmptySubs
                        ? "Folder containing no files — only empty subfolder(s) underneath it."
                        : "Completely empty directory with no files or subfolders inside.",
                    TooltipImpact = "Moved to the Recycle Bin only (never permanently deleted). Some apps expect empty placeholder folders and will recreate them if needed.",
                    TooltipRecommendation = onlyEmptySubs
                        ? "Review before ticking. If removing parent + children, keep both checked; children are recycled first so each folder is re-verified empty."
                        : "Review before ticking. Safe to recycle if left behind by an old project or uninstalled tool.",
                    TooltipPaths = n.NormPath
                });
            }

            // Deepest first so child folders are always listed and recycled before parent folders.
            return results.OrderByDescending(r => r.Path.Length).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static List<EmptyOrShortcutItem> TryScanEmptyDirsFromIndex(VolumeIndex idx, string rootNorm, CancellationToken ct)
        {
            var results = new List<EmptyOrShortcutItem>();
            lock (idx.SyncRoot)
            {
                int rootEntry = idx.ResolvePathToIndex(rootNorm);
                if (rootEntry < 0 || !idx.IsDir(rootEntry) || idx.IsReparse(rootEntry)) return null;

                var order = new List<int>(256);
                var hasNonEmpty = new Dictionary<int, bool>(256);
                var directSubdirs = new Dictionary<int, int>(256);
                var stack = new Stack<int>(128);
                stack.Push(rootEntry);

                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int d = stack.Pop();
                    order.Add(d);
                    bool nonEmpty = false;
                    int subCount = 0;

                    int ch = idx.FirstChild[d];
                    while (ch >= 0)
                    {
                        if (!idx.IsDeleted(ch))
                        {
                            if (!idx.IsDir(ch))
                            {
                                nonEmpty = true;
                            }
                            else
                            {
                                subCount++;
                                if (idx.IsReparse(ch) || ShouldSkipDir(idx.BuildPath(ch)))
                                    nonEmpty = true;
                                else
                                    stack.Push(ch);
                            }
                        }
                        ch = idx.NextSibling[ch];
                    }
                    if (idx.DirAliasMap != null && idx.DirAliasMap.ContainsKey(d)) nonEmpty = true;
                    hasNonEmpty[d] = nonEmpty;
                    directSubdirs[d] = subCount;
                }

                for (int i = order.Count - 1; i >= 0; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    int d = order[i];
                    bool isNonEmpty = hasNonEmpty[d];
                    if (d != rootEntry && isNonEmpty)
                    {
                        int p = idx.ParentIdx[d];
                        if (hasNonEmpty.ContainsKey(p)) hasNonEmpty[p] = true;
                    }
                    if (isNonEmpty || d == rootEntry) continue;
                    string norm = NormalizeForCompare(idx.BuildPath(d));
                    if (string.IsNullOrEmpty(norm) || norm.Length <= 3 || ShouldSkipDir(norm)) continue;

                    string leaf = Path.GetFileName(norm);
                    bool onlyEmptySubs = directSubdirs[d] > 0;
                    results.Add(new EmptyOrShortcutItem
                    {
                        IsChecked = false,
                        Kind = "Empty Folder",
                        Name = string.IsNullOrEmpty(leaf) ? norm : leaf,
                        Path = norm,
                        TargetPath = "—",
                        Reason = onlyEmptySubs ? "Contains only empty subfolder(s)" : "No files or subfolders",
                        RiskText = "Review",
                        TooltipTitle = (string.IsNullOrEmpty(leaf) ? norm : leaf) + " (Empty Folder)",
                        TooltipWhat = onlyEmptySubs
                            ? "Folder containing no files — only empty subfolder(s) underneath it."
                            : "Completely empty directory with no files or subfolders inside.",
                        TooltipImpact = "Moved to the Recycle Bin only (never permanently deleted). Some apps expect empty placeholder folders and will recreate them if needed.",
                        TooltipRecommendation = onlyEmptySubs
                            ? "Review before ticking. If removing parent + children, keep both checked; children are recycled first so each folder is re-verified empty."
                            : "Review before ticking. Safe to recycle if left behind by an old project or uninstalled tool.",
                        TooltipPaths = norm
                    });
                }
            }
            return results.OrderByDescending(r => r.Path.Length).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static List<EmptyOrShortcutItem> ScanBrokenShortcuts(IEnumerable<string> extraRoots, CancellationToken ct)
        {
            var results = new List<EmptyOrShortcutItem>();
            var standardRoots = GetStandardShortcutRoots();
            var allRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string r in standardRoots)
            {
                if (!string.IsNullOrWhiteSpace(r)) allRoots.Add(r);
            }
            if (extraRoots != null)
            {
                foreach (string r in extraRoots)
                {
                    if (!string.IsNullOrWhiteSpace(r)) allRoots.Add(r);
                }
            }

            var readyFixed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length >= 2)
                            readyFixed.Add(d.Name.Substring(0, 2));
                    }
                    catch { }
                }
            }
            catch { }

            Type shellType = null;
            object shell = null;
            try
            {
                shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return results;
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return results;

                var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string root in allRoots)
                {
                    ct.ThrowIfCancellationRequested();
                    string rootOpen = NormalizeForIo(root);
                    if (rootOpen == null || !Directory.Exists(rootOpen)) continue;

                    var dirStack = new Stack<string>();
                    dirStack.Push(rootOpen);
                    while (dirStack.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        string cur = dirStack.Pop();
                        DirectoryInfo di;
                        try
                        {
                            di = new DirectoryInfo(cur);
                            if (!di.Exists || CleanGuard.IsReparse(di)) continue;
                        }
                        catch { continue; }

                        try
                        {
                            foreach (var fi in di.EnumerateFiles("*.lnk"))
                            {
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    if (CleanGuard.IsReparse(fi)) continue;
                                    string linkPath = Path.GetFullPath(fi.FullName);
                                    if (!seenLinks.Add(linkPath)) continue;
                                    if (CleanGuard.IsExcluded(linkPath)) continue;

                                    string brokenTarget = CheckBrokenTarget(shell, shellType, linkPath, readyFixed);
                                    if (brokenTarget == null) continue;

                                    bool inAllowedShell = IsUnderAnyRoot(linkPath, standardRoots);
                                    string reason = inAllowedShell
                                        ? "Target missing on ready fixed drive"
                                        : "Target missing (outside standard shell folders — protected by guard)";

                                    results.Add(new EmptyOrShortcutItem
                                    {
                                        IsChecked = false,
                                        Kind = "Broken Shortcut",
                                        Name = fi.Name,
                                        Path = linkPath,
                                        TargetPath = brokenTarget,
                                        Reason = reason,
                                        RiskText = "Review",
                                        TooltipTitle = fi.Name + " (Broken Shortcut)",
                                        TooltipWhat = "Windows .lnk shortcut whose target path no longer exists on a ready fixed local drive.",
                                        TooltipImpact = "Moves only the .lnk shortcut file to the Recycle Bin. Never touches the target location.",
                                        TooltipRecommendation = inAllowedShell
                                            ? "Review and tick if the app was uninstalled or moved."
                                            : "LeftoverGuard only allows recycling shortcuts inside Desktop, Start Menu, SendTo, or Taskbar pinned folders.",
                                        TooltipPaths = "Shortcut: " + linkPath + "\nMissing target: " + brokenTarget
                                    });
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
                                        dirStack.Push(sub.FullName);
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Log.Error("ScanBrokenShortcuts", e);
            }
            finally
            {
                if (shell != null)
                {
                    try { Marshal.FinalReleaseComObject(shell); } catch { }
                }
            }

            return results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string CheckBrokenTarget(object shell, Type shellType, string lnkPath, HashSet<string> readyFixed)
        {
            object sc = null;
            try
            {
                sc = shellType.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null, shell, new object[] { lnkPath });
                if (sc == null) return null;

                object rawTargetObj = sc.GetType().InvokeMember("TargetPath",
                    System.Reflection.BindingFlags.GetProperty,
                    null, sc, null);
                string rawTarget = rawTargetObj as string;
                if (string.IsNullOrWhiteSpace(rawTarget)) return null;

                string target = Environment.ExpandEnvironmentVariables(rawTarget.Trim().Trim('"'));
                if (string.IsNullOrWhiteSpace(target)) return null;

                // Skip UNC / network paths.
                if (target.StartsWith(@"\\")) return null;

                // Require local drive path.
                if (target.Length < 3 || !char.IsLetter(target[0]) || target[1] != ':' || target[2] != '\\')
                    return null;

                // Skip MSI advertised shortcuts referencing Windows\Installer.
                if (target.IndexOf(@"\Windows\Installer\", StringComparison.OrdinalIgnoreCase) >= 0)
                    return null;

                // Skip unmounted / removable / network drives.
                string driveColon = target.Substring(0, 2);
                if (!readyFixed.Contains(driveColon)) return null;

                if (File.Exists(target) || Directory.Exists(target)) return null;
                return target;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (sc != null)
                {
                    try { Marshal.FinalReleaseComObject(sc); } catch { }
                }
            }
        }

        public static void RecycleSelected(IEnumerable<EmptyOrShortcutItem> selected, out int recycled, out List<string> errors)
        {
            recycled = 0;
            errors = new List<string>();
            if (selected == null) return;

            var items = selected.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Path)).ToList();
            var shortcuts = items.Where(x => string.Equals(x.Kind, "Broken Shortcut", StringComparison.OrdinalIgnoreCase)).ToList();
            var folders = items
                .Where(x => string.Equals(x.Kind, "Empty Folder", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Path.TrimEnd('\\').Length)
                .ToList();

            foreach (var s in shortcuts)
            {
                string err;
                if (LeftoverGuard.RecycleShortcutSafe(s.Path, out err))
                {
                    recycled++;
                    Log.Write("EMPTY/SHORTCUT recycled shortcut: " + s.Path);
                }
                else
                {
                    errors.Add(s.Path + ": " + err);
                }
            }

            foreach (var f in folders)
            {
                string p = NormalizeForCompare(f.Path);
                if (p == null || p.Length <= 3)
                {
                    errors.Add(f.Path + ": BLOCKED: invalid or drive root path");
                    continue;
                }

                string why;
                if (!CleanGuard.CheckUserFile(p, out why))
                {
                    errors.Add(p + ": BLOCKED: " + why);
                    continue;
                }

                try
                {
                    if (!Directory.Exists(p))
                    {
                        errors.Add(p + ": folder no longer exists");
                        continue;
                    }
                    if (CleanGuard.IsReparse(new DirectoryInfo(p)))
                    {
                        errors.Add(p + ": BLOCKED: reparse point is not allowed");
                        continue;
                    }
                    // Immediately re-verify directory is truly empty before sending to Recycle Bin.
                    string[] entries = Directory.GetFileSystemEntries(p);
                    if (entries.Length != 0)
                    {
                        errors.Add(p + ": skipped (folder is no longer empty)");
                        continue;
                    }
                }
                catch (Exception e)
                {
                    errors.Add(p + ": BLOCKED: " + e.Message);
                    continue;
                }

                string rc = Native.RecyclePath(p);
                if (rc == null)
                {
                    recycled++;
                    Log.Write("EMPTY/SHORTCUT recycled empty folder: " + p);
                }
                else
                {
                    errors.Add(p + ": " + rc);
                }
            }
        }

        static string[] GetStandardShortcutRoots()
        {
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.SendTo),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
            };
        }

        static bool IsUnderAnyRoot(string path, IEnumerable<string> roots)
        {
            string norm;
            try { norm = Path.GetFullPath(path).TrimEnd('\\'); } catch { return false; }
            foreach (string r in roots)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                try
                {
                    string rn = Path.GetFullPath(r).TrimEnd('\\');
                    if (norm.StartsWith(rn + "\\", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
            return false;
        }

        static bool ShouldSkipDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            if (CleanGuard.IsExcluded(path)) return true;
            string norm;
            try { norm = Path.GetFullPath(path).TrimEnd('\\'); } catch { return true; }
            if (norm.Length <= 3) return false;

            string[] segs = norm.Substring(3).Split('\\');
            foreach (string seg in segs)
            {
                if (SkipDirSegs.Contains(seg)) return true;
            }
            return false;
        }

        static string NormalizeForIo(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string t = path.Trim();
            if (t.StartsWith(@"\\") || t.Length < 2 || !char.IsLetter(t[0]) || t[1] != ':') return null;
            if (t.Length == 2) t += "\\";
            try
            {
                string full = Path.GetFullPath(t);
                return full;
            }
            catch { return null; }
        }

        static string NormalizeForCompare(string path)
        {
            string io = NormalizeForIo(path);
            if (io == null) return null;
            string trimmed = io.TrimEnd('\\');
            if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
            return trimmed;
        }
    }
}
