using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace CleanPC.Pro
{
    /// <summary>
    /// Strict safety guard for uninstaller leftover and orphaned AppData cleanup.
    /// Every file/folder cleanup must pass Check and goes to the Recycle Bin ONLY (never permanent deletion).
    /// </summary>
    public static class LeftoverGuard
    {
        static readonly HashSet<string> BlockedAnySegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "system32", "syswow64", "winsxs", "installer",
            "system volume information", "$recycle.bin", "windowsapps",
            "recovery", "boot", "efi", "$winreagent", "config.msi", "msocache",
            "documents", "desktop", "pictures", "downloads", "videos", "music",
            "onedrive", "favorites", "saved games", "my games",
            ".ssh", ".gnupg", ".aws",
            "edgewebview", "edgecore", "edgeupdate",
            "cleanpc-pro", "cleanpc-pro-data"
        };

        static readonly HashSet<string> BlockedRootSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "program files", "program files (x86)", "users", "appdata",
            "local", "roaming", "locallow", "programdata", "packages",
            "contacts", "links", "searches", "3d objects", "default", "public"
        };

        static readonly string[] BlockedSubpaths =
        {
            @"microsoft\crypto",
            @"microsoft\protect",
            @"microsoft\vault",
            @"microsoft\credentials",
            @"microsoft\windows"
        };

        static readonly object ProcGate = new object();
        static DateTime _procCacheUtc = DateTime.MinValue;
        static string[] _procDirs = new string[0];

        static string[] GetRunningProcessDirs()
        {
            lock (ProcGate)
            {
                if ((DateTime.UtcNow - _procCacheUtc).TotalSeconds < 2.0 && _procDirs != null)
                    return _procDirs;

                var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Process[] procs = null;
                try { procs = Process.GetProcesses(); } catch { }
                if (procs != null)
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            string exe = null;
                            try { exe = p.MainModule != null ? p.MainModule.FileName : null; } catch { }
                            if (string.IsNullOrWhiteSpace(exe)) continue;
                            string dir = Path.GetDirectoryName(exe);
                            if (string.IsNullOrWhiteSpace(dir)) continue;
                            string norm = Path.GetFullPath(dir).TrimEnd('\\');
                            if (norm.Length < 4 || norm[1] != ':') continue;
                            if (IsBroadProcessDir(norm)) continue;
                            dirs.Add(norm);
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
                var arr = new string[dirs.Count];
                dirs.CopyTo(arr);
                _procDirs = arr;
                _procCacheUtc = DateTime.UtcNow;
                return _procDirs;
            }
        }

        static bool IsBroadProcessDir(string norm)
        {
            string lower = norm.Substring(3).ToLowerInvariant();
            string[] segs = lower.Split('\\');
            if (segs.Length == 0) return true;
            string s0 = segs[0];
            if (s0 == "windows" || s0 == "program files" || s0 == "program files (x86)" || s0 == "programdata")
            {
                if (segs.Length <= 1) return true;
                if (s0 == "windows") return true;
            }
            if (s0 == "users" && segs.Length <= 2) return true;
            string leaf = segs[segs.Length - 1];
            if (leaf == "temp" || leaf == "tmp" || leaf == "downloads" || leaf == "desktop") return true;
            return false;
        }

        static bool ContainsSubpath(string lowerRest, string subpath)
        {
            int start = 0;
            while (start < lowerRest.Length)
            {
                int idx = lowerRest.IndexOf(subpath, start, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return false;
                bool leftOk = idx == 0 || lowerRest[idx - 1] == '\\';
                int end = idx + subpath.Length;
                bool rightOk = end == lowerRest.Length || lowerRest[end] == '\\';
                if (leftOk && rightOk) return true;
                start = idx + 1;
            }
            return false;
        }

        static bool IsSameOrInside(string child, string parent)
        {
            if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase)) return true;
            return child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Validates that a leftover path is safe to surface for Recycle Bin cleanup.</summary>
        public static bool Check(string path, out string why)
        {
            why = "";
            if (string.IsNullOrWhiteSpace(path)) { why = "path is empty"; return false; }
            string trimmed = path.Trim();
            if (trimmed.StartsWith(@"\\")) { why = "UNC or device paths are not allowed"; return false; }
            if (trimmed.Length < 3 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            {
                why = "not an absolute local drive path";
                return false;
            }

            string n;
            try { n = Path.GetFullPath(trimmed).TrimEnd('\\'); }
            catch { why = "invalid path"; return false; }

            if (n.Length < 4 || !char.IsLetter(n[0]) || n[1] != ':' || n[2] != '\\')
            {
                why = "drive root is protected";
                return false;
            }

            if (CleanGuard.IsExcluded(n))
            {
                why = "excluded by the user (Settings > Exclusions)";
                return false;
            }

            string rest = n.Substring(3);
            string lower = rest.ToLowerInvariant();
            string[] segs = lower.Split('\\');

            for (int i = 0; i < segs.Length; i++)
            {
                string s = segs[i];
                if (BlockedAnySegs.Contains(s))
                {
                    why = "protected folder '" + s + "'";
                    return false;
                }
            }

            for (int i = 0; i < BlockedSubpaths.Length; i++)
            {
                if (ContainsSubpath(lower, BlockedSubpaths[i]))
                {
                    why = "protected system/credential folder '" + BlockedSubpaths[i] + "'";
                    return false;
                }
            }

            string leaf = segs[segs.Length - 1];
            if (segs.Length == 1 && BlockedRootSegs.Contains(segs[0]))
            {
                why = "root folder '" + segs[0] + "' cannot be deleted";
                return false;
            }
            if (segs.Length == 2 && segs[0] == "users")
            {
                why = "user profile root cannot be deleted";
                return false;
            }
            if (segs[0] == "users" && segs.Length == 3 && (leaf == "appdata" || BlockedRootSegs.Contains(leaf)))
            {
                why = "profile root folder '" + leaf + "' cannot be deleted";
                return false;
            }
            if (segs[0] == "users" && segs.Length == 4 && segs[2] == "appdata" && (leaf == "local" || leaf == "roaming" || leaf == "locallow"))
            {
                why = "AppData root '" + leaf + "' cannot be deleted";
                return false;
            }
            if (segs[0] == "users" && segs.Length == 5 && segs[2] == "appdata" && segs[3] == "local" && leaf == "packages")
            {
                why = "Windows AppData\\Local\\Packages root cannot be deleted";
                return false;
            }
            if ((segs[0] == "program files" || segs[0] == "program files (x86)") && segs.Length == 2 && leaf == "common files")
            {
                why = "Program Files\\Common Files root cannot be deleted";
                return false;
            }
            if (BlockedRootSegs.Contains(leaf))
            {
                why = "protected root folder '" + leaf + "'";
                return false;
            }

            // Check reparse point if path exists on disk
            try
            {
                if (File.Exists(n))
                {
                    if (CleanGuard.IsReparse(new FileInfo(n)))
                    {
                        why = "reparse point (symlink/junction) is not allowed";
                        return false;
                    }
                }
                else if (Directory.Exists(n))
                {
                    if (CleanGuard.IsReparse(new DirectoryInfo(n)))
                    {
                        why = "reparse point (symlink/junction) is not allowed";
                        return false;
                    }
                }
            }
            catch (Exception e)
            {
                why = "could not inspect path attributes: " + e.Message;
                return false;
            }

            // Check active running process executable directories
            string[] procDirs = GetRunningProcessDirs();
            for (int i = 0; i < procDirs.Length; i++)
            {
                string pd = procDirs[i];
                if (IsSameOrInside(n, pd) || IsSameOrInside(pd, n))
                {
                    why = "contains or belongs to a currently running process (" + pd + ")";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Checks LeftoverGuard.Check + explicit reparse point check, then moves the item to the Recycle Bin ONLY.
        /// Never performs permanent deletion.
        /// </summary>
        public static bool RecycleSafe(string path, out string err)
        {
            string why;
            if (!Check(path, out why))
            {
                err = "BLOCKED: " + why;
                return false;
            }

            string n;
            try { n = Path.GetFullPath(path.Trim()).TrimEnd('\\'); }
            catch (Exception e) { err = "BLOCKED: invalid path (" + e.Message + ")"; return false; }

            try
            {
                if (File.Exists(n))
                {
                    if (CleanGuard.IsReparse(new FileInfo(n)))
                    {
                        err = "BLOCKED: reparse point (not recycled)";
                        return false;
                    }
                }
                else if (Directory.Exists(n))
                {
                    if (CleanGuard.IsReparse(new DirectoryInfo(n)))
                    {
                        err = "BLOCKED: reparse point (not recycled)";
                        return false;
                    }
                }
                else
                {
                    err = "Path does not exist: " + n;
                    return false;
                }
            }
            catch (Exception e)
            {
                err = "BLOCKED: " + e.Message;
                return false;
            }

            string rc = Native.RecyclePath(n);
            if (rc == null)
            {
                err = "";
                return true;
            }
            err = rc;
            return false;
        }

        /// <summary>
        /// Narrow check strictly for single .lnk shortcut files inside Desktop, Start Menu, SendTo, or Taskbar pinned folders.
        /// Does not weaken LeftoverGuard.Check for arbitrary files or folders.
        /// </summary>
        public static bool CheckShortcutFile(string path, out string why)
        {
            why = "";
            if (string.IsNullOrWhiteSpace(path)) { why = "path is empty"; return false; }
            string trimmed = path.Trim();
            if (trimmed.StartsWith(@"\\")) { why = "UNC or device paths are not allowed"; return false; }
            if (trimmed.Length < 4 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            {
                why = "not an absolute local drive path";
                return false;
            }
            string n;
            try { n = Path.GetFullPath(trimmed).TrimEnd('\\'); }
            catch { why = "invalid path"; return false; }

            if (!n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                why = "only .lnk shortcut files are allowed";
                return false;
            }
            if (CleanGuard.IsExcluded(n))
            {
                why = "excluded by the user (Settings > Exclusions)";
                return false;
            }
            if (Directory.Exists(n))
            {
                why = "directories are not shortcut files";
                return false;
            }
            if (!File.Exists(n))
            {
                why = "shortcut file does not exist";
                return false;
            }
            try
            {
                if (CleanGuard.IsReparse(new FileInfo(n)))
                {
                    why = "reparse point is not allowed";
                    return false;
                }
            }
            catch (Exception e) { why = e.Message; return false; }

            string[] allowedRoots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.SendTo),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
            };
            bool underAllowed = false;
            foreach (var r in allowedRoots)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                try
                {
                    string rn = Path.GetFullPath(r).TrimEnd('\\');
                    if (n.StartsWith(rn + "\\", StringComparison.OrdinalIgnoreCase)) { underAllowed = true; break; }
                }
                catch { }
            }
            if (!underAllowed)
            {
                why = "shortcut is not inside Desktop, Start Menu, SendTo, or Taskbar pinned folders";
                return false;
            }
            return true;
        }

        public static bool RecycleShortcutSafe(string path, out string err)
        {
            string why;
            if (!CheckShortcutFile(path, out why))
            {
                err = "BLOCKED: " + why;
                return false;
            }
            string n = Path.GetFullPath(path.Trim()).TrimEnd('\\');
            string rc = Native.RecyclePath(n);
            if (rc == null) { err = ""; return true; }
            err = rc;
            return false;
        }
    }
}
