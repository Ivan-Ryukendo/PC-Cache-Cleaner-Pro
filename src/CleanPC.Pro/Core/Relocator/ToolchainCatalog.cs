using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    public enum ConfigMechanism { UserEnvVar, PnpmConfig, NpmConfig, GoEnv }

    public class ToolchainItem : ObservableObject
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public ConfigMechanism Mechanism { get; set; }
        public string EnvVarName { get; set; }
        public string ConfigKey { get; set; }
        public string CandidateEnvPath { get; set; }
        public string DefaultSubfolder { get; set; }
        public string[] ActiveProcesses { get; set; } = new string[0];
        public string VerifyArgs { get; set; }
        public string VerifyTool { get; set; }
        public string CrossVolumeNote { get; set; }

        string _activePath = "";
        public string ActivePath { get { return _activePath; } set { if (Set(ref _activePath, value ?? "")) { Raise("TooltipPaths"); } } }

        string _oldRecordedPath = "";
        public string OldRecordedPath { get { return _oldRecordedPath; } set { Set(ref _oldRecordedPath, value ?? ""); } }

        long _sizeBytes = -1;
        public long SizeBytes { get { return _sizeBytes; } set { if (Set(ref _sizeBytes, value)) Raise("SizeText"); } }
        public string SizeText { get { return _sizeBytes < 0 ? "..." : Fmt.Size(_sizeBytes); } }

        bool _runningConflict;
        public bool RunningConflict { get { return _runningConflict; } set { if (Set(ref _runningConflict, value)) { Raise("RunningText"); Raise("RiskText"); } } }
        public string RunningText { get { return _runningConflict ? "Running" : "Idle"; } }

        bool _isOnSystemDrive;
        public bool IsOnSystemDrive { get { return _isOnSystemDrive; } set { if (Set(ref _isOnSystemDrive, value)) { Raise("DriveLabel"); Raise("RiskText"); } } }
        public string DriveLabel
        {
            get
            {
                if (string.IsNullOrEmpty(ActivePath) || ActivePath.Length < 2) return "-";
                string d = ActivePath.Substring(0, 2).ToUpperInvariant();
                return _isOnSystemDrive ? d + " (OS)" : d;
            }
        }

        bool _canRelocate;
        public bool CanRelocate { get { return _canRelocate; } set { Set(ref _canRelocate, value); } }

        bool _canCleanOld;
        public bool CanCleanOld { get { return _canCleanOld; } set { Set(ref _canCleanOld, value); } }

        string _verifiedDest = "";
        public string VerifiedDest { get { return _verifiedDest; } set { if (Set(ref _verifiedDest, value ?? "")) Raise("RiskText"); } }

        string _status = "";
        public string Status { get { return _status; } set { Set(ref _status, value ?? ""); } }

        ItemExplanation _exp;
        public ItemExplanation Explanation
        {
            get { return _exp; }
            set
            {
                if (Set(ref _exp, value))
                {
                    Raise("TooltipTitle");
                    Raise("TooltipWhat");
                    Raise("TooltipImpact");
                    Raise("TooltipRecommendation");
                    Raise("TooltipPaths");
                    Raise("RiskText");
                }
            }
        }

        public string TooltipTitle { get { return _exp != null && !string.IsNullOrEmpty(_exp.Title) ? _exp.Title : (Name ?? ""); } }
        public string TooltipWhat { get { return _exp != null && !string.IsNullOrEmpty(_exp.WhatItDoes) ? _exp.WhatItDoes : (Description ?? ""); } }
        public string TooltipImpact { get { return _exp != null ? _exp.ImpactIfDeleted : ""; } }
        public string TooltipRecommendation { get { return _exp != null ? _exp.Recommendation : ""; } }
        public string TooltipPaths { get { return _exp != null && !string.IsNullOrEmpty(_exp.PathPreview) ? _exp.PathPreview : (ActivePath ?? ""); } }

        public string RiskText
        {
            get
            {
                if (_runningConflict) return "Review";
                if (!string.IsNullOrEmpty(_verifiedDest) || (!string.IsNullOrEmpty(ActivePath) && !_isOnSystemDrive)) return "Safe";
                if (_isOnSystemDrive) return "Optional";
                return _exp != null && !string.IsNullOrEmpty(_exp.Badge) ? _exp.Badge : "Info";
            }
        }

        public string MechanismText
        {
            get
            {
                switch (Mechanism)
                {
                    case ConfigMechanism.PnpmConfig: return "pnpm config set " + ConfigKey;
                    case ConfigMechanism.NpmConfig: return "npm config set " + ConfigKey;
                    case ConfigMechanism.GoEnv: return "go env -w " + ConfigKey;
                    default: return "User env " + EnvVarName;
                }
            }
        }
    }

    public static class ToolchainCatalog
    {
        static string Env(string name) { return Environment.GetEnvironmentVariable(name) ?? ""; }

        static string UserEnv(string name)
        {
            try { return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? ""; }
            catch { return ""; }
        }

        static string ExpandSafe(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')); }
            catch { return path.Trim().Trim('"'); }
        }

        internal static bool IsProcessRunning(string[] names)
        {
            if (names == null || names.Length == 0) return false;
            var running = RunningProcessNames();
            return HasConflict(names, running);
        }

        static HashSet<string> RunningProcessNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try { set.Add(p.ProcessName); }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return set;
        }

        static bool HasConflict(string[] activeProcesses, HashSet<string> running)
        {
            if (activeProcesses == null || activeProcesses.Length == 0 || running == null || running.Count == 0) return false;
            foreach (var name in activeProcesses)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                string n = name.Trim();
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                if (running.Contains(n)) return true;
            }
            return false;
        }

        internal static string ResolveToolPath(string tool)
        {
            if (string.IsNullOrWhiteSpace(tool)) return null;
            string t = tool.Trim();
            try
            {
                if (Path.IsPathRooted(t)) return File.Exists(t) ? t : null;
            }
            catch { }

            bool hasExt = false;
            try { hasExt = !string.IsNullOrEmpty(Path.GetExtension(t)); } catch { }
            string[] exts = hasExt ? new[] { "" } : new[] { ".exe", ".cmd", ".bat" };

            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var rawDir in pathVar.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0) continue;
                foreach (var ext in exts)
                {
                    try
                    {
                        string cand = Path.Combine(dir, t + ext);
                        if (File.Exists(cand)) return cand;
                    }
                    catch { }
                }
            }

            // Common per-user install locations in case the app wasn't restarted after installing a tool.
            string u = Env("USERPROFILE"), l = Env("LOCALAPPDATA"), r = Env("APPDATA");
            var extraDirs = new[] {
                Path.Combine(l, "pnpm"),
                Path.Combine(r, "npm"),
                Path.Combine(u, @".cargo\bin"),
                Path.Combine(u, @".local\bin"),
                Path.Combine(u, @".bun\bin")
            };
            foreach (var dir in extraDirs)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                foreach (var ext in exts)
                {
                    try
                    {
                        string cand = Path.Combine(dir, t + ext);
                        if (File.Exists(cand)) return cand;
                    }
                    catch { }
                }
            }
            return null;
        }

        internal static bool RunTool(string tool, string args, IDictionary<string, string> envOverride, int timeoutMs, out int exitCode, out string stdout, out string stderr)
        {
            exitCode = -1;
            stdout = "";
            stderr = "";
            string resolved = ResolveToolPath(tool);
            if (string.IsNullOrEmpty(resolved))
            {
                stderr = "tool '" + tool + "' not found on PATH";
                return false;
            }

            try
            {
                bool isScript = resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                string fileName = isScript ? (Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe") : resolved;
                string finalArgs = isScript
                    ? "/d /s /c \"\"" + resolved + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args) + "\""
                    : (args ?? "");

                var psi = new ProcessStartInfo(fileName, finalArgs)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                if (envOverride != null)
                {
                    foreach (var kv in envOverride)
                    {
                        if (kv.Value == null) psi.EnvironmentVariables.Remove(kv.Key);
                        else psi.EnvironmentVariables[kv.Key] = kv.Value;
                    }
                }

                using (var p = Process.Start(psi))
                {
                    var sbOut = new StringBuilder();
                    var sbErr = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sbOut) sbOut.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sbErr) sbErr.AppendLine(e.Data); };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        lock (sbOut) stdout = sbOut.ToString().Trim();
                        lock (sbErr) stderr = (sbErr + "\r\n[timed out]").Trim();
                        return false;
                    }
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    lock (sbOut) stdout = sbOut.ToString().Trim();
                    lock (sbErr) stderr = sbErr.ToString().Trim();
                    return true;
                }
            }
            catch (Exception e)
            {
                stderr = e.Message;
                return false;
            }
        }

        internal static string ReadGoEnvOverride(string key)
        {
            try
            {
                int code; string outp, err;
                if (!RunTool("go", "env GOENV", null, 5000, out code, out outp, out err) || code != 0) return "";
                string goEnvFile = FirstNonEmptyLine(outp);
                if (string.IsNullOrEmpty(goEnvFile) || !File.Exists(goEnvFile)) return "";
                string prefix = key + "=";
                foreach (var raw in File.ReadAllLines(goEnvFile))
                {
                    string line = raw.Trim();
                    if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return line.Substring(prefix.Length).Trim().Trim('"');
                }
            }
            catch { }
            return "";
        }

        internal static string FirstNonEmptyLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length > 0) return line;
            }
            return "";
        }

        static string QueryCliConfig(string tool, string args)
        {
            int code; string outp, err;
            if (!RunTool(tool, args, null, 6000, out code, out outp, out err) || code != 0) return "";
            string line = FirstNonEmptyLine(outp);
            if (string.IsNullOrEmpty(line) || string.Equals(line, "undefined", StringComparison.OrdinalIgnoreCase) || string.Equals(line, "null", StringComparison.OrdinalIgnoreCase))
                return "";
            return line;
        }

        internal static List<ToolchainItem> BuildDefinitions()
        {
            return new List<ToolchainItem>
            {
                new ToolchainItem
                {
                    Id = "pnpm-store",
                    Name = "pnpm store",
                    Description = "Content-addressable package store used by pnpm installs.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.PnpmConfig,
                    EnvVarName = "",
                    ConfigKey = "store-dir",
                    DefaultSubfolder = @"DevCaches\pnpm-store",
                    ActiveProcesses = new[] { "pnpm" },
                    VerifyTool = "pnpm",
                    VerifyArgs = "store path",
                    CrossVolumeNote = "pnpm uses NTFS hardlinks between the store and node_modules. Moving the store off C: while projects stay on C: breaks hardlink deduplication (packages are copied into each project on C:). Best paired with keeping projects on the target drive."
                },
                new ToolchainItem
                {
                    Id = "pnpm-cache",
                    Name = "pnpm cache",
                    Description = "Registry metadata and temporary 'pnpm dlx' cache.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.PnpmConfig,
                    EnvVarName = "",
                    ConfigKey = "cache-dir",
                    DefaultSubfolder = @"DevCaches\pnpm-cache",
                    ActiveProcesses = new[] { "pnpm" },
                    VerifyTool = "pnpm",
                    VerifyArgs = "config get cache-dir",
                    CrossVolumeNote = "Safe to relocate off C: even if projects stay on C: (metadata/dlx cache only)."
                },
                new ToolchainItem
                {
                    Id = "pnpm-state",
                    Name = "pnpm state",
                    Description = "pnpm CLI state and update-check directory.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.PnpmConfig,
                    EnvVarName = "",
                    ConfigKey = "state-dir",
                    DefaultSubfolder = @"DevCaches\pnpm-state",
                    ActiveProcesses = new[] { "pnpm" },
                    VerifyTool = "pnpm",
                    VerifyArgs = "config get state-dir",
                    CrossVolumeNote = "Safe to relocate off C: (small state files only)."
                },
                new ToolchainItem
                {
                    Id = "npm-cache",
                    Name = "npm cache",
                    Description = "Downloaded npm tarball and npx cache.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.NpmConfig,
                    EnvVarName = "",
                    ConfigKey = "cache",
                    DefaultSubfolder = @"DevCaches\npm-cache",
                    ActiveProcesses = new[] { "npm" },
                    VerifyTool = "npm",
                    VerifyArgs = "config get cache",
                    CrossVolumeNote = "Safe to relocate off C:. Open terminals/editors may still hold old env until restarted."
                },
                new ToolchainItem
                {
                    Id = "bun-cache",
                    Name = "Bun install cache",
                    Description = "Downloaded package cache used by 'bun install'.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "BUN_INSTALL_CACHE_DIR",
                    ConfigKey = "BUN_INSTALL_CACHE_DIR",
                    DefaultSubfolder = @"DevCaches\bun-cache",
                    ActiveProcesses = new[] { "bun" },
                    VerifyTool = "",
                    VerifyArgs = "",
                    CrossVolumeNote = "Safe to relocate off C:. Bun copies/hardlinks from cache; cross-volume installs copy packages. Restart terminals to pick up BUN_INSTALL_CACHE_DIR."
                },
                new ToolchainItem
                {
                    Id = "uv-cache",
                    Name = "uv cache",
                    Description = "Python wheel and package download cache for uv.",
                    Category = "Python",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "UV_CACHE_DIR",
                    ConfigKey = "UV_CACHE_DIR",
                    DefaultSubfolder = @"DevCaches\uv-cache",
                    ActiveProcesses = new[] { "uv", "uvx" },
                    VerifyTool = "uv",
                    VerifyArgs = "cache dir",
                    CrossVolumeNote = "uv uses NTFS hardlinks between its cache and Python venvs. If venvs stay on C:, cross-volume installs fall back to copying. Restart terminals to pick up UV_CACHE_DIR."
                },
                new ToolchainItem
                {
                    Id = "pip-cache",
                    Name = "pip cache",
                    Description = "Downloaded Python wheel and HTTP cache for pip.",
                    Category = "Python",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "PIP_CACHE_DIR",
                    ConfigKey = "PIP_CACHE_DIR",
                    DefaultSubfolder = @"DevCaches\pip-cache",
                    ActiveProcesses = new[] { "pip", "pip3" },
                    VerifyTool = "pip",
                    VerifyArgs = "cache dir",
                    CrossVolumeNote = "Safe to relocate off C:. Restart terminals to pick up PIP_CACHE_DIR."
                },
                new ToolchainItem
                {
                    Id = "go-cache",
                    Name = "Go build cache",
                    Description = "Compiled Go build artifacts cache (GOCACHE).",
                    Category = "Go",
                    Mechanism = ConfigMechanism.GoEnv,
                    EnvVarName = "GOCACHE",
                    ConfigKey = "GOCACHE",
                    DefaultSubfolder = @"DevCaches\go-cache",
                    ActiveProcesses = new[] { "go" },
                    VerifyTool = "go",
                    VerifyArgs = "env GOCACHE",
                    CrossVolumeNote = "Safe to relocate off C: via 'go env -w'. Takes effect immediately for new 'go' commands."
                },
                new ToolchainItem
                {
                    Id = "go-modcache",
                    Name = "Go module cache",
                    Description = "Downloaded Go module sources and zip archives (GOMODCACHE).",
                    Category = "Go",
                    Mechanism = ConfigMechanism.GoEnv,
                    EnvVarName = "GOMODCACHE",
                    ConfigKey = "GOMODCACHE",
                    DefaultSubfolder = @"DevCaches\go-modcache",
                    ActiveProcesses = new[] { "go" },
                    VerifyTool = "go",
                    VerifyArgs = "env GOMODCACHE",
                    CrossVolumeNote = "Safe to relocate off C: via 'go env -w'. Go module files are read-only; cleanup handles read-only attributes automatically."
                },
                new ToolchainItem
                {
                    Id = "cargo-home",
                    Name = "Cargo home",
                    Description = "Rust Cargo registry cache, git checkouts, and installed binaries.",
                    Category = "Rust",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "CARGO_HOME",
                    ConfigKey = "CARGO_HOME",
                    DefaultSubfolder = @"DevCaches\cargo-home",
                    ActiveProcesses = new[] { "cargo", "rustc", "rustup" },
                    VerifyTool = "",
                    VerifyArgs = "",
                    CrossVolumeNote = "Contains installed binaries in bin\\ as well as caches. Copy existing is recommended if you keep cargo-installed tools; ensure your PATH includes the new bin\\ folder and restart terminals."
                },
                new ToolchainItem
                {
                    Id = "rustup-home",
                    Name = "Rustup home",
                    Description = "Installed Rust toolchains, targets, docs, and components.",
                    Category = "Rust",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "RUSTUP_HOME",
                    ConfigKey = "RUSTUP_HOME",
                    DefaultSubfolder = @"DevCaches\rustup-home",
                    ActiveProcesses = new[] { "rustup", "cargo", "rustc" },
                    VerifyTool = "rustup",
                    VerifyArgs = "show home",
                    CrossVolumeNote = "Holds full installed Rust toolchains (not just cache). Copy existing is recommended so toolchains keep working without re-downloading. Restart terminals/IDEs after relocating."
                },
                new ToolchainItem
                {
                    Id = "fnm-dir",
                    Name = "fnm Node versions",
                    Description = "Fast Node Manager (fnm) downloaded Node.js versions and global packages.",
                    Category = "Node.js",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "FNM_DIR",
                    ConfigKey = "FNM_DIR",
                    DefaultSubfolder = @"DevCaches\fnm",
                    ActiveProcesses = new[] { "fnm" },
                    VerifyTool = "",
                    VerifyArgs = "",
                    CrossVolumeNote = "Contains installed Node.js runtimes and global npm packages. Copy existing is recommended to avoid reinstalling Node versions. Restart terminals/shells after relocating."
                },
                new ToolchainItem
                {
                    Id = "gradle-home",
                    Name = "Gradle user home",
                    Description = "Gradle wrapper distributions, dependency caches, and daemon files.",
                    Category = "JVM",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "GRADLE_USER_HOME",
                    ConfigKey = "GRADLE_USER_HOME",
                    DefaultSubfolder = @"DevCaches\gradle-home",
                    ActiveProcesses = new[] { "gradle" },
                    VerifyTool = "",
                    VerifyArgs = "",
                    CrossVolumeNote = "Restart Android Studio / IntelliJ / Gradle daemons after relocating so they pick up GRADLE_USER_HOME."
                },
                new ToolchainItem
                {
                    Id = "nuget-packages",
                    Name = "NuGet global packages",
                    Description = "Cached .NET NuGet packages restored by dotnet/MSBuild/Visual Studio.",
                    Category = ".NET",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "NUGET_PACKAGES",
                    ConfigKey = "NUGET_PACKAGES",
                    DefaultSubfolder = @"DevCaches\nuget-packages",
                    ActiveProcesses = new[] { "nuget", "dotnet" },
                    VerifyTool = "dotnet",
                    VerifyArgs = "nuget locals global-packages --list",
                    CrossVolumeNote = "Safe to relocate off C:. Restart Visual Studio / Rider / terminals after relocating so NUGET_PACKAGES takes effect."
                },
                new ToolchainItem
                {
                    Id = "hf-home",
                    Name = "Hugging Face cache",
                    Description = "Cached Hugging Face models, tokenizers, and datasets (HF_HOME).",
                    Category = "AI / ML",
                    Mechanism = ConfigMechanism.UserEnvVar,
                    EnvVarName = "HF_HOME",
                    ConfigKey = "HF_HOME",
                    DefaultSubfolder = @"DevCaches\huggingface",
                    ActiveProcesses = new string[0],
                    VerifyTool = "",
                    VerifyArgs = "",
                    CrossVolumeNote = "Safe to relocate off C:. Restart Python/AI apps to pick up HF_HOME."
                }
            };
        }

        static string ResolveDefaultPath(ToolchainItem item)
        {
            string L = Env("LOCALAPPDATA"), R = Env("APPDATA"), U = Env("USERPROFILE");
            switch (item.Id)
            {
                case "pnpm-store": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, @"pnpm\store");
                case "pnpm-cache": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, "pnpm-cache");
                case "pnpm-state": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, "pnpm-state");
                case "npm-cache": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, "npm-cache");
                case "bun-cache":
                    string bunInstall = Env("BUN_INSTALL");
                    if (!string.IsNullOrEmpty(bunInstall)) return Path.Combine(bunInstall, @"install\cache");
                    return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, @".bun\install\cache");
                case "uv-cache": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, @"uv\cache");
                case "pip-cache": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, @"pip\cache");
                case "go-cache": return string.IsNullOrEmpty(L) ? "" : Path.Combine(L, "go-build");
                case "go-modcache":
                    string gopath = Env("GOPATH");
                    if (!string.IsNullOrEmpty(gopath)) return Path.Combine(gopath, @"pkg\mod");
                    return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, @"go\pkg\mod");
                case "cargo-home": return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, ".cargo");
                case "rustup-home": return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, ".rustup");
                case "fnm-dir":
                    if (!string.IsNullOrEmpty(R) && Directory.Exists(Path.Combine(R, "fnm"))) return Path.Combine(R, "fnm");
                    if (!string.IsNullOrEmpty(L) && Directory.Exists(Path.Combine(L, "fnm"))) return Path.Combine(L, "fnm");
                    if (!string.IsNullOrEmpty(U) && Directory.Exists(Path.Combine(U, ".fnm"))) return Path.Combine(U, ".fnm");
                    return string.IsNullOrEmpty(R) ? "" : Path.Combine(R, "fnm");
                case "gradle-home": return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, ".gradle");
                case "nuget-packages": return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, @".nuget\packages");
                case "hf-home":
                    string xdg = Env("XDG_CACHE_HOME");
                    if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, "huggingface");
                    return string.IsNullOrEmpty(U) ? "" : Path.Combine(U, @".cache\huggingface");
                default: return "";
            }
        }

        static string ResolveActivePath(ToolchainItem item, out bool toolMissing)
        {
            toolMissing = false;
            string configured = "";
            if (item.Mechanism == ConfigMechanism.UserEnvVar)
            {
                configured = ExpandSafe(UserEnv(item.EnvVarName));
                item.CandidateEnvPath = configured;
                if (string.IsNullOrEmpty(configured))
                {
                    string procEnv = ExpandSafe(Env(item.EnvVarName));
                    if (!string.IsNullOrEmpty(procEnv)) item.CandidateEnvPath = procEnv;
                    configured = procEnv;
                }
            }
            else if (item.Mechanism == ConfigMechanism.PnpmConfig)
            {
                if (ResolveToolPath("pnpm") == null) toolMissing = true;
                else
                {
                    configured = ExpandSafe(QueryCliConfig("pnpm", "config get " + item.ConfigKey));
                    item.CandidateEnvPath = configured;
                }
            }
            else if (item.Mechanism == ConfigMechanism.NpmConfig)
            {
                if (ResolveToolPath("npm") == null) toolMissing = true;
                else
                {
                    configured = ExpandSafe(QueryCliConfig("npm", "config get " + item.ConfigKey));
                    item.CandidateEnvPath = configured;
                }
            }
            else if (item.Mechanism == ConfigMechanism.GoEnv)
            {
                if (ResolveToolPath("go") == null) toolMissing = true;
                else
                {
                    configured = ExpandSafe(QueryCliConfig("go", "env " + item.ConfigKey));
                    item.CandidateEnvPath = configured;
                }
            }

            if (!string.IsNullOrEmpty(configured))
            {
                try { return Path.GetFullPath(configured).TrimEnd('\\'); }
                catch { return configured; }
            }
            string def = ResolveDefaultPath(item);
            if (!string.IsNullOrEmpty(def))
            {
                try { return Path.GetFullPath(def).TrimEnd('\\'); }
                catch { return def; }
            }
            return "";
        }

        public static List<ToolchainItem> Detect(CancellationToken ct, IProgress<string> prog)
        {
            var items = BuildDefinitions();
            var running = RunningProcessNames();
            var records = CacheRelocator.LoadRecords();
            bool hardlinkSetting = Settings.Current.HardlinkAwareSizing;
            string sysDrive = AppInfo.SystemDrive;

            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) break;
                if (prog != null) prog.Report("Checking " + item.Name + "...");

                bool toolMissing;
                item.ActivePath = ResolveActivePath(item, out toolMissing);
                item.RunningConflict = HasConflict(item.ActiveProcesses, running);
                item.IsOnSystemDrive = !string.IsNullOrEmpty(item.ActivePath) &&
                                       item.ActivePath.StartsWith(sysDrive + "\\", StringComparison.OrdinalIgnoreCase);

                bool exists = !string.IsNullOrEmpty(item.ActivePath) && Directory.Exists(item.ActivePath);
                if (exists)
                {
                    bool hardlinkAware = hardlinkSetting && (item.Id.Contains("pnpm") || item.Id.Contains("uv"));
                    var stats = CleanOps.DirSizeEx(item.ActivePath, hardlinkAware, ct, null);
                    item.SizeBytes = hardlinkAware ? stats.UniqueBytes : stats.LogicalBytes;
                }
                else
                {
                    item.SizeBytes = 0;
                }

                // Restore verified relocation state from relocations.json only when the tool currently resolves to NewPath.
                var rec = records.LastOrDefault(r => string.Equals(r.ToolchainId, item.Id, StringComparison.OrdinalIgnoreCase) && !r.OldCleaned);
                if (rec != null && !string.IsNullOrEmpty(rec.NewPath) && Directory.Exists(rec.NewPath) &&
                    !string.IsNullOrEmpty(item.ActivePath) &&
                    (string.Equals(item.ActivePath, rec.NewPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                     item.ActivePath.StartsWith(rec.NewPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    string why;
                    item.VerifiedDest = rec.NewPath;
                    item.OldRecordedPath = rec.OldPath ?? "";
                    item.CanCleanOld = !item.RunningConflict && RelocateGuard.CheckOldCopyCleanup(rec.OldPath, rec.NewPath, out why);
                }

                bool needsCli = item.Mechanism != ConfigMechanism.UserEnvVar;
                item.CanRelocate = !string.IsNullOrEmpty(item.ActivePath) &&
                                   item.IsOnSystemDrive &&
                                   !item.RunningConflict &&
                                   (!needsCli || !toolMissing);

                if (item.RunningConflict)
                    item.Status = "Close running process (" + string.Join(", ", item.ActiveProcesses) + ") before relocating.";
                else if (item.CanCleanOld)
                    item.Status = "Relocated & verified at " + item.VerifiedDest + " (old copy on " + sysDrive + " still present).";
                else if (!item.IsOnSystemDrive && !string.IsNullOrEmpty(item.ActivePath))
                    item.Status = "Already off " + sysDrive + ".";
                else if (needsCli && toolMissing)
                    item.Status = "Tool CLI not found on PATH.";
                else if (!exists)
                    item.Status = "Default path on " + sysDrive + " (not created yet — can pre-configure).";
                else
                    item.Status = "Ready to relocate off " + sysDrive + ".";

                string pathPreview = "Active: " + (string.IsNullOrEmpty(item.ActivePath) ? "(unknown)" : item.ActivePath) +
                                     "\nMechanism: " + item.MechanismText +
                                     (string.IsNullOrEmpty(item.OldRecordedPath) ? "" : "\nOld copy: " + item.OldRecordedPath) +
                                     (string.IsNullOrEmpty(item.VerifiedDest) ? "" : "\nVerified: " + item.VerifiedDest);

                item.Explanation = new ItemExplanation
                {
                    Title = item.Name,
                    Badge = item.RiskText,
                    Summary = item.Description,
                    WhatItDoes = item.Description + "\nConfigured via: " + item.MechanismText + ".",
                    ImpactIfDeleted = "Relocating does NOT delete the old copy on " + sysDrive + " automatically. You can verify everything works and then use 'Clean Verified Old Copy...' separately.",
                    Recommendation = item.CrossVolumeNote ?? "",
                    PathPreview = pathPreview
                };
            }

            return items;
        }
    }
}
