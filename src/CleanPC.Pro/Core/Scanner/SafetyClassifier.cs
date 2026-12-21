using System;
using System.Collections.Generic;
using System.IO;

namespace CleanPC.Pro
{
    public enum SafetyLevel
    {
        Safe,
        Optional,
        Review,
        Protected
    }

    public class SafetyInfo
    {
        public SafetyLevel Level { get; set; }
        public string Label { get; set; } = "Review";
        public string Reason { get; set; } = "";
        public bool CanClean { get; set; }
        public bool CanRecycle { get; set; }
        public bool CanRelocate { get; set; }
    }

    /// <summary>
    /// Classifies files and folders into Safe, Optional, Review, or Protected so growth views and snapshot diffs
    /// never suggest deleting OS files, personal data, AI databases, or virtual disks.
    /// </summary>
    public static class SafetyClassifier
    {
        static readonly HashSet<string> ProtectedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system32", "syswow64", "winsxs",
            "program files", "program files (x86)",
            "edgewebview", "edgecore", "edgeupdate",
            ".gortex",
            "documents", "desktop", "pictures", "music", "videos", "onedrive",
            ".ssh", ".gnupg", ".aws",
            "cleanpc-pro", "cleanpc-pro-data",
            "system volume information", "$recycle.bin", "windowsapps",
            "$winreagent", "recovery", "boot", "efi", "config.msi", "msocache", "installer",
            "saved games", "my games"
        };

