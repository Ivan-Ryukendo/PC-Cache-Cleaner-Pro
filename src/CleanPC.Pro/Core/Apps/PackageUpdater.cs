using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanPC.Pro
{
    /// <summary>Represents a package with an available update reported by winget or scoop.</summary>
    public class UpdatablePackage : ObservableObject, ITickable
    {
        bool _isChecked;
        string _statusText = "Available";

        public bool IsChecked { get { return _isChecked; } set { Set(ref _isChecked, value); } }
        public string Source { get; set; } = "";
        public string Name { get; set; } = "";
        public string Id { get; set; } = "";
        public string CurrentVersion { get; set; } = "";
        public string AvailableVersion { get; set; } = "";
        public string StatusText { get { return _statusText; } set { Set(ref _statusText, value); } }
        public string RiskText { get; set; } = "Optional";

        public string TooltipTitle { get; set; } = "";
        public string TooltipWhat { get; set; } = "";
        public string TooltipImpact { get; set; } = "";
        public string TooltipRecommendation { get; set; } = "";
        public string TooltipPaths { get; set; } = "";
    }

    /// <summary>Checks for and applies bulk package updates via winget and scoop.</summary>
    public static class PackageUpdater
    {
        const int CheckTimeoutMs = 90 * 1000;
        const int UpdateTimeoutMs = 10 * 60 * 1000;

        static readonly Regex AnsiRegex = new Regex(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
        static readonly Regex SafePackageIdRegex = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}\z", RegexOptions.Compiled);

        static readonly Regex WingetNameCol = new Regex(@"\bName\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetIdCol = new Regex(@"\bId\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetVersionCol = new Regex(@"\bVersion\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetAvailableCol = new Regex(@"\bAvailable\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetSourceCol = new Regex(@"\bSource\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetFooterRegex = new Regex(@"^\d+\s+upgrades?\s+available\.?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WingetPkgCountRegex = new Regex(@"^\d+\s+package\(s\)\s+have\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static readonly Regex ScoopNameCol = new Regex(@"\bName\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ScoopInstalledCol = new Regex(@"\bInstalled\s+Version\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ScoopLatestCol = new Regex(@"\bLatest\s+Version\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ScoopMissingCol = new Regex(@"\bMissing\s+Dependencies\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ScoopInfoCol = new Regex(@"\bInfo\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        struct WingetColumns
        {
            public int Name;
            public int Id;
            public int Version;
            public int Available;
            public int Source;
        }

        struct ScoopColumns
        {
            public int Name;
            public int Installed;
            public int Latest;
            public int Missing;
            public int Info;
        }

        /// <summary>Validates that a package ID or name contains only safe characters (no shell metacharacters, quotes, spaces, or newlines).</summary>
        public static bool IsSafePackageId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            return SafePackageIdRegex.IsMatch(id);
        }

        /// <summary>Parses fixed-width table output from <c>winget upgrade</c>.</summary>
        public static List<UpdatablePackage> ParseWingetUpgradeOutput(string text)
        {
            var results = new List<UpdatablePackage>();
            if (string.IsNullOrEmpty(text)) return results;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = SplitLogicalLines(text);

            WingetColumns pendingCols = default(WingetColumns);
            bool hasPendingHeader = false;
            WingetColumns activeCols = default(WingetColumns);
            bool inTable = false;

            foreach (string rawLine in lines)
            {
                string line = rawLine ?? "";
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || IsNoiseLine(trimmed)) continue;

                if (inTable)
                {
                    if (IsWingetFooter(trimmed))
                    {
                        inTable = false;
                        hasPendingHeader = false;
                        continue;
                    }
                    if (IsSolidDashSeparator(trimmed)) continue;

                    WingetColumns nextHeader;
                    if (TryParseWingetHeader(line, out nextHeader))
                    {
                        pendingCols = nextHeader;
                        hasPendingHeader = true;
                        inTable = false;
                        continue;
                    }

                    if (line.Length <= activeCols.Available) continue;

                    string name = Slice(line, activeCols.Name, activeCols.Id);
                    string id = Slice(line, activeCols.Id, activeCols.Version);
                    string ver = Slice(line, activeCols.Version, activeCols.Available);
                    string avail = activeCols.Source >= 0
                        ? Slice(line, activeCols.Available, activeCols.Source)
                        : Slice(line, activeCols.Available, line.Length);
                    string rawSource = activeCols.Source >= 0
                        ? Slice(line, activeCols.Source, line.Length)
                        : "winget";

                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(ver) || string.IsNullOrWhiteSpace(avail))
                        continue;
                    if (IsAllDashes(ver) || IsAllDashes(avail))
                        continue;
                    if (string.IsNullOrWhiteSpace(name)) name = id;
                    if (!seenIds.Add(id)) continue;

                    string note = "";
                    if (!string.IsNullOrEmpty(rawSource) && !string.Equals(rawSource, "winget", StringComparison.OrdinalIgnoreCase))
                        note = "Reported sub-source: " + rawSource + ".";

                    results.Add(CreatePackage("winget", name, id, ver, avail, "Available", note));
                    continue;
                }

                if (hasPendingHeader && IsSolidDashSeparator(trimmed))
                {
                    activeCols = pendingCols;
                    inTable = true;
                    hasPendingHeader = false;
                    continue;
                }

                WingetColumns hdr;
                if (TryParseWingetHeader(line, out hdr))
                {
                    pendingCols = hdr;
                    hasPendingHeader = true;
                }
                else
                {
                    hasPendingHeader = false;
                }
            }

            return results;
        }

        /// <summary>Parses fixed-width table output from modern <c>scoop status</c>.</summary>
        public static List<UpdatablePackage> ParseScoopStatusOutput(string text)
        {
            var results = new List<UpdatablePackage>();
            if (string.IsNullOrEmpty(text)) return results;

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = SplitLogicalLines(text);

            ScoopColumns pendingCols = default(ScoopColumns);
            bool hasPendingHeader = false;
            ScoopColumns activeCols = default(ScoopColumns);
            bool inTable = false;

            foreach (string rawLine in lines)
            {
                string line = rawLine ?? "";
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || IsNoiseLine(trimmed)) continue;

                if (trimmed.IndexOf("Everything is ok!", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    inTable = false;
                    hasPendingHeader = false;
                    continue;
                }

                if (inTable)
                {
                    if (IsScoopFooter(trimmed))
                    {
                        inTable = false;
                        hasPendingHeader = false;
                        continue;
                    }
                    if (IsDashedSeparatorWithSpaces(trimmed)) continue;

                    ScoopColumns nextHeader;
                    if (TryParseScoopHeader(line, out nextHeader))
                    {
                        pendingCols = nextHeader;
                        hasPendingHeader = true;
                        inTable = false;
                        continue;
                    }

                    if (line.Length <= activeCols.Latest) continue;

                    string name = Slice(line, activeCols.Name, activeCols.Installed);
                    string installed = Slice(line, activeCols.Installed, activeCols.Latest);
                    int latestEnd = activeCols.Missing >= 0
                        ? activeCols.Missing
                        : (activeCols.Info >= 0 ? activeCols.Info : line.Length);
                    string latest = Slice(line, activeCols.Latest, latestEnd);
                    string missing = activeCols.Missing >= 0
                        ? Slice(line, activeCols.Missing, activeCols.Info >= 0 ? activeCols.Info : line.Length)
                        : "";
                    string info = activeCols.Info >= 0 ? Slice(line, activeCols.Info, line.Length) : "";

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(latest))
                        continue;
                    if (IsAllDashes(installed) || IsAllDashes(latest))
                        continue;
                    if (!seenNames.Add(name)) continue;

                    string status = info.IndexOf("Held", StringComparison.OrdinalIgnoreCase) >= 0 ? "Held" : "Available";
                    var noteParts = new List<string>();
                    if (!string.IsNullOrEmpty(missing)) noteParts.Add("Missing dependencies: " + missing);
                    if (!string.IsNullOrEmpty(info)) noteParts.Add("Info: " + info);

                    results.Add(CreatePackage("scoop", name, name, installed, latest, status, string.Join(" ", noteParts)));
                    continue;
                }

                if (hasPendingHeader && IsDashedSeparatorWithSpaces(trimmed))
                {
                    activeCols = pendingCols;
                    inTable = true;
                    hasPendingHeader = false;
                    continue;
                }

                ScoopColumns hdr;
                if (TryParseScoopHeader(line, out hdr))
                {
                    pendingCols = hdr;
                    hasPendingHeader = true;
                }
                else
                {
                    hasPendingHeader = false;
                }
            }

            return results;
        }

        /// <summary>Queries winget and scoop for available updates, gracefully handling missing tools.</summary>
        public static List<UpdatablePackage> CheckUpdates(CancellationToken ct, out string summary)
        {
            var results = new List<UpdatablePackage>();
            var checkedSources = new List<string>();
            var counts = new List<string>();
            var notes = new List<string>();

            string wingetExe = FindWingetPath();
            if (wingetExe != null && !ct.IsCancellationRequested)
            {
                int exitCode;
                string stdout, stderr;
                bool started = RunUtf8(wingetExe, "upgrade --include-unknown --accept-source-agreements", CheckTimeoutMs, ct, out exitCode, out stdout, out stderr);
                if (started && !ct.IsCancellationRequested)
                {
                    checkedSources.Add("winget");
                    var parsed = ParseWingetUpgradeOutput(stdout);
                    results.AddRange(parsed);
                    counts.Add("winget: " + parsed.Count);

                    if (parsed.Count == 0 && exitCode != 0 && !IsWingetNoUpdatesOutput(stdout, stderr))
                    {
                        string reason = FirstNonEmptyLine(stderr, stdout);
                        if (!string.IsNullOrEmpty(reason)) notes.Add("winget: " + Truncate(reason, 90));
                    }
                    Log.Write("PKGUPDATE check winget exit=" + exitCode + " found=" + parsed.Count);
                }
                else if (!started)
                {
                    Log.Write("PKGUPDATE winget found at '" + wingetExe + "' but failed to start.");
                }
            }

            string scoopCmd = FindScoopPath();
            if (scoopCmd != null && !ct.IsCancellationRequested)
            {
                string psArgs = "-NoProfile -NonInteractive -Command \"& '" + EscapePowerShellSingleQuoted(scoopCmd) + "' status\"";
                int exitCode;
                string stdout, stderr;
                bool started = RunUtf8("powershell.exe", psArgs, CheckTimeoutMs, ct, out exitCode, out stdout, out stderr);
                if (started && !ct.IsCancellationRequested)
                {
                    checkedSources.Add("scoop");
                    var parsed = ParseScoopStatusOutput(stdout);
                    results.AddRange(parsed);
                    counts.Add("scoop: " + parsed.Count);

                    if (parsed.Count == 0 && exitCode != 0 && stdout.IndexOf("Everything is ok!", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        string reason = FirstNonEmptyLine(stderr, stdout);
                        if (!string.IsNullOrEmpty(reason)) notes.Add("scoop: " + Truncate(reason, 90));
                    }
                    Log.Write("PKGUPDATE check scoop exit=" + exitCode + " found=" + parsed.Count);
                }
                else if (!started)
                {
                    Log.Write("PKGUPDATE scoop found at '" + scoopCmd + "' but failed to start.");
                }
            }

            if (ct.IsCancellationRequested)
            {
                summary = "Update check cancelled.";
                return results;
            }

            if (checkedSources.Count == 0)
            {
                summary = "Neither winget nor scoop was found on this PC. Install App Installer (winget) or Scoop to check for app updates.";
                return results;
            }

            if (results.Count == 0)
                summary = "All checked apps are up to date (" + string.Join(", ", checkedSources) + ").";
            else
                summary = "Found " + results.Count + " update(s) (" + string.Join(", ", counts) + ").";

            if (notes.Count > 0)
                summary += " Notes: " + string.Join("; ", notes);

            return results;
        }

        /// <summary>Updates the selected packages one by one after validating package IDs.</summary>
        public static void UpdateSelected(IEnumerable<UpdatablePackage> selected, IProgress<string> prog, CancellationToken ct, out int updated, out List<string> logLines)
        {
            updated = 0;
            logLines = new List<string>();
            if (selected == null) return;

            string wingetExe = null;
            string scoopCmd = null;
            bool lookedUpWinget = false;
            bool lookedUpScoop = false;

            foreach (var pkg in selected)
            {
                if (pkg == null) continue;
                if (ct.IsCancellationRequested)
                {
                    pkg.StatusText = "Cancelled";
                    logLines.Add("CANCEL requested before updating remaining packages.");
                    break;
                }

                string source = (pkg.Source ?? "").Trim().ToLowerInvariant();
                string rawId = source == "scoop"
                    ? (string.IsNullOrWhiteSpace(pkg.Id) ? pkg.Name : pkg.Id)
                    : pkg.Id;
                string id = (rawId ?? "").Trim();

                if (!IsSafePackageId(id))
                {
                    pkg.StatusText = "Skipped (invalid ID)";
                    string msg = "SKIP [" + (source.Length > 0 ? source : "?") + "] unsafe or invalid package ID: " + SanitizeForLog(id);
                    logLines.Add(msg);
                    Log.Write("PKGUPDATE " + msg);
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(pkg.Name) ? id : pkg.Name;
                if (prog != null) prog.Report("Updating " + label + " via " + source + "...");
                pkg.StatusText = "Updating...";

                int exitCode;
                string stdout = "";
                string stderr = "";
                bool started;

                if (source == "winget")
                {
                    if (!lookedUpWinget) { wingetExe = FindWingetPath() ?? "winget.exe"; lookedUpWinget = true; }
                    string args = "upgrade --id \"" + id + "\" --exact --accept-package-agreements --accept-source-agreements";
                    started = RunUtf8(wingetExe, args, UpdateTimeoutMs, ct, out exitCode, out stdout, out stderr);
                }
                else if (source == "scoop")
                {
                    if (!lookedUpScoop) { scoopCmd = FindScoopPath(); lookedUpScoop = true; }
                    if (scoopCmd == null)
                    {
                        pkg.StatusText = "Failed (scoop missing)";
                        string missMsg = "FAIL [scoop] " + id + " : scoop executable not found.";
                        logLines.Add(missMsg);
                        Log.Write("PKGUPDATE " + missMsg);
                        continue;
                    }
                    string psArgs = "-NoProfile -NonInteractive -Command \"& '" + EscapePowerShellSingleQuoted(scoopCmd) + "' update " + id + "\"";
                    started = RunUtf8("powershell.exe", psArgs, UpdateTimeoutMs, ct, out exitCode, out stdout, out stderr);
                }
                else
                {
                    pkg.StatusText = "Skipped (unknown source)";
                    string unkMsg = "SKIP unknown package source: " + SanitizeForLog(source) + " (" + id + ")";
                    logLines.Add(unkMsg);
                    Log.Write("PKGUPDATE " + unkMsg);
                    continue;
                }

                if (ct.IsCancellationRequested)
                {
                    pkg.StatusText = "Cancelled";
                    string cMsg = "CANCEL [" + source + "] " + id;
                    logLines.Add(cMsg);
                    Log.Write("PKGUPDATE " + cMsg);
                    break;
                }

                if (started && exitCode == 0)
                {
                    updated++;
                    pkg.StatusText = "Updated";
                    string okMsg = "OK   [" + source + "] " + id + "  " + pkg.CurrentVersion + " -> " + pkg.AvailableVersion;
                    logLines.Add(okMsg);
                    Log.Write("PKGUPDATE " + okMsg);
                }
                else
                {
                    pkg.StatusText = started ? ("Failed (" + exitCode + ")") : "Failed (start error)";
                    string reason = Truncate(FirstNonEmptyLine(stderr, stdout), 140);
                    string failMsg = "FAIL [" + source + "] " + id + " exit=" + exitCode + (reason.Length > 0 ? " : " + reason : "");
                    logLines.Add(failMsg);
                    Log.Write("PKGUPDATE " + failMsg);
                }
            }
        }

        static UpdatablePackage CreatePackage(string source, string name, string id, string currentVer, string availableVer, string status, string extraNote)
        {
            string rec = status == "Held"
                ? "This scoop package is currently held. Only update if you intend to upgrade past the hold."
                : "Optional — tick this package if you want to upgrade it. Close the app first if it is currently running.";
            if (!string.IsNullOrEmpty(extraNote)) rec += " " + extraNote;

            return new UpdatablePackage
            {
                IsChecked = false,
                Source = source,
                Name = name,
                Id = id,
                CurrentVersion = currentVer,
                AvailableVersion = availableVer,
                StatusText = status,
                RiskText = "Optional",
                TooltipTitle = name + " (" + source + ")",
                TooltipWhat = "Update available for " + id + " via " + source + ": " + currentVer + " → " + availableVer + ".",
                TooltipImpact = "Downloads and installs the newer version of this app using " + source + ". Running instances may be closed or ask to restart.",
                TooltipRecommendation = rec,
                TooltipPaths = "Source: " + source + "   ID: " + id + "   Installed: " + currentVer + "   Available: " + availableVer
            };
        }

        static bool TryParseWingetHeader(string line, out WingetColumns cols)
        {
            cols = default(WingetColumns);
            cols.Source = -1;

            Match mName = WingetNameCol.Match(line);
            if (!mName.Success) return false;
            Match mId = WingetIdCol.Match(line, mName.Index + mName.Length);
            if (!mId.Success) return false;
            Match mVer = WingetVersionCol.Match(line, mId.Index + mId.Length);
            if (!mVer.Success) return false;
            Match mAvail = WingetAvailableCol.Match(line, mVer.Index + mVer.Length);
            if (!mAvail.Success) return false;
            Match mSrc = WingetSourceCol.Match(line, mAvail.Index + mAvail.Length);

            cols.Name = mName.Index;
            cols.Id = mId.Index;
            cols.Version = mVer.Index;
            cols.Available = mAvail.Index;
            cols.Source = mSrc.Success ? mSrc.Index : -1;
            return true;
        }

        static bool TryParseScoopHeader(string line, out ScoopColumns cols)
        {
            cols = default(ScoopColumns);
            cols.Missing = -1;
            cols.Info = -1;

            Match mName = ScoopNameCol.Match(line);
            if (!mName.Success) return false;
            Match mInst = ScoopInstalledCol.Match(line, mName.Index + mName.Length);
            if (!mInst.Success) return false;
            Match mLatest = ScoopLatestCol.Match(line, mInst.Index + mInst.Length);
            if (!mLatest.Success) return false;
            Match mMissing = ScoopMissingCol.Match(line, mLatest.Index + mLatest.Length);
            int infoStart = mMissing.Success ? (mMissing.Index + mMissing.Length) : (mLatest.Index + mLatest.Length);
            Match mInfo = ScoopInfoCol.Match(line, infoStart);

            cols.Name = mName.Index;
            cols.Installed = mInst.Index;
            cols.Latest = mLatest.Index;
            cols.Missing = mMissing.Success ? mMissing.Index : -1;
            cols.Info = mInfo.Success ? mInfo.Index : -1;
            return true;
        }

        static List<string> SplitLogicalLines(string text)
        {
            var result = new List<string>();
            string normalized = text.Replace("\r\n", "\n");
            string[] physical = normalized.Split('\n');
            foreach (string raw in physical)
            {
                string seg = raw;
                if (seg.IndexOf('\r') >= 0)
                {
                    string[] frames = seg.Split('\r');
                    seg = "";
                    for (int i = frames.Length - 1; i >= 0; i--)
                    {
                        if (!string.IsNullOrWhiteSpace(frames[i]))
                        {
                            seg = frames[i];
                            break;
                        }
                    }
                }
                if (seg.IndexOf('\x1B') >= 0) seg = AnsiRegex.Replace(seg, "");
                result.Add(seg);
            }
            return result;
        }

        static bool IsNoiseLine(string trimmed)
        {
            if (trimmed.Length <= 2)
            {
                bool spinner = true;
                for (int i = 0; i < trimmed.Length; i++)
                {
                    char ch = trimmed[i];
                    if (ch != '-' && ch != '\\' && ch != '|' && ch != '/' && ch != ' ')
                    {
                        spinner = false;
                        break;
                    }
                }
                if (spinner) return true;
            }

            if (trimmed.IndexOf('\u2588') >= 0 || trimmed.IndexOf('\u2592') >= 0 || trimmed.IndexOf('\u2591') >= 0 || trimmed.IndexOf('\u2593') >= 0)
                return true;

            return false;
        }

        static bool IsSolidDashSeparator(string trimmed)
        {
            if (trimmed.Length < 10) return false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] != '-') return false;
            }
            return true;
        }

        static bool IsDashedSeparatorWithSpaces(string trimmed)
        {
            if (trimmed.Length < 4) return false;
            int dashes = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch == '-') dashes++;
                else if (ch != ' ' && ch != '\t') return false;
            }
            return dashes >= 4;
        }

        static bool IsAllDashes(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '-') return false;
            }
            return true;
        }

        static bool IsWingetFooter(string trimmed)
        {
            return WingetFooterRegex.IsMatch(trimmed) ||
                   WingetPkgCountRegex.IsMatch(trimmed) ||
                   trimmed.StartsWith("The following packages", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("No installed package found", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("No applicable upgrade", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsScoopFooter(string trimmed)
        {
            return trimmed.StartsWith("WARN ", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("INFO ", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("Scoop is ", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("Updates are available", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("These apps ", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("Install failed", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsWingetNoUpdatesOutput(string stdout, string stderr)
        {
            string combined = (stdout ?? "") + "\n" + (stderr ?? "");
            return combined.IndexOf("No installed package found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   combined.IndexOf("No applicable upgrade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   combined.IndexOf("No available upgrade", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string Slice(string line, int start, int end)
        {
            if (line == null || start < 0 || start >= line.Length) return "";
            if (end < 0 || end > line.Length) end = line.Length;
            if (end <= start) return "";
            return line.Substring(start, end - start).Trim();
        }

        static string FindWingetPath()
        {
            string onPath = FindOnPath("winget.exe");
            if (onPath != null) return onPath;

            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                {
                    string candidate = Path.Combine(local, "Microsoft", "WindowsApps", "winget.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }

            return null;
        }

        static string FindScoopPath()
        {
            string onPath = FindOnPath("scoop.cmd") ?? FindOnPath("scoop.exe");
            if (onPath != null) return onPath;

            try
            {
                string scoopRoot = Environment.GetEnvironmentVariable("SCOOP");
                if (!string.IsNullOrEmpty(scoopRoot))
                {
                    string c = Path.Combine(scoopRoot, "shims", "scoop.cmd");
                    if (File.Exists(c)) return c;
                }

                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile))
                {
                    string c = Path.Combine(profile, "scoop", "shims", "scoop.cmd");
                    if (File.Exists(c)) return c;
                }
            }
            catch { }

            return null;
        }

        static string FindOnPath(string fileName)
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                if (string.IsNullOrEmpty(pathEnv)) return null;
                foreach (string rawDir in pathEnv.Split(';'))
                {
                    string dir = (rawDir ?? "").Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    try
                    {
                        string candidate = Path.Combine(dir, fileName);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        static bool RunUtf8(string file, string args, int timeoutMs, CancellationToken ct, out int exitCode, out string stdout, out string stderr)
        {
            exitCode = -1;
            stdout = "";
            stderr = "";
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;

                    var outSb = new StringBuilder();
                    var errSb = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (outSb) outSb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (errSb) errSb.AppendLine(e.Data); };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    var sw = Stopwatch.StartNew();
                    while (!p.WaitForExit(200))
                    {
                        if (ct.IsCancellationRequested || sw.ElapsedMilliseconds >= timeoutMs)
                        {
                            try { p.Kill(); } catch { }
                            lock (outSb) stdout = outSb.ToString();
                            lock (errSb) stderr = errSb.ToString() + (ct.IsCancellationRequested ? "\r\n[cancelled]" : "\r\n[timed out]");
                            return true;
                        }
                    }

                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    lock (outSb) stdout = outSb.ToString();
                    lock (errSb) stderr = errSb.ToString();
                    return true;
                }
            }
            catch (Exception e)
            {
                stderr = "[failed to start " + file + ": " + e.Message + "]";
                return false;
            }
        }

        static string FirstNonEmptyLine(string primary, string fallback)
        {
            foreach (string src in new[] { primary, fallback })
            {
                if (string.IsNullOrEmpty(src)) continue;
                foreach (string line in SplitLogicalLines(src))
                {
                    string t = line.Trim();
                    if (t.Length > 0 && !IsNoiseLine(t)) return t;
                }
            }
            return "";
        }

        static string EscapePowerShellSingleQuoted(string value)
        {
            return (value ?? "").Replace("'", "''");
        }

        static string SanitizeForLog(string value)
        {
            return (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max - 3) + "...";
        }
    }
}
