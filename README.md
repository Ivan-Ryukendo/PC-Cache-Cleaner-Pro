# PC Cache Cleaner Pro

A portable Windows 10/11 cache, temp, growth-diagnosis, dev-cache relocation, app/leftover uninstaller, install monitor, and safe registry utility with a modern grouped left-sidebar UI. Built with C# / WPF on .NET Framework 4.8 (already part of Windows, nothing to install, zero runtime NuGet dependencies). Development has **consolidated into Pro** — [PC Cache Cleaner (Standard)](https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner) remains archived at `v1.2.1` on GitHub Releases.

> **v1.9.0 (stable).** Everything destructive defaults to unticked review, uses Recycle Bin where applicable, creates `.reg` backups before touching any registry key, and never touches personal files, browser logins/cookies/history/bookmarks/passwords, or saved games.

## What it does

| Sidebar Module | What you get |
|---|---|
| **Storage Overview** | 1-click home dashboard showing a **Storage Health Score (0–100)**, drive capacity cards with colored usage bars, SSD/HDD health & temperature summary, reclaimable Safe junk total, recent growth warnings, **Quick Safe Clean** button, and jump cards to every major tool. (Optional launch page in Settings.) |
| **Cleanup** | Auto-detected GPU / browser / app / dev / AI-agent / Electron updater / VS Code `.obsolete` / Scoop / Windows caches with **hardlink-aware sizing**, color + icon + text **SafetyBadge pills**, plain-English hover explanation cards, *Select safe*, presets, double-click for paths, and future-proof generic bloat detectors. Risky/review items start unticked. |
| **Cleanup > Locked files** | Files skipped because a program holds them are grouped **per program** via Windows Restart Manager — **including `UnauthorizedAccessException` / memory-mapped DLLs and hardlink notes** (`uv\cache`). Optional, per-program *Close this program* (polite close first, forced end requires a second confirmation; never offered for system/critical processes or this app) and *Retry skipped items*. |
| **Space Growth** | Live **24h / 7d / 30d** recent-write scan plus automatic daily folder snapshots (`snapshots.json` diffing) to show what is refilling a drive, linked from the low-space and space-drop banners (*See what grew →*). |
| **Space History** | Free space per drive at every run (chart + list) and a configurable drop warning. |
| **Disk Health & Speed** | Read-only **CrystalDiskInfo-style** SSD/HDD health monitor (4 native layers: `MSFT_PhysicalDisk`, NVMe Health Log Page `0x02`, `MSFT_StorageReliabilityCounter`, and SATA ATA SMART — shows Health %, Temperature °C, Power-On Hours, Host Writes TBW, Firmware, Serial, SMART attributes, HTML export) plus a user-triggered **CrystalDiskMark-style** unbuffered drive benchmark (`SEQ1M Q8T1`, `SEQ1M Q1T1`, `RND4K Q32T1`, `RND4K Q1T1` with free-space guard and guaranteed temp-file cleanup). Zero kernel drivers. |
| **Disk Analyzer** | **WizTree-style** fast disk space analyzer backed by the shared compact in-memory **VolumeIndex** (`~82 B/entry`, zero on-disk index database, **live NTFS USN Change Journal sync** when elevated, parallel `FindFirstFileExW` fallback, **Release RAM** button, lazy proxy rows & O(depth) deletes), allocated vs. logical sizes (hardlink & NTFS-compression aware), folder tree, wildcard file search (`*.iso`, min MB filter), extension breakdown, CSV export, and interactive color-coded **Squarified Treemap** (`DrawingVisual`, click to zoom, right-click to open or recycle safely). |
| **Who Is Using Space** | Read-only running-program disk usage map (install folder + likely AppData / ProgramData folders), biggest first, *Open location*, Cancel button, junctions never followed. |
| **Startup Manager** | Run keys, startup folders, and non-Microsoft scheduled tasks with publisher / signature. Disable / enable is **reversible** (`StartupApproved` / task disable); nothing is deleted. |
| **Apps & Leftovers** | Desktop app uninstaller (64/32-bit `HKLM`/`HKCU`, auto-loads on open, single + batch queue with **one combined leftover review**, **Forced Uninstall** with PE `FileVersionInfo` enrichment, **Safe / Moderate / Advanced** leftover scan depth covering 2-level `<Publisher>\<Product>`, `Local\Programs`, `Program Files`, Start Menu/Desktop `.lnk`, `Run` values, and ghost `Uninstall` keys, optional System Restore point, pre-uninstall running-process closing & locked-leftover retry via `ProcessGuard`/`ProcessCloser`), **Portable Apps Detector & Deep Uninstaller** (discovers portables via `MuiCache`, `AppCompatFlags`, Desktop/Start Menu/Taskbar shortcuts & custom folders; reads PE Version/Publisher; standalone-EXE-safe; scans dot-folders, `*-updater`, `.lnk` shortcuts, `MuiCache`, `AppCompatFlags`, `Classes\Applications`, and `FirewallRules`), Windows **UWP/MSIX** manager, **Orphaned Leftovers** (30+ days idle), **EdgeWebView2-safe browser detector**, **Hunter Mode** crosshair + drag `.lnk`/`.exe` inspector (with confirmed *Close Process* & *Forced Uninstall Scan*), and HTML/CSV export. |
| **Install Monitor** | Pure **user-mode** install tracer (zero kernel drivers). Uses NTFS **USN Change Journal** when elevated or fast directory **Snapshot Fallback** otherwise, plus targeted Registry diffing and a strict OS noise filter. Saves traces to `install-logs\*.json` for reviewed uninstall (Recycle Bin for files, `.reg` backup before registry deletes). |
| **Registry & Tweaks** | **Safe Registry Hygiene** (strictly **4 deterministic rules only**: Orphaned Uninstallers, Broken Run/Startup via `CommandLineToArgvW` + `SearchPath`, Invalid App Paths, Dead User-App Firewall Rules — never COM/TypeLib/Empty Keys/SharedDLLs/Services/Fonts; backup-first, all start unticked), **18 curated reversible Windows UX Tweaks** (Explorer & Privacy, zero security-weakening hacks), and **Backup & Undo Center** (pure .NET UTF-16 LE `.reg` exporter + one-click `reg.exe import` restore). |
| **System Storage** | **Windows Storage & Overhead** (Hibernation `Off`/`Reduced`/`Full`, Shadow Copies cap & keep-newest prune, CompactOS + LZX folder compression, WSL2/Docker/WSA/Hyper-V `.vhdx` compaction assistant, SSD TRIM check & SSD-only retrim), **Old Driver Store Pruner** (`pnputil`, active/latest drivers hard-locked `Protected`, removes superseded duplicates without `/force`), and **Empty Folders & Dead Shortcuts** cleaner (Recycle Bin only). |
| **Security Check** | Read-only heuristics (suspicious paths, look-alike system names, unsigned processes, hidden persistence, sustained CPU), SHA-256 and *Check on VirusTotal* (opens hash page — **nothing is uploaded**), network connections, Defender status, browser extension names. |
| **Report & Maintenance** | Big virtual disks (WSL/Docker/Application Guard/WSA), shadow copies, fnm Node versions, orphaned profile folders, and protected AI stores — shown with exact commands as text, never run automatically. Includes DISM component cleanup, Storage Sense, Disk Cleanup, and the **Windows Tools Hub** (`rstrui`, Resource Monitor, Task Manager, Services, Disk Management, Event Viewer, System Information). |
| **Other Profiles** | Opt-in, DANGER ZONE: other Windows accounts' profiles; requires typing the profile name; deleted via `Win32_UserProfile`. |
| **Large Files** | Biggest files per selected drive **plus Old Downloads & Installers** sub-tab (`.exe`/`.msi`/`.iso`/`.zip`/`.7z`, etc. older than 30/60/90/180 days with installed-app hints); ticked files go to the **Recycle Bin only**. |
| **Duplicates** | Hardlink-aware duplicate finder (size -> partial hash -> full SHA-256). Never auto-selected, keeps at least one copy per group, Recycle Bin only. |
| **Dev Projects** | Stale `node_modules`, Rust `target`, `.venv`, `__pycache__`, `.gradle`, `build` folders untouched for N days. Regenerable only, unticked by default. |
| **Cache Relocator** | Safely move heavy dev caches & toolchains off `C:` onto another fixed drive (`pnpm`, `npm`, `bun`, `uv`, `pip`, `go`, `cargo`/`rustup`, `fnm`, `gradle`, `nuget`, `huggingface`). Guarded by `RelocateGuard`, one-click **Revert**, verified byte/file copy, never auto-deletes the old copy on `C:`. |
| **Settings & History** | Theme (Light/Dark/System), font scaling (100/115/130%), row density, **Start on Storage Overview**, **show/hide sidebar modules**, low-space warning threshold, daily snapshots, hardlink-aware sizing, **opt-in Daily Health & Space Alerts** (`--health-alert` via Task Scheduler, zero background daemon), **Portable mode** (`portable.flag`), Export/Import settings, Exclusions, History, Schedule, and opt-in beta update checking. |