        static readonly HashSet<string> ProtectedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pagefile.sys", "hiberfil.sys", "swapfile.sys"
        };

        static readonly HashSet<string> ProtectedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".vhdx", ".vhd", ".vmdk"
        };

        static readonly HashSet<string> SafeSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "temp", "gpucache", "code cache", "pnpm-cache", "crashpad", "cachedextensionvsixs"
        };

        static readonly HashSet<string> OptionalRelocatableSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".bun", ".gradle", ".cargo", ".rustup"
        };

        static readonly HashSet<string> OptionalProjectSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", "target", ".venv"
        };

        static readonly HashSet<string> ReviewSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "downloads", "autosaved"
        };

        static readonly HashSet<string> ReviewExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".iso", ".msi", ".exe", ".zip"
        };

        public static SafetyInfo Classify(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return Make(SafetyLevel.Protected, "Protected", "Empty or unknown path.", false, false, false);
            }

            string normalized = path.Trim().Replace('/', '\\').TrimEnd('\\');
            if (normalized.Length <= 2 || (normalized.Length == 3 && normalized[1] == ':' && normalized[2] == '\\'))
            {
                return Make(SafetyLevel.Protected, "Protected", "Drive root directory — never clean or recycle.", false, false, false);
            }

            string lower = normalized.ToLowerInvariant();
            string[] segs = lower.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0)
            {
                return Make(SafetyLevel.Protected, "Protected", "Invalid or root path.", false, false, false);
            }

            string leaf = segs[segs.Length - 1];
            string ext = "";
            try { ext = (Path.GetExtension(leaf) ?? "").ToLowerInvariant(); } catch { }

            // 1. Protected checks ALWAYS run first so nothing inside a protected location is ever marked Safe/Review.
            if (ProtectedFileNames.Contains(leaf))
            {
                return Make(SafetyLevel.Protected, "Protected", "Windows virtual memory or hibernation system file (" + leaf + ").", false, false, false);
            }

            if (ProtectedExtensions.Contains(ext))
            {
                return Make(SafetyLevel.Protected, "Protected", "Virtual disk image (" + ext + ") — manage or compact from its owning VM/container app.", false, false, false);
            }

            if (lower.Contains("\\.t3\\userdata\\statev2.sqlite"))
            {
                return Make(SafetyLevel.Protected, "Protected", "T3 Code conversation & workspace database (statev2.sqlite) — never delete.", false, false, false);
            }

            foreach (string seg in segs)
            {
                if (seg == "cleanpc-pro" || seg == "cleanpc-pro-data")
                {
                    return Make(SafetyLevel.Protected, "Protected", "PC Cache Cleaner Pro application data and history.", false, false, false);
                }
                if (ProtectedSegments.Contains(seg))
                {
                    return Make(SafetyLevel.Protected, "Protected", "Protected system, runtime, security, or personal location ('" + seg + "').", false, false, false);
                }
            }

            // Windows root is Protected except Windows\Temp which CleanGuard allow-lists as safe temporary storage.
            int startIdx = (segs[0].Length == 2 && segs[0][1] == ':') ? 1 : 0;
            bool inWindows = startIdx < segs.Length && segs[startIdx] == "windows";
            bool inWindowsTemp = inWindows && startIdx + 1 < segs.Length && segs[startIdx + 1] == "temp";
            if (inWindows && !inWindowsTemp)
            {
                return Make(SafetyLevel.Protected, "Protected", "Protected Windows operating system folder.", false, false, false);
            }

            // 2. Safe caches & temp locations.
            if (inWindowsTemp)
            {
                return Make(SafetyLevel.Safe, "Safe", "Windows temporary folder; active files are skipped automatically.", true, false, false);
            }

            foreach (string seg in segs)
            {
                if (SafeSegments.Contains(seg))
                {
                    return Make(SafetyLevel.Safe, "Safe", "Regenerable cache, temporary, or crash-dump folder ('" + seg + "').", true, false, false);
                }
                if (seg.EndsWith("-updater", StringComparison.OrdinalIgnoreCase) && seg.Length > "-updater".Length)
                {
                    return Make(SafetyLevel.Safe, "Safe", "Electron auto-updater installer cache ('" + seg + "').", true, false, false);
                }
            }

            // 3. Optional developer caches, stores, build outputs, and VM bundles.
            if (ContainsSubPath(segs, "pnpm", "store"))
            {
                return Make(SafetyLevel.Optional, "Optional", "pnpm content-addressable package store — safe to prune or relocate off C:.", true, false, true);
            }
            if (ContainsSubPath(segs, "uv", "cache"))
            {
                return Make(SafetyLevel.Optional, "Optional", "uv Python wheel cache — safe to clean or relocate; hardlinked tool files remain intact.", true, false, true);
            }
            if (ContainsSubPath(segs, "go", "pkg"))
            {
                return Make(SafetyLevel.Optional, "Optional", "Go module & build package cache (GOPATH\\pkg) — re-downloads on demand or can be relocated.", true, false, true);
            }
            if (ContainsSubPath(segs, "claude", "vm_bundles"))
            {
                return Make(SafetyLevel.Optional, "Optional", "Claude Desktop / Cowork local sandbox VM image bundle — re-downloads if needed.", true, false, false);
            }

            foreach (string seg in segs)
            {
                if (OptionalRelocatableSegments.Contains(seg))
                {
                    return Make(SafetyLevel.Optional, "Optional", "Developer toolchain or package cache ('" + seg + "') — can be relocated off the system drive.", true, false, true);
                }
                if (OptionalProjectSegments.Contains(seg))
                {
                    return Make(SafetyLevel.Optional, "Optional", "Regenerable project build/dependency folder ('" + seg + "').", true, false, false);
                }
            }

            // 4. Review items (user decision / Recycle Bin only).
            if (ReviewExtensions.Contains(ext))
            {
                return Make(SafetyLevel.Review, "Review", "Installer, executable, or archive file (" + ext + ") — verify before sending to Recycle Bin.", false, true, false);
            }

            foreach (string seg in segs)
            {
                if (seg == "downloads")
                {
                    return Make(SafetyLevel.Review, "Review", "User Downloads folder — review before recycling old installers or archives.", false, true, false);
                }
                if (seg == "autosaved")
                {
                    return Make(SafetyLevel.Review, "Review", "Auto-saved recovery files — confirm no unsaved work needs recovery first.", false, true, false);
                }
                if (seg.Contains("orphan"))
                {
                    return Make(SafetyLevel.Review, "Review", "Orphaned folder — verify no installed app or extension references it.", false, true, false);
                }
            }

            if (leaf.Contains(".obsolete"))
            {
                return Make(SafetyLevel.Review, "Review", "Marked obsolete folder — review contents before removing.", false, true, false);
            }

            return Make(SafetyLevel.Review, "Review", "Unclassified folder or file — inspect contents before removing.", false, false, false);
        }

        static bool ContainsSubPath(string[] segs, string first, string second)
        {
            for (int i = 0; i < segs.Length - 1; i++)
            {
                if (string.Equals(segs[i], first, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(segs[i + 1], second, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static SafetyInfo Make(SafetyLevel level, string label, string reason, bool canClean, bool canRecycle, bool canRelocate)
        {
            return new SafetyInfo
            {
                Level = level,
                Label = label,
                Reason = reason,
                CanClean = canClean,
                CanRecycle = canRecycle,
                CanRelocate = canRelocate
            };
        }
    }
}
