PC Cache Cleaner Pro 1.9.0
===========================

One file: CleanPC-Pro.exe. Nothing to install (uses .NET Framework 4.8, built into Windows 10/11).
Double-click it, accept the Administrator prompt, and pick the module you want from the left sidebar.

Development has consolidated into Pro. The earlier PowerShell Standard edition (v1.2.1) stays
archived on GitHub Releases at https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner.

SIDEBAR MODULES
  Clean & Monitor:   Storage Overview (Health Score + Quick Safe Clean), Cleanup (+ Locked files),
                     Space Growth, Space History, Disk Health & Speed (NVMe/SATA SMART health,
                     temp, TBW + unbuffered speed benchmark), Disk Analyzer (WizTree-style NTFS
                     MFT scan, treemap & search), Who Is Using Space
  Apps & Startup:    Startup Manager (auto-loads), Apps & Leftovers (auto-loads; Forced Uninstall,
                     Portable Apps Detector & Deep Uninstaller, Safe/Moderate/Advanced leftover
                     depth, pre-uninstall process closing & restore points, locked-leftover retry,
                     UWP/MSIX, Browsers, Hunter Mode),
                     Install Monitor (user-mode USN / Snapshot tracer, zero kernel drivers)
  System & Safety:   Registry & Tweaks (4 safe rules, 18 UX tweaks, .reg Backup & Undo Center),
                     System Storage (Hibernation, shadows, CompactOS/LZX, VHDX compaction,
                     SSD TRIM/retrim, Old Driver Store Pruner, Empty Folders & Dead Shortcuts),
                     Security Check, Report & Maintenance (+ Windows Tools Hub), Other Profiles
  Tools & Settings:  Large Files (+ Old Downloads & Installers), Duplicates, Dev Projects,
                     Cache Relocator, Settings & History (+ Daily Health & Space Alerts)

Shortcuts: Ctrl+B collapse/expand sidebar, Ctrl+K filter sidebar, F6 cycle focus.
You can hide any optional module in Settings.

KEY SAFETY GUARANTEES
  - Never touches personal files, browser logins/cookies/history/bookmarks/passwords, or saved games.
  - Cleanup deletes regenerable cache/temp contents only (CleanGuard + hardlink-aware sizing).
  - Large files, duplicates, app leftovers, and install-monitor files go to Recycle Bin only
    (LeftoverGuard + CleanGuard.CheckUserFile).
  - Registry hygiene uses ONLY 4 deterministic rules (Orphaned Uninstallers, Broken Run/Startup,
    Invalid App Paths, Dead User-App Firewall Rules) and writes a UTF-16 LE .reg backup BEFORE
    deleting anything. All items start unticked.
  - EdgeCore / EdgeWebView / EdgeUpdate are locked as Protected whenever WebView2 or any EdgeUpdate
    client exists. Edge\User Data appears only as unticked Review with a bookmark/login warning.
  - Install Monitor runs purely in user mode (no kernel drivers): NTFS USN Change Journal when
    elevated, fast folder snapshot diff otherwise, plus strict OS noise filtering.
  - Hunter Mode inspects running windows / dropped .exe/.lnk (Open Folder, Properties, Show in
    Uninstaller/Startup, VirusTotal hash link, confirmed Close Process, and Forced Uninstall Scan).
  - Locked files "Close this program" asks politely first (5 s wait); forced end needs a second
    confirmation; never offered for system/critical processes or this app.

COMMAND LINE (no window)
  CleanPC-Pro.exe --dryrun [--drives C,D | --all-drives]
  CleanPC-Pro.exe --auto --safe [--drives C]      deletes the pre-ticked safe items only
  CleanPC-Pro.exe --selftest                      built-in tests in throwaway folders/keys
  CleanPC-Pro.exe --bench-index [C]               read-only VolumeIndex speed & RAM benchmark
  CleanPC-Pro.exe --tab <index|slug>              open directly on a specific sidebar view

PERFORMANCE & ICONS (v1.9.0)
  - Shared compact in-memory VolumeIndex ("Scan Once, Query Everywhere") with parallel NTFS MFT
    reading, live USN Change Journal delta sync, automatic 10-minute idle eviction, zero on-disk
    index database, and a one-click "Release RAM" button in Disk Analyzer.
  - Real installed app, UWP/MSIX logo, executable, and shell file-type icons across all modules.
  - Hidden sidebar scrollbar (smooth mouse-wheel scrolling stays active) and sleek thin scrollbars.

FILES IT WRITES
  CleanPC-Pro-log.txt (next to the exe; previous run kept as .old)
  %APPDATA%\CleanPC-Pro\ (or .\CleanPC-Pro-Data\ when portable.flag sits next to the exe):
    settings.json, history.json, cleanings.json, snapshots.json, relocations.json,
    backups.json, backups\*.reg, install-logs\*.json

PRIVACY & UPDATES
  No telemetry. The only network use is the "Check for updates..." button (top right header and
  Settings), and only when you click it.