## Navigation, icons & updates

- **Collapsible grouped left sidebar** (`232 px` expanded, `64 px` icon rail collapsed via `Ctrl+B` with centered icons, corner badge overlays, group separators, and hidden scrollbar with smooth wheel scrolling — plus sleek minimal scrollbars throughout Light & Dark themes), quick filter (`Ctrl+K`), `F6` landmark cycling, and live module badges/busy indicators.
- **Real installed app & file icons everywhere:** Async bounded LRU icon cache (`AppIconCache`, zero NuGet, zero GDI leaks, zero disk storage) fetches real Win32 `DisplayIcon` / `.exe` / `.lnk` / `.msi` icons, UWP/MSIX `AppxManifest` logos, dev tool icons, and shell file-type icons across every module.
- **Scan Once, Query Everywhere:** Shared compact Struct-of-Arrays `VolumeIndex` (`~82 B/entry`, 64 KB UTF-8 slabs, zero managed refs per file, zero on-disk index storage) with parallel double-buffered `$MFT` reading, **USN Change Journal incremental sync**, LRU/10-min idle TTL eviction, and one-click **Release RAM** accelerates Cleanup, Space Growth, Snapshots, Disk Analyzer, Large Files, Duplicates, Stale Dev Projects, Storage Owners, and Empty Folders.
- **Accessible SafetyBadge pills & vector icons:** Color + pure WPF `<Geometry>` vector icon + text (`Icons.xaml`, zero icon fonts or emojis). Embedded multi-size **16 / 32 / 48 / 256 px** EXE icons verified on every build.
- **Persistent in-app updater:** Always reachable from the top-right **Check for updates...** button and in Settings. Strictly user-clicked (zero automatic network calls, zero telemetry), with an opt-in beta checkbox.

