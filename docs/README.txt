PC Cache Cleaner Pro 1.4.0
===========================

One file: CleanPC-Pro.exe. Nothing to install (it uses the .NET Framework 4.8 that ships with
Windows 10 and 11). Double-click it, accept the Administrator prompt, and it lists what it found.

Development has consolidated into Pro. The earlier PowerShell Standard edition (v1.2.1) stays
archived on GitHub Releases at https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner.

WHAT IT DELETES
  Only regenerable cache and temp data: browser/app caches, GPU shader caches, Windows temp and
  update download caches, crash dumps, package-manager caches, AI agent / updater caches, VS Code
  obsolete extensions, Scoop old versions, and stale developer build folders. Everything is shown
  with its real size (hardlink-aware) and plain-English hover description - nothing is hidden -
  and RISKY / REVIEW items start unticked.

WHAT IT NEVER TOUCHES
  Personal files, browser sessions/cookies/logins/history/bookmarks/passwords, installed programs
  and their settings, saved games. Locked files are skipped, not forced. Junctions/symlinks are
  never followed. Large files and duplicates are only ever sent to the Recycle Bin, and only the
  ones YOU tick.

SIDEBAR MODULES
  Collapsible grouped left sidebar (Ctrl+B to collapse, Ctrl+K to filter, F6 to cycle focus):
  Cleanup, Space growth, Large files, Duplicates, Dev projects, Dev cache relocator, Startup,
  Space history, Security check, Report-only, Who is using space, Other profiles, and Settings.
  You can hide unused modules in Settings.

SPACE GROWTH ANALYZER
  Live 24h / 7d / 30d recent-write scan plus automatic daily folder snapshots (snapshots.json)
  to show what is refilling your drive, linked from the low-space and space-drop banners.

DEV CACHE RELOCATOR
  Moves supported dev caches off C: onto another fixed drive (pnpm, npm, bun, uv, pip, go,
  cargo/rustup, fnm, gradle, nuget, huggingface). Verifies copied file counts and bytes, saves
  the previous setting for one-click Revert, and never auto-deletes the old copy on C:.

LOCKED FILES (Cleanup view)
  Files skipped because a program holds them are grouped per program using Windows Restart
  Manager (including UnauthorizedAccessException / memory-mapped DLLs and hardlink notes).
  Optional per-program "Close this program" asks politely first (5 s wait); forced end needs a
  second confirmation. Never offered for system/critical processes or this program, never run
  automatically or in bulk. After closing, press "Retry skipped items".

SETTINGS & PORTABLE MODE
  Theme (Light/Dark/System), font scaling (100/115/130%), row density, module visibility,
  low-space warning threshold, daily snapshots, hardlink-aware sizing, portable mode
  (portable.flag keeps settings/logs/history next to the EXE), export/import settings,
  exclusions, schedule, and opt-in beta update checking.

COMMAND LINE (no window)
  CleanPC-Pro.exe --dryrun [--drives C,D | --all-drives]
  CleanPC-Pro.exe --auto --safe [--drives C]      deletes the pre-ticked safe items only
  CleanPC-Pro.exe --selftest                      built-in tests in a throwaway folder
  CleanPC-Pro.exe --tab <index|slug>              open directly on a specific sidebar view

FILES IT WRITES
  CleanPC-Pro-log.txt (next to the exe; previous run kept as .old)
  %APPDATA%\CleanPC-Pro\ (or .\data\ in portable mode):
    settings.json, history.json, cleanings.json, snapshots.json, relocations.json

PRIVACY & UPDATES
  No telemetry. The only network use is the "Check for updates..." button (always in the top
  right header and in Settings), and only when you click it.
