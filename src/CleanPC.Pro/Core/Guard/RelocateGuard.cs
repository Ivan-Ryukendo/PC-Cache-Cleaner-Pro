using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CleanPC.Pro
{
    /// <summary>
    /// Strict safety checks for relocating dev caches/toolchains off the system drive
    /// and for cleaning up a previously verified old copy on the source drive.
    /// </summary>
    public static class RelocateGuard
    {
        static readonly HashSet<string> BlockedDestTopSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "windows", "program files", "program files (x86)", "programdata", "system volume information",
            "$recycle.bin", "recovery", "boot", "efi", "windowsapps", "$winreagent", "config.msi", "msocache"
        };

        static readonly HashSet<string> BlockedDestAnySegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "windows", "program files", "program files (x86)", "programdata", "system volume information",
            "$recycle.bin", "windowsapps"
        };

        static readonly HashSet<string> PersonalSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "documents", "desktop", "pictures", "downloads", "videos", "music", "onedrive",
            "saved games", "my games", "favorites", "contacts", "links", "searches", "3d objects"
        };

        static readonly HashSet<string> BlockedOldTopSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "windows", "program files", "program files (x86)", "programdata", "system volume information",
            "$recycle.bin", "recovery", "boot", "efi", "windowsapps", "$winreagent", "config.msi", "msocache"
        };

        static bool TryNormalizeLocalPath(string path, out string normalized, out string driveLetter, out string why)
        {
            normalized = null;
            driveLetter = null;
            why = "";
            if (string.IsNullOrWhiteSpace(path)) { why = "path is empty"; return false; }
            string trimmed = path.Trim();
            if (trimmed.Length < 3 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            {
                why = "not an absolute local drive path";
                return false;
            }
            try
            {
                normalized = Path.GetFullPath(trimmed).TrimEnd('\\');
            }
            catch (Exception e)
            {
                why = "invalid path: " + e.Message;
                return false;
            }
            if (normalized.Length < 4 || !char.IsLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '\\')
            {
                why = "drive root is not allowed";
                return false;
            }
            driveLetter = normalized.Substring(0, 2).ToUpperInvariant();
            return true;
        }

        static bool HasReparseInExistingChain(string normalizedPath, out string reparseAt)
        {
            reparseAt = null;
            try
            {
                string cur = normalizedPath;
                while (!string.IsNullOrEmpty(cur) && cur.Length >= 4)
                {
                    if (Directory.Exists(cur))
                    {
                        if (CleanOps.IsReparse(new DirectoryInfo(cur)))
                        {
                            reparseAt = cur;
                            return true;
                        }
                    }
                    else if (File.Exists(cur))
                    {
                        if (CleanOps.IsReparse(new FileInfo(cur)))
                        {
                            reparseAt = cur;
                            return true;
                        }
                    }
                    string parent = Path.GetDirectoryName(cur);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent.TrimEnd('\\'), cur, StringComparison.OrdinalIgnoreCase)) break;
                    cur = parent.TrimEnd('\\');
                    if (cur.Length < 4) break;
                }
            }
            catch { }
            return false;
        }

        static bool IsSameOrInside(string child, string parent)
        {
            if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase)) return true;
            return child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Validates that a relocation destination is an absolute path on a fixed local NON-system drive,
        /// is not a drive root, is not under system/program folders, is not excluded, and has enough free space.
        /// </summary>
        public static bool CheckDestination(string destPath, long requiredBytes, out string why)
        {
            string norm, drive;
            if (!TryNormalizeLocalPath(destPath, out norm, out drive, out why)) return false;

            if (string.Equals(drive, AppInfo.SystemDrive, StringComparison.OrdinalIgnoreCase))
            {
                why = "destination must be on a non-system drive (not " + AppInfo.SystemDrive + ")";
                return false;
            }

            var fixedDrives = Drives.Fixed();
            var targetDrive = fixedDrives.FirstOrDefault(d => string.Equals(d.Letter, drive, StringComparison.OrdinalIgnoreCase));
            if (targetDrive == null)
            {
                why = "drive " + drive + " is not a ready fixed local drive";
                return false;
            }

            string[] segs = norm.Substring(3).Split('\\');
            if (segs.Length == 0 || string.IsNullOrWhiteSpace(segs[0]))
            {
                why = "drive root is not allowed";
                return false;
            }
            if (BlockedDestTopSegs.Contains(segs[0]))
            {
                why = "protected top-level folder '" + segs[0] + "'";
                return false;
            }
            foreach (string s in segs)
            {
                if (BlockedDestAnySegs.Contains(s))
                {
                    why = "protected folder '" + s + "'";
                    return false;
                }
            }

            if (CleanGuard.IsExcluded(norm))
            {
                why = "excluded by the user (Settings > Exclusions)";
                return false;
            }

            if (File.Exists(norm))
            {
                why = "destination path points to an existing file";
                return false;
            }

            string reparseAt;
            if (HasReparseInExistingChain(norm, out reparseAt))
            {
                why = "destination traverses a reparse point (junction/symlink): " + reparseAt;
                return false;
            }

            if (requiredBytes > 0)
            {
                long free = Drives.FreeOf(drive);
                if (free < 0)
                {
                    why = "could not determine free space on " + drive;
                    return false;
                }
                if (free < requiredBytes)
                {
                    why = "not enough free space on " + drive + " (need " + Fmt.Size(requiredBytes) + ", have " + Fmt.Size(free) + ")";
                    return false;
                }
            }

            why = "";
            return true;
        }

        /// <summary>
        /// Validates that an old relocated copy may be deleted after the new copy on another drive is verified.
        /// Refuses system/personal/drive-root paths, equal/nested paths, missing destination, same drive, or reparse points.
        /// </summary>
        public static bool CheckOldCopyCleanup(string oldPath, string newVerifiedPath, out string why)
        {
            string oldNorm, oldDrive, newNorm, newDrive;
            if (!TryNormalizeLocalPath(oldPath, out oldNorm, out oldDrive, out why))
            {
                why = "old path invalid: " + why;
                return false;
            }
            if (!TryNormalizeLocalPath(newVerifiedPath, out newNorm, out newDrive, out why))
            {
                why = "verified destination invalid: " + why;
                return false;
            }

            if (IsSameOrInside(oldNorm, newNorm) || IsSameOrInside(newNorm, oldNorm))
            {
                why = "old path and verified destination are identical or nested inside each other";
                return false;
            }

            if (string.Equals(oldDrive, newDrive, StringComparison.OrdinalIgnoreCase))
            {
                why = "verified destination must be on a different drive than the old copy";
                return false;
            }

            if (!Directory.Exists(newNorm))
            {
                why = "verified destination folder does not exist: " + newNorm;
                return false;
            }
            try
            {
                if (CleanOps.IsReparse(new DirectoryInfo(newNorm)))
                {
                    why = "verified destination is a reparse point (not trusted)";
                    return false;
                }
            }
            catch (Exception e)
            {
                why = "cannot inspect verified destination: " + e.Message;
                return false;
            }

            if (File.Exists(oldNorm))
            {
                why = "old path is a file, not a directory";
                return false;
            }
            if (!Directory.Exists(oldNorm))
            {
                why = "old folder no longer exists";
                return false;
            }
            try
            {
                if (CleanOps.IsReparse(new DirectoryInfo(oldNorm)))
                {
                    why = "old path is a reparse point (junction/symlink) and will not be deleted";
                    return false;
                }
            }
            catch (Exception e)
            {
                why = "cannot inspect old path: " + e.Message;
                return false;
            }

            string[] segs = oldNorm.Substring(3).Split('\\');
            if (segs.Length == 0 || BlockedOldTopSegs.Contains(segs[0]))
            {
                why = "old path is inside a protected system location '" + (segs.Length > 0 ? segs[0] : oldNorm) + "'";
                return false;
            }
            if (segs.Length == 1)
            {
                why = "refusing to delete a top-level folder on " + oldDrive;
                return false;
            }
            if (string.Equals(segs[0], "users", StringComparison.OrdinalIgnoreCase) && segs.Length >= 3 && PersonalSegs.Contains(segs[2]))
            {
                why = "old path is inside a personal user folder '" + segs[2] + "'";
                return false;
            }
            string leaf = segs[segs.Length - 1];
            if (PersonalSegs.Contains(leaf))
            {
                why = "old path is a personal folder '" + leaf + "'";
                return false;
            }

            if (!CleanGuard.Check(oldNorm, true, out why))
            {
                why = "blocked by safety guard: " + why;
                return false;
            }

            why = "";
            return true;
        }
    }
}