Also supports headless CLI:
`CleanPC-Pro.exe --dryrun | --auto --safe [--drives C,D | --all-drives] [--tab <index|slug>]`

## Safety contract

Deletes cache/temp **contents** only, keeping folders. **Never** touches personal files, browser sessions/cookies/logins/history/bookmarks/passwords, installed programs/settings, or saved games. Separate guard layers enforce safety at action time: `CleanGuard` (caches/user files), `RelocateGuard` (dev cache relocation), and `LeftoverGuard` (app/leftover/trace recycling). `EdgeWebView2`/`EdgeCore`/`EdgeUpdate` are strictly locked as Protected whenever WebView2 or any EdgeUpdate client exists. Registry edits and deletions always write a UTF-16 LE `.reg` backup first. Zero kernel drivers. No telemetry.

## Relationship to the Standard edition

Development has **consolidated into PC Cache Cleaner Pro**. The earlier PowerShell edition ([`Ivan-Ryukendo/PC-Cache-Cleaner`](https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner)) remains archived at `v1.2.1` on GitHub Releases. Users of Standard `v1.2.1` clicking **Check for updates** automatically see the latest stable **Pro** release under *Upgrade to Pro (free)*.

## Build

Everything (SDK, NuGet caches, `TEMP`) lives on **drive F:** — nothing is installed on `C:`.

```powershell
# one-time: install the SDK into F:\Dev\tools\dotnet with Microsoft's dotnet-install.ps1 (-InstallDir F:\Dev\tools\dotnet)
. .\env.ps1            # session-level env vars only (DOTNET_CLI_HOME, NUGET_PACKAGES, TEMP on F:)
.\build.ps1            # -> dist\CleanPC-Pro.exe   (add -SelfTest to run the built-in tests + EXE icon check)
```

Tests: `CleanPC-Pro.exe --selftest` exercises all Phase 1, Phase 2, and Phase 3 safety guards, hardlink-aware sizing/dedup, Restart Manager lock diagnosis, growth/snapshot diffing, dev cache relocation, `BackupCenter` `.reg` round-trip, `LeftoverGuard` / `BrowserLeftoverDetector` EdgeWebView2 matrix / `OrphanLeftoverScanner`, `SafeRegistryScanner` 4-rule checks + `CommandLineToArgvW`, `UxTuner` apply/restore, `InstallMonitor` diff + noise filter, and beta-capable updater in throwaway folders/keys only.

## License

MIT — see [LICENSE](LICENSE).
