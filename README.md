# PC Cache Cleaner Pro

A portable Windows 10/11 cache, temp, growth-diagnosis, and dev-cache relocation utility with a modern grouped left-sidebar UI, built with C# / WPF on .NET Framework 4.8 (already part of Windows, nothing to install). As of **v1.4.0**, development has **consolidated into Pro** — [PC Cache Cleaner (Standard)](https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner) remains archived at `v1.2.1` on GitHub Releases.

> **v1.4.0 (first stable release).** Run with `--dryrun` first if you want to inspect the scan list before cleaning. Personal files, browser logins/cookies/history/bookmarks/passwords, installed programs, and saved games are never deleted.

## What it does

| Sidebar Module | What you get |
|---|---|
| **Cleanup** | Auto-detected GPU / browser / app / dev / AI-agent / Electron updater / VS Code `.obsolete` / Scoop / Windows caches with **hardlink-aware sizing**, color + icon + text **SafetyBadge pills**, plain-English hover explanation cards, *Select safe*, presets (Safe only / Developer / Deep clean / Custom), double-click a row for paths, and future-proof generic bloat detectors. Risky and review items start unticked. |
| **Cleanup > Locked files** | Files skipped because a program holds them are grouped **per program** (name, PID, file count, estimated bytes) via Windows Restart Manager — **including `UnauthorizedAccessException` / memory-mapped DLLs and hardlink notes** (such as `uv\cache` into running tools). Optional, per-program *Close this program* (polite close first, forced end requires a second confirmation; never offered for system/critical processes or this app) and *Retry skipped items*. |
| **Space growth** | Live **24h / 7d / 30d** recent-write scan plus automatic daily folder snapshots (`snapshots.json` diffing) to show exactly what is refilling a drive, with plain-English explanations, *SafetyBadge* pills, and a *"See what grew →"* link directly from the low-space and space-drop banners. |
| **Large files** | Biggest files per selected drive; *Open location*; ticked files go to the **Recycle Bin only**. |
| **Duplicates** | Hardlink-aware duplicate finder (size -> partial hash -> full SHA-256). Same NTFS file index entries are not falsely flagged as duplicates. Never auto-selected, keeps at least one copy per group, Recycle Bin only. |
| **Dev projects** | Stale `node_modules`, Rust `target`, `.venv`, `__pycache__`, `.gradle`, `build` folders untouched for N days (adjustable). Regenerable only, unticked by default. |
| **Dev cache relocator** | Safely move heavy dev caches & toolchains off `C:` onto another fixed drive (`pnpm`, `npm`, `bun`, `uv`, `pip`, `go`, `cargo`/`rustup`, `fnm`, `gradle`, `nuget`, `huggingface`). Guarded by `RelocateGuard`, backs up prior env/config values for one-click **Revert**, copies and verifies byte/file counts before offering cleanup of the old copy (never auto-deleted), and broadcasts `WM_SETTINGCHANGE`. |
| **Startup** | Run keys, startup folders, and non-Microsoft scheduled tasks with publisher / signature. Disable / enable is **reversible** (`StartupApproved` / task disable); nothing is deleted. |
| **Space history** | Free space per drive at every run (chart + list) and a configurable drop warning. |
| **Security check** | Read-only heuristics (suspicious paths, look-alike system names, unsigned processes, hidden persistence, sustained CPU), SHA-256 and *Check on VirusTotal* (opens hash page — **nothing is uploaded**), network connections, Defender status, browser extension names. |
| **Report-only** | Big virtual disks (WSL/Docker/Application Guard/WSA), shadow copies, fnm Node versions, orphaned profile folders, and protected AI stores — shown with exact admin commands as text, never run automatically. Includes maintenance launchers (DISM component cleanup, Storage Sense, Disk Cleanup) that ask first. |
| **Who is using space** | Read-only running-program disk usage map (install folder + likely AppData / ProgramData folders), biggest first, *Open location*, Cancel button, junctions never followed. |
| **Other profiles** | Opt-in, DANGER ZONE: other Windows accounts' profiles; requires typing the profile name; deleted via `Win32_UserProfile`. |
| **Settings** | Categorized settings: **General & Appearance** (Light/Dark/System theme, 100/115/130% font scale, comfortable/compact row density, collapsible sidebar), **Modules** (show/hide sidebar sections you don't use), **Scanning & Growth** (low-space warning threshold, automatic daily snapshot toggle & retention, hardlink-aware sizing), **Portable mode** (`portable.flag` keeps settings/logs/history next to the EXE), **Export / Import settings**, **Exclusions**, **History**, **Schedule**, and **Updates** (opt-in beta checkbox). |

## Navigation & accessibility

- **Collapsible grouped left sidebar** (`Width="228"` expanded, `"56"` icon rail collapsed; toggle with `Ctrl+B`), live quick-filter (`Ctrl+K`), `F6` landmark cycling, and live badges/busy indicators.
- **Accessible SafetyBadge pills:** Every risk label combines **color + vector icon + text** (`Safe`, `Optional`, `Risky`, `Protected`) using pure WPF `<Geometry>` vector icons (`Icons.xaml`) — never icon fonts or emojis.
- **Persistent in-app updater:** Always available from the top-right **Check for updates...** button and in Settings. Strictly user-clicked (zero automatic network calls, zero telemetry), with an opt-in pre-release/beta checkbox.

Also supports headless CLI:
`CleanPC-Pro.exe --dryrun | --auto --safe [--drives C,D | --all-drives] [--tab <index|slug>]`

## Safety contract

Deletes cache/temp **contents** only, keeping folders. **Never** touches personal files, browser
sessions/cookies/logins/history/bookmarks/passwords, installed programs/settings, or saved games.
Locked files are skipped and diagnosed (`SKIP path: reason`, plus Restart Manager for `UnauthorizedAccessException` / sharing violations), junctions/symlinks are never followed, and system/personal paths are refused by `CleanGuard` **at delete time** (`RelocateGuard` separately protects destination selection and old-copy cleanup for dev cache relocation). Nothing deletable is hidden before deletion. *Cancel* stops between items.

**Closing programs (Pro only).** The security check never kills processes. The only place Pro can end a process is *Locked files*, one program at a time, after explicit confirmation (and a second confirmation for forced termination). Never used by `--auto`, schedules, or the updater. No telemetry.

## Relationship to the Standard edition

Development has **consolidated into PC Cache Cleaner Pro**. The earlier PowerShell edition ([`Ivan-Ryukendo/PC-Cache-Cleaner`](https://github.com/Ivan-Ryukendo/PC-Cache-Cleaner)) remains archived at `v1.2.1` on GitHub Releases for anyone who wants the small PowerShell script. Users of Standard `v1.2.1` who click **Check for updates** will automatically see **Pro v1.4.0** under *Upgrade to Pro (free)*.

## Build

Everything (SDK, NuGet caches, `TEMP`) lives on **drive F:** — nothing is installed on `C:`.

```powershell
# one-time: install the SDK into F:\Dev\tools\dotnet with Microsoft's dotnet-install.ps1 (-InstallDir F:\Dev\tools\dotnet)
. .\env.ps1            # session-level env vars only (DOTNET_CLI_HOME, NUGET_PACKAGES, TEMP on F:)
.\build.ps1            # -> dist\CleanPC-Pro.exe   (add -SelfTest to run the built-in tests + EXE icon check)
```

`build.ps1` verifies embedded multi-size **16 / 32 / 48 / 256 px** icons in `CleanPC-Pro.exe` after every build. `env.ps1` does not modify `PATH` permanently or any machine setting.

Tests: `CleanPC-Pro.exe --selftest` exercises `CleanGuard`, `RelocateGuard`, `SafetyClassifier`, hardlink-aware sizing/dedup, `ItemExplainer`, vector `Icons.xaml`, beta-capable updater, Restart Manager lock diagnosis with a real child process, graceful close and retry, growth analyzer & snapshot diffing, dev cache copy verification, settings JSON round-trip, storage owners, duplicate finder, large-file scan, stale projects, runner, and startup toggle in throwaway folders only.

## License

MIT — see [LICENSE](LICENSE).
