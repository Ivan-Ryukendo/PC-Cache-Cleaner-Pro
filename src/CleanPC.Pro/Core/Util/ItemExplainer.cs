using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CleanPC.Pro
{
    /// <summary>Plain-English explanation shown in hover cards and summaries so users know what an item does before deleting it.</summary>
    public class ItemExplanation
    {
        public string Title = "";
        public string Badge = "";
        public string Summary = "";
        public string WhatItDoes = "";
        public string ImpactIfDeleted = "";
        public string Recommendation = "";
        public string PathPreview = "";
    }

    public static class ItemExplainer
    {
        static string PreviewPaths(IList<string> paths, int max = 3)
        {
            if (paths == null || paths.Count == 0) return "";
            var lines = paths.Take(max).ToList();
            if (paths.Count > max) lines.Add("... and " + (paths.Count - max) + " more path(s)");
            return string.Join("\n", lines);
        }

        public static ItemExplanation ExplainTarget(Target t)
        {
            var e = new ItemExplanation
            {
                Title = t.Name ?? "",
                Badge = t.RiskText,
                PathPreview = PreviewPaths(t.Paths)
            };
            string n = (t.Name ?? "").ToLowerInvariant();
            string cat = (t.Category ?? "").ToLowerInvariant();
            string note = t.Note ?? "";

            if (n.Contains("user temp"))
            {
                e.Summary = "Temporary scratch files created by running apps and installers.";
                e.WhatItDoes = "Programs store short-lived extraction files, logs, and scratch buffers in %LOCALAPPDATA%\\Temp.";
                e.ImpactIfDeleted = "Files still in use are skipped automatically. Old leftovers vanish with no effect on apps or personal data.";
                e.Recommendation = "Safe to clean regularly.";
            }
            else if (n.Contains("windows temp"))
            {
                e.Summary = "System-wide temporary files created by Windows services and installers.";
                e.WhatItDoes = "Background services, MSI setups, and updates stage temporary files in Windows\\Temp.";
                e.ImpactIfDeleted = "Active logs are skipped automatically. Cleared files are recreated only if needed.";
                e.Recommendation = "Safe to clean (requires Administrator).";
            }
            else if (n.Contains("windows update download"))
            {
                e.Summary = "Downloaded Windows Update installer packages.";
                e.WhatItDoes = "Windows caches update payloads in SoftwareDistribution\\Download after downloading and installing updates.";
                e.ImpactIfDeleted = "Already-installed updates are unaffected. Pending updates re-download automatically if needed.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("delivery optimization"))
            {
                e.Summary = "Peer-to-peer update cache for Windows and Store apps.";
                e.WhatItDoes = "Stores chunks of recent Windows/Store updates used to speed up installs or share on your local network.";
                e.ImpactIfDeleted = "Future updates simply download fresh copies when requested.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("thumbnail / icon"))
            {
                e.Summary = "Explorer preview image and icon cache databases.";
                e.WhatItDoes = "Stores pre-rendered thumbnails for photos, videos, and app icons so folders scroll faster.";
                e.ImpactIfDeleted = "Windows rebuilds these automatically the next time you open folders.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("shader cache") || n.Contains("d3dscache"))
            {
                e.Summary = "Compiled GPU shader cache for games and hardware-accelerated apps.";
                e.WhatItDoes = "Graphics drivers cache compiled shaders so games and apps start faster after the first launch.";
                e.ImpactIfDeleted = "No data loss. Games may pause briefly to recompile shaders the next time they open.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("nvidia app update") || n.Contains("ota-artifacts"))
            {
                e.Summary = "Downloaded NVIDIA driver and app update installers.";
                e.WhatItDoes = "Keeps downloaded setup archives after driver or NVIDIA App updates finish.";
                e.ImpactIfDeleted = "Current drivers stay intact. Future updates download fresh installers.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("uv cache"))
            {
                e.Summary = "Python package download & wheel cache for uv.";
                e.WhatItDoes = "Caches unpacked Python wheels so future 'uv' installs are instant. Many files are NTFS hardlinks shared with installed uv tools or virtual environments.";
                e.ImpactIfDeleted = "Only unlinked files free disk space immediately; files still hardlinked to active tools stay intact on disk until those tools are removed.";
                e.Recommendation = "Safe to clean (locked files belong to active Python tools).";
            }
            else if (n.Contains("pnpm cache"))
            {
                e.Summary = "pnpm metadata and temporary 'pnpm dlx' command cache.";
                e.WhatItDoes = "Stores npm registry metadata and cached one-off tools launched via 'pnpm dlx'.";
                e.ImpactIfDeleted = "Zero impact on installed projects. Future dlx commands re-fetch metadata when run.";
                e.Recommendation = "Safe to clean when no package install is running.";
            }
            else if (n.Contains("pnpm local store"))
            {
                e.Summary = "pnpm content-addressable package store on C:.";
                e.WhatItDoes = "Stores downloaded Node packages used by pnpm commands run on drive C:. Files hardlinked into active node_modules do not free space until those projects are deleted.";
                e.ImpactIfDeleted = "Existing installed projects keep working if hardlinked, but offline installs will re-download packages.";
                e.Recommendation = "Optional — safe when no agent/install is running. Consider relocating pnpm store off C: in Tools.";
            }
            else if (n.Contains("bun install cache"))
            {
                e.Summary = "Downloaded package tarball cache for Bun.";
                e.WhatItDoes = "Speeds up 'bun install' by caching extracted packages in .bun\\install\\cache.";
                e.ImpactIfDeleted = "Does not affect installed global packages or projects; Bun re-downloads only if needed.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("go module"))
            {
                e.Summary = "Cached Go module zip downloads in GOPATH\\pkg\\mod\\cache.";
                e.WhatItDoes = "Stores compressed module archives fetched by 'go get' / 'go build'.";
                e.ImpactIfDeleted = "Existing binaries work fine. Rebuilding a Go project downloads missing modules again.";
                e.Recommendation = "Optional — safe to clean when disk space is tight.";
            }
            else if (n.Contains("scoop old app"))
            {
                e.Summary = "Superseded old versions left behind by Scoop package updates.";
                e.WhatItDoes = "When Scoop updates a tool, it switches the 'current' junction to the new version and keeps old version folders for rollback.";
                e.ImpactIfDeleted = "Active 'current' versions stay untouched; you lose the ability to roll back via Scoop without re-downloading.";
                e.Recommendation = "Optional — review kept version in the Note, or run 'scoop cleanup *'.";
            }
            else if (n.Contains("scoop download"))
            {
                e.Summary = "Cached installer archives downloaded by Scoop.";
                e.WhatItDoes = "Keeps original downloaded zips/exes after installing Scoop apps.";
                e.ImpactIfDeleted = "Installed apps stay intact. Re-downloads only if you reinstall a package.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("electron") && n.Contains("updater"))
            {
                e.Summary = "Cached setup installers left behind by Electron app auto-updaters.";
                e.WhatItDoes = "Apps built with Electron download full setup EXEs into %LOCALAPPDATA%\\*-updater and often leave them after installing.";
                e.ImpactIfDeleted = "Installed apps keep working normally. Only files older than 24h are listed so active updates aren't interrupted.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("squirrel") && n.Contains("nupkg"))
            {
                e.Summary = "Old Squirrel installer packages (.nupkg) left after app updates.";
                e.WhatItDoes = "Apps like Discord, Figma, or GitHub Desktop store downloaded update packages under \\packages.";
                e.ImpactIfDeleted = "Active app binaries stay intact. Superseded delta/full packages are unused leftovers.";
                e.Recommendation = "Safe for superseded packages; Optional for current full installer.";
            }
            else if (n.Contains("squirrel") && n.Contains("old app"))
            {
                e.Summary = "Old versioned app-* folders kept by Squirrel.Windows after updates.";
                e.WhatItDoes = "Previous executable versions left alongside the newest version folder.";
                e.ImpactIfDeleted = "The newest, highest version, and any running folder are always kept. Removing old folders stops instant downgrade.";
                e.Recommendation = "Review before ticking — keep unticked unless you need the space.";
            }
            else if (n.Contains("cachedextensionvsix") || (n.Contains("vsix") && cat == "dev"))
            {
                e.Summary = "Downloaded editor extension installer archives (.vsix).";
                e.WhatItDoes = "VS Code / Cursor / Antigravity cache the original extension packages after installing/updating them.";
                e.ImpactIfDeleted = "Installed extensions stay intact and keep working. Re-downloads only if you reinstall.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("crashpad"))
            {
                e.Summary = "Crash dump reports saved by desktop apps.";
                e.WhatItDoes = "Stores diagnostic minidumps written when an app or renderer crashes.";
                e.ImpactIfDeleted = "No effect on app settings, logins, or data. Only removes old crash reports.";
                e.Recommendation = "Safe to clean unless debugging a recent crash.";
            }
            else if (n.Contains("obsolete") || (n.Contains("uuid") && n.Contains("extension")))
            {
                e.Summary = "Incomplete or superseded editor extension temp folders.";
                e.WhatItDoes = "Leftovers marked in .obsolete or abandoned .<guid> extraction folders from interrupted extension updates.";
                e.ImpactIfDeleted = "Active extensions listed in extensions.json are never touched.";
                e.Recommendation = "Safe to clean when the editor is closed.";
            }
            else if (n.Contains("orphaned") && n.Contains("extension"))
            {
                e.Summary = "Old editor extension folders not referenced in extensions.json.";
                e.WhatItDoes = "Older versions of extensions that remained on disk after the editor upgraded to a newer version.";
                e.ImpactIfDeleted = "Your active extensions remain untouched (list fails closed if extensions.json cannot be read).";
                e.Recommendation = "Review carefully — tick only when the editor is closed.";
            }
            else if (n.Contains("codex") && (n.Contains("tmp") || n.Contains("staging") || n.Contains("cache")))
            {
                e.Summary = "Temporary staging or cache files created by Codex.";
                e.WhatItDoes = "Short-lived download/extraction folders and caches left behind by Codex CLI/plugin updates.";
                e.ImpactIfDeleted = "Does NOT touch your chat history, sessions, skills, SQLite databases, or active Codex binary.";
                e.Recommendation = "Safe/Optional when Codex is not updating plugins.";
            }
            else if (n.Contains("codex old releases"))
            {
                e.Summary = "Previous Codex CLI release folders no longer pointed to by 'current'.";
                e.WhatItDoes = "Older downloaded versions stored alongside the active release.";
                e.ImpactIfDeleted = "Newest, highest version, and 'current' target are preserved.";
                e.Recommendation = "Review before ticking.";
            }
            else if (n.Contains("claude") && (n.Contains("old") || n.Contains("version")))
            {
                e.Summary = "Superseded old Claude Code native binaries left after auto-updates.";
                e.WhatItDoes = "Keeps old version executables (~280–360 MB each) alongside your active claude.exe.";
                e.ImpactIfDeleted = "Active newest and running Claude Code binary stay untouched.";
                e.Recommendation = "Optional — safe to clean after confirming updates work.";
            }
            else if (n.Contains("claude desktop vm") || n.Contains("claude-code-vm"))
            {
                e.Summary = "Local sandbox VM image cache used by Claude Desktop / Cowork.";
                e.WhatItDoes = "Stores downloaded VM root filesystem bundles used to run sandboxed agent tasks.";
                e.ImpactIfDeleted = "Conversations stay safe in the cloud/local metadata. Claude re-downloads the VM bundle if you launch a sandbox task again.";
                e.Recommendation = "Optional — close Claude Desktop first to free it completely.";
            }
            else if (n.Contains("t3 code") && n.Contains("logs"))
            {
                e.Summary = "Rotated diagnostic trace logs written by T3 Code.";
                e.WhatItDoes = "Rolling NDJSON trace logs used for debugging app behavior.";
                e.ImpactIfDeleted = "Does NOT touch your threads, statev2.sqlite database, providers, or attachments.";
                e.Recommendation = "Optional — safe if you don't need old debug traces.";
            }
            else if (n.Contains("adobe dunamis"))
            {
                e.Summary = "Adobe telemetry and analytics event queue logs.";
                e.WhatItDoes = "Buffers usage telemetry events (meta_events, auth_events, anon_events, user_props) before Adobe uploads them.";
                e.ImpactIfDeleted = "Photoshop, Illustrator, and InDesign work normally. To stop it regrowing, turn off 'Share desktop app usage info' in Creative Cloud Preferences > Privacy.";
                e.Recommendation = "Optional — safe to clean (locked files are skipped while Adobe services run).";
            }
            else if (n.Contains("adobe growthsdk"))
            {
                e.Summary = "Adobe in-app promotional tip and campaign asset databases.";
                e.WhatItDoes = "Caches promotional cards, onboarding banners, and campaign SQLite databases across multiple old versions.";
                e.ImpactIfDeleted = "Creative Cloud apps continue working normally; Adobe may re-fetch campaign banners if Creative Cloud runs.";
                e.Recommendation = "Optional — safe to clean.";
            }
            else if (n.Contains("autosaved") || n.Contains("crashrecovery"))
            {
                e.Summary = "Old auto-saved recovery files belonging to a closed application.";
                e.WhatItDoes = "Apps save periodic backup snapshots in case they crash. These files are older than your configured age threshold and the app is currently closed.";
                e.ImpactIfDeleted = "If you still have an unsaved crashed project you haven't recovered yet, deleting these removes that recovery copy.";
                e.Recommendation = "Review first — double-click to inspect dates before ticking.";
            }
            else if (n.Contains("crx") || n.Contains("component_crx"))
            {
                e.Summary = "Cached browser extension and component installer archives.";
                e.WhatItDoes = "Chromium-based browsers store downloaded .crx update packages after applying extension/component updates.";
                e.ImpactIfDeleted = "Installed extensions, bookmarks, history, cookies, and logins are untouched.";
                e.Recommendation = "Safe to clean.";
            }
            else if (n.Contains("failed npm temp"))
            {
                e.Summary = "Interrupted temporary folder left by npm inside global node_modules.";
                e.WhatItDoes = "When 'npm install -g' fails or is cancelled mid-swap, it can leave a hidden .pkg-XXXXXXXX temp copy behind.";
                e.ImpactIfDeleted = "Does not affect the active installed package.";
                e.Recommendation = "Optional — safe when no npm install is running.";
            }
            else if (n.Contains("edgeupdate"))
            {
                e.Summary = "Report-only: staged Microsoft Edge / WebView2 / Copilot installer cache.";
                e.WhatItDoes = "EdgeUpdate keeps downloaded update payloads under Program Files (x86). Microsoft Edge WebView2 Runtime is shared by Windows apps (PowerToys, Office, Widgets).";
                e.ImpactIfDeleted = "DO NOT raw-delete EdgeCore or EdgeWebView — apps relying on WebView2 will break. Stuck Download/Install caches usually clear once C: has free space and the update finishes.";
                e.Recommendation = "Keep / Report-only — free space first or uninstall unused Copilot via Settings > Apps.";
            }
            else if (n.Contains("ai database") || n.Contains("sqlite"))
            {
                e.Summary = "Report-only: large local AI agent / workspace database.";
                e.WhatItDoes = "Stores conversation history, thread state, or code-intelligence index data (e.g., T3 Code, Codex, Gortex MCP).";
                e.ImpactIfDeleted = "Deleting active databases erases chats or breaks token-saving code indexes.";
                e.Recommendation = "Keep — never deleted automatically by this tool.";
            }
            else if (n.Contains("virtual disk"))
            {
                e.Summary = "Report-only: virtual machine or container disk image (.vhdx / .vmdk / .vdi).";
                e.WhatItDoes = "Holds an entire Linux/Android/Sandbox filesystem and installed apps (e.g., WSA, WSL2, Docker, Application Guard).";
                e.ImpactIfDeleted = "Deleting it permanently wipes everything inside that VM/container.";
                e.Recommendation = "Report-only — uninstall or compact via the instructions shown.";
            }
            else if (n.Contains("shadow copies"))
            {
                e.Summary = "Report-only: Windows System Restore & Shadow Copy storage.";
                e.WhatItDoes = "Stores restore points created before Windows Updates or software installs.";
                e.ImpactIfDeleted = "Deleting older restore points frees GBs but removes those rollback points.";
                e.Recommendation = "Manage via System Protection settings or cap max size with vssadmin.";
            }
            else if (n.Contains("node.js") && n.Contains("fnm"))
            {
                e.Summary = "Report-only: installed Node.js version managed by fnm (including its global packages).";
                e.WhatItDoes = "Provides a specific Node runtime and any tools installed with 'npm i -g' under it.";
                e.ImpactIfDeleted = "Removing an unused version frees space; projects pinned to it will need another Node version.";
                e.Recommendation = "Report-only — remove manually with 'fnm uninstall <version>' if unused.";
            }
            else if (cat == "browser/app" || n.EndsWith("(cache)"))
            {
                e.Summary = "Regenerable app or browser cache folder.";
                e.WhatItDoes = "Stores temporary web assets, decoded images, GPU/Dawn caches, and compiled JS bytecode for faster loading.";
                e.ImpactIfDeleted = "Logins, cookies, bookmarks, passwords, and settings are NOT touched. Pages simply re-cache next visit.";
                e.Recommendation = "Safe to clean (files held by open apps are skipped).";
            }
            else if (n.Contains("recycle bin"))
            {
                e.Summary = "Files you previously deleted and sent to the Recycle Bin.";
                e.WhatItDoes = "Holds deleted files until you permanently empty them so they can still be restored.";
                e.ImpactIfDeleted = "Permanent deletion — you will no longer be able to restore those files from the Recycle Bin.";
                e.Recommendation = "Optional — verify nothing important is in Recycle Bin before ticking.";
            }
            else if (n.Contains("*.tmp") || n.Contains("*.old") || n.Contains("*.chk") || n.Contains("*.dmp") || n.Contains("found."))
            {
                e.Summary = "Drive-wide pattern match for potentially leftover temporary/backup/dump files.";
                e.WhatItDoes = "Matched by file extension outside system/program folders.";
                e.ImpactIfDeleted = "Occasionally apps keep meaningful backups as .old or .dmp crash logs needed for debugging.";
                e.Recommendation = "Review first — double-click the row to inspect every path before ticking.";
            }
            else if (n.Contains("pycache") || n.Contains("tool caches") || n.Contains("node_modules\\.cache"))
            {
                e.Summary = "Regenerable bytecode or build-tool cache inside project folders.";
                e.WhatItDoes = "Compiled Python bytecode (.pyc), linter/test caches, or bundler caches (Vite/Webpack/Babel).";
                e.ImpactIfDeleted = "No source code is touched. Tools recreate them automatically on the next run.";
                e.Recommendation = "Safe to clean.";
            }
            else
            {
                e.Summary = !string.IsNullOrEmpty(note) ? note : "Detected " + (t.Category ?? "system") + " item (" + t.RiskText + ").";
                e.WhatItDoes = "Located at " + (t.Paths != null && t.Paths.Count > 0 ? t.Paths[0] : "the path listed") + ".";
                e.ImpactIfDeleted = t.Kind == TargetKind.Report
                    ? "Information only — this tool never deletes this item."
                    : (t.Risk == Risk.Safe ? "Regenerable cache/temp data; recreates automatically when needed." : "Not auto-ticked by Safe preset — verify you no longer need it.");
                e.Recommendation = t.Kind == TargetKind.Report ? "Review manually." : (t.Risk == Risk.Safe ? "Safe to clean." : "Review before ticking.");
            }

            if (t.SharedHardlinkBytes > 0)
            {
                e.ImpactIfDeleted += "\n\nHardlink note: " + Fmt.Size(t.SharedHardlinkBytes) + " in this folder is hardlinked to active files elsewhere and will NOT free extra disk space when removed here.";
            }
            if (!string.IsNullOrEmpty(note) && !e.WhatItDoes.Contains(note) && !e.Summary.Contains(note) && t.Kind != TargetKind.Report)
            {
                e.Recommendation += " (" + note + ")";
            }
            return e;
        }

        public static ItemExplanation ExplainFile(string fullPath, long bytes, DateTime modified)
        {
            string ext = (Path.GetExtension(fullPath) ?? "").ToLowerInvariant();
            string lower = (fullPath ?? "").ToLowerInvariant();
            string name = Path.GetFileName(fullPath) ?? "";
            var e = new ItemExplanation
            {
                Title = name,
                Badge = "Review",
                PathPreview = fullPath + "\nSize: " + Fmt.Size(bytes) + "   Modified: " + modified.ToString("yyyy-MM-dd")
            };

            if (lower.Contains("-updater\\"))
            {
                e.Badge = "Safe"; e.Summary = "Cached app updater installer.";
                e.WhatItDoes = "Setup executable left behind by an Electron app auto-updater.";
                e.ImpactIfDeleted = "Installed app is unaffected; future updates re-download if needed.";
                e.Recommendation = "Safe to recycle if the app is already updated.";
            }
            else if (lower.Contains("\\downloads\\") && (ext == ".exe" || ext == ".msi" || ext == ".zip" || ext == ".7z" || ext == ".iso"))
            {
                e.Summary = "Downloaded installer or archive in your Downloads folder.";
                e.WhatItDoes = "A setup file or archive saved when you downloaded software or files.";
                e.ImpactIfDeleted = "Already-installed software stays installed. Sent to Recycle Bin.";
                e.Recommendation = "Review — safe to remove if you already installed/extracted it.";
            }
            else if (ext == ".vhdx" || ext == ".vhd" || ext == ".vmdk" || ext == ".vdi")
            {
                e.Badge = "Protected"; e.Summary = "Virtual machine / container disk image.";
                e.WhatItDoes = "Contains an entire virtual OS/container (WSL, Docker, WSA, Hyper-V, VirtualBox).";
                e.ImpactIfDeleted = "Wipes all data/apps inside that VM or container.";
                e.Recommendation = "Do NOT delete directly — manage or compact from its owning app.";
            }
            else if (ext == ".sqlite" || ext == ".sqlite3" || ext == ".db" || ext == ".vscdb")
            {
                e.Summary = "Application database file.";
                e.WhatItDoes = "Stores structured app state, history, messages, or search indexes.";
                e.ImpactIfDeleted = "Can erase chat history, app settings, or indexes.";
                e.Recommendation = "Keep unless you confirm it belongs to an unused app or cache.";
            }
            else if (ext == ".dmp" || ext == ".log" || ext == ".tmp" || ext == ".temp")
            {
                e.Badge = "Optional"; e.Summary = "Diagnostic dump, log, or temporary file.";
                e.WhatItDoes = "Used for crash diagnostics or temporary processing.";
                e.ImpactIfDeleted = "Apps keep working normally; only old logs/dumps are removed.";
                e.Recommendation = "Usually safe if older than a week.";
            }
            else if (ext == ".mp4" || ext == ".mkv" || ext == ".mov" || ext == ".avi" || ext == ".wav" || ext == ".flac")
            {
                e.Summary = "Personal or project media file.";
                e.WhatItDoes = "Video or audio recording/asset.";
                e.ImpactIfDeleted = "Moves your media file to the Recycle Bin.";
                e.Recommendation = "Review or move to an archive drive rather than deleting.";
            }
            else if (ext == ".iso" || ext == ".img")
            {
                e.Summary = "Disk image archive.";
                e.WhatItDoes = "Often an OS installer or backup disk image.";
                e.ImpactIfDeleted = "Removes the image file (sent to Recycle Bin).";
                e.Recommendation = "Review — safe to remove if you no longer need to reinstall from it.";
            }
            else if (ext == ".nupkg" || ext == ".vsix" || ext == ".crx")
            {
                e.Badge = "Optional"; e.Summary = "Software/extension package archive.";
                e.WhatItDoes = "Cached installer archive for an app or editor/browser extension.";
                e.ImpactIfDeleted = "Usually safe if it's inside a cache/packages folder.";
                e.Recommendation = "Check parent folder — safe if it's a package/update cache.";
            }
            else if (lower.Contains("\\autosaved\\") || lower.Contains("\\autosave\\"))
            {
                e.Summary = "Auto-saved project backup file.";
                e.WhatItDoes = "Created automatically by a creative/office app for crash recovery.";
                e.ImpactIfDeleted = "Removes this recovery snapshot (your manually saved project files remain untouched).";
                e.Recommendation = "Review date — safe if no unsaved project needs recovery.";
            }
            else
            {
                e.Summary = "Large file found on disk (" + (string.IsNullOrEmpty(ext) ? "no extension" : ext) + ").";
                e.WhatItDoes = "Located in " + Path.GetDirectoryName(fullPath) + ".";
                e.ImpactIfDeleted = "Sent to the Recycle Bin only (can be restored).";
                e.Recommendation = "Review before ticking — check whether you still need it.";
            }
            return e;
        }

        public static ItemExplanation ExplainStaleProject(StaleProject sp)
        {
            return new ItemExplanation
            {
                Title = sp.Kind + " — " + Path.GetFileName(sp.Project),
                Badge = "Optional",
                Summary = "Regenerable build/dependency folder untouched for " + sp.IdleDays + " days.",
                WhatItDoes = sp.Kind == "node_modules" ? "Installed JavaScript packages from package.json."
                    : sp.Kind == "Rust target" ? "Compiled Rust build artifacts from Cargo.toml."
                    : sp.Kind == "Python venv" ? "Isolated Python virtual environment packages."
                    : sp.Kind == "Gradle project cache" ? "Project-local Gradle build cache."
                    : "Generated build/cache artifacts that can be rebuilt from source.",
                ImpactIfDeleted = "Your source code is untouched. You can recreate it later (npm/pnpm install, cargo build, python -m venv, etc.).",
                Recommendation = "Safe to remove if you are not actively working on this project.",
                PathPreview = sp.Path + "\nLast activity: " + sp.LastActiveText
            };
        }
    }
}
