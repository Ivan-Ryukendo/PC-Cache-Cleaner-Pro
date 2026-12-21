using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanPC.Pro
{
    public class RelocationRecord
    {
        public string TimeUtc { get; set; }
        public string ToolchainId { get; set; }
        public string OldPath { get; set; }
        public string NewPath { get; set; }
        public string ConfigKey { get; set; }
        public string PreviousValue { get; set; }
        public bool OldCleaned { get; set; }
    }

    public class RelocationResult
    {
        public bool Ok { get; set; }
        public bool Verified { get; set; }
        public string Message { get; set; }
        public string NewPath { get; set; }
        public long CopiedBytes { get; set; }
        public int CopiedFiles { get; set; }
    }

    /// <summary>
    /// Transactional, reparse-point-safe dev cache &amp; toolchain relocator.
    /// Never auto-deletes the old C: copy; requires a separate guarded cleanup after verification.
    /// </summary>
    public static class CacheRelocator
    {
        const int HWND_BROADCAST = 0xFFFF;
        const uint WM_SETTINGCHANGE = 0x001A;
        const uint SMTO_ABORTIFHUNG = 0x0002;
        const long FreshBufferBytes = 256L * 1024 * 1024;   // 256 MB
        const long CopyBufferBytes = 1024L * 1024 * 1024;  // 1 GB

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint msg,
            UIntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out UIntPtr lpdwResult);

        public static string RecordsPath { get { return Path.Combine(AppInfo.DataDir, "relocations.json"); } }

        public static List<RelocationRecord> LoadRecords()
        {
            var list = Json.Load<List<RelocationRecord>>(RecordsPath);
            return list ?? new List<RelocationRecord>();
        }

        static bool SaveRecords(List<RelocationRecord> records)
        {
            return Json.Save(RecordsPath, records ?? new List<RelocationRecord>());
        }

        public static void BroadcastEnvironmentChange()
        {
            try
            {
                UIntPtr result;
                SendMessageTimeoutW(new IntPtr(HWND_BROADCAST), WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 3000, out result);
            }
            catch (Exception e) { Log.Error("BroadcastEnvironmentChange", e); }
        }

        public static string ResolveDestinationPath(ToolchainItem item, string destRoot)
        {
            if (item == null || string.IsNullOrWhiteSpace(destRoot)) return "";
            string cleanRoot = Path.GetFullPath(destRoot.Trim()).TrimEnd('\\');
            string sub = string.IsNullOrEmpty(item.DefaultSubfolder) ? (@"DevCaches\" + item.Id) : item.DefaultSubfolder.Trim('\\');
            if (cleanRoot.Length <= 2) return Path.Combine(cleanRoot + "\\", sub);
            string leaf = Path.GetFileName(sub);
            return Path.Combine(cleanRoot, string.IsNullOrEmpty(leaf) ? item.Id : leaf);
        }

        /// <summary>
        /// Copies a directory tree without ever following junctions/symlinks (reparse points).
        /// Verifies that destination file count and total bytes match source non-reparse files.
        /// </summary>
        public static void CopyDirectorySafe(string src, string dst, CancellationToken ct, IProgress<string> prog, out int filesCopied, out long bytesCopied)
        {
            filesCopied = 0;
            bytesCopied = 0;
            if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst))
                throw new ArgumentException("Source and destination paths are required.");

            string srcNorm = Path.GetFullPath(src).TrimEnd('\\');
            string dstNorm = Path.GetFullPath(dst).TrimEnd('\\');
            if (!Directory.Exists(srcNorm))
                throw new DirectoryNotFoundException("Source folder does not exist: " + srcNorm);
            if (CleanOps.IsReparse(new DirectoryInfo(srcNorm)))
                throw new InvalidOperationException("Source folder is a reparse point (not followed): " + srcNorm);
            if (Directory.Exists(dstNorm) && CleanOps.IsReparse(new DirectoryInfo(dstNorm)))
                throw new InvalidOperationException("Destination folder is a reparse point: " + dstNorm);

            var relDirs = new List<string>();
            var files = new List<Tuple<string, string, long>>(); // srcFull, relPath, len
            long expectedBytes = 0;

            var stack = new Stack<string>();
            stack.Push(srcNorm);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string cur = stack.Pop();
                foreach (var fi in new DirectoryInfo(cur).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (CleanOps.IsReparse(fi)) continue;
                    string rel = fi.FullName.Substring(srcNorm.Length).TrimStart('\\');
                    if ((fi.Attributes & FileAttributes.Directory) != 0)
                    {
                        relDirs.Add(rel);
                        stack.Push(fi.FullName);
                    }
                    else
                    {
                        long len = ((FileInfo)fi).Length;
                        files.Add(Tuple.Create(fi.FullName, rel, len));
                        expectedBytes += len;
                    }
                }
            }

            Directory.CreateDirectory(dstNorm);
            foreach (var relDir in relDirs)
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(dstNorm, relDir));
            }

            int expectedFiles = files.Count;
            long lastReport = Environment.TickCount;
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var f = files[i];
                string target = Path.Combine(dstNorm, f.Item2);
                string targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                if (File.Exists(target))
                {
                    var tfi = new FileInfo(target);
                    if (CleanOps.IsReparse(tfi)) throw new InvalidOperationException("Destination file is a reparse point: " + target);
                    if ((tfi.Attributes & FileAttributes.ReadOnly) != 0) tfi.Attributes = FileAttributes.Normal;
                }
                File.Copy(f.Item1, target, true);
                long copiedLen = new FileInfo(target).Length;
                if (copiedLen != f.Item3)
                    throw new IOException("Copied file size mismatch for '" + f.Item2 + "' (expected " + f.Item3 + " B, got " + copiedLen + " B).");
                filesCopied++;
                bytesCopied += copiedLen;

                if (prog != null && (Environment.TickCount - lastReport > 200 || i == files.Count - 1))
                {
                    lastReport = Environment.TickCount;
                    prog.Report("Copying " + filesCopied + "/" + expectedFiles + " files (" + Fmt.Size(bytesCopied) + " / " + Fmt.Size(expectedBytes) + ")...");
                }
            }

            // Final independent walk of destination to confirm exact non-reparse file count and byte total.
            int dstFiles;
            long dstBytes;
            CountDirectorySafe(dstNorm, ct, out dstFiles, out dstBytes);
            if (dstFiles != expectedFiles || dstBytes != expectedBytes)
            {
                throw new IOException("Copy verification failed: source had " + expectedFiles + " file(s) (" + expectedBytes +
                                      " B), destination has " + dstFiles + " file(s) (" + dstBytes + " B).");
            }
        }

        static void CountDirectorySafe(string root, CancellationToken ct, out int count, out long totalBytes)
        {
            count = 0;
            totalBytes = 0;
            if (!Directory.Exists(root) || CleanOps.IsReparse(new DirectoryInfo(root))) return;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string d = stack.Pop();
                foreach (var fi in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if (CleanOps.IsReparse(fi)) continue;
                    if ((fi.Attributes & FileAttributes.Directory) != 0) stack.Push(fi.FullName);
                    else { count++; totalBytes += ((FileInfo)fi).Length; }
                }
            }
        }

        static string ReadPreviousValue(ToolchainItem item)
        {
            switch (item.Mechanism)
            {
                case ConfigMechanism.UserEnvVar:
                    return Environment.GetEnvironmentVariable(item.EnvVarName, EnvironmentVariableTarget.User) ?? "";
                case ConfigMechanism.PnpmConfig:
                    {
                        int code; string outp, err;
                        if (!ToolchainCatalog.RunTool("pnpm", "config get " + item.ConfigKey, null, 6000, out code, out outp, out err) || code != 0) return "";
                        string line = ToolchainCatalog.FirstNonEmptyLine(outp);
                        return string.Equals(line, "undefined", StringComparison.OrdinalIgnoreCase) ? "" : line;
                    }
                case ConfigMechanism.NpmConfig:
                    {
                        int code; string outp, err;
                        if (!ToolchainCatalog.RunTool("npm", "config get " + item.ConfigKey, null, 6000, out code, out outp, out err) || code != 0) return "";
                        string line = ToolchainCatalog.FirstNonEmptyLine(outp);
                        return string.Equals(line, "undefined", StringComparison.OrdinalIgnoreCase) ? "" : line;
                    }
                case ConfigMechanism.GoEnv:
                    return ToolchainCatalog.ReadGoEnvOverride(item.ConfigKey);
                default:
                    return "";
            }
        }

        static bool ApplyConfig(ToolchainItem item, string value, out string err)
        {
            err = "";
            try
            {
                int code; string outp, stderr;
                switch (item.Mechanism)
                {
                    case ConfigMechanism.UserEnvVar:
                        Environment.SetEnvironmentVariable(item.EnvVarName, string.IsNullOrEmpty(value) ? null : value, EnvironmentVariableTarget.User);
                        return true;
                    case ConfigMechanism.PnpmConfig:
                        {
                            string args = string.IsNullOrEmpty(value)
                                ? "config delete " + item.ConfigKey
                                : "config set " + item.ConfigKey + " \"" + value.TrimEnd('\\') + "\"";
                            if (!ToolchainCatalog.RunTool("pnpm", args, null, 15000, out code, out outp, out stderr) || code != 0)
                            {
                                err = "pnpm " + args + " failed: " + (string.IsNullOrEmpty(stderr) ? outp : stderr);
                                return false;
                            }
                            return true;
                        }
                    case ConfigMechanism.NpmConfig:
                        {
                            string args = string.IsNullOrEmpty(value)
                                ? "config delete " + item.ConfigKey
                                : "config set " + item.ConfigKey + " \"" + value.TrimEnd('\\') + "\"";
                            if (!ToolchainCatalog.RunTool("npm", args, null, 15000, out code, out outp, out stderr) || code != 0)
                            {
                                err = "npm " + args + " failed: " + (string.IsNullOrEmpty(stderr) ? outp : stderr);
                                return false;
                            }
                            return true;
                        }
                    case ConfigMechanism.GoEnv:
                        {
                            string args = string.IsNullOrEmpty(value)
                                ? "env -u " + item.ConfigKey
                                : "env -w \"" + item.ConfigKey + "=" + value.TrimEnd('\\') + "\"";
                            if (!ToolchainCatalog.RunTool("go", args, null, 15000, out code, out outp, out stderr) || code != 0)
                            {
                                err = "go " + args + " failed: " + (string.IsNullOrEmpty(stderr) ? outp : stderr);
                                return false;
                            }
                            return true;
                        }
                    default:
                        err = "unsupported config mechanism: " + item.Mechanism;
                        return false;
                }
            }
            catch (Exception e)
            {
                err = e.Message;
                return false;
            }
        }

        static string NormalizeForCompare(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            try { return Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\'); }
            catch { return p.Trim().Trim('"').TrimEnd('\\'); }
        }

        static bool PathMatchesDest(string reported, string expectedNorm, bool allowChildSubdir)
        {
            string rep = NormalizeForCompare(reported);
            if (rep.Length == 0 || expectedNorm.Length == 0) return false;
            if (string.Equals(rep, expectedNorm, StringComparison.OrdinalIgnoreCase)) return true;
            if (allowChildSubdir && rep.StartsWith(expectedNorm + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool VerifyConfig(ToolchainItem item, string destNorm, out string detail)
        {
            detail = "";
            var envOverride = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item.Mechanism == ConfigMechanism.UserEnvVar)
            {
                string persisted = NormalizeForCompare(Environment.GetEnvironmentVariable(item.EnvVarName, EnvironmentVariableTarget.User));
                if (!string.Equals(persisted, destNorm, StringComparison.OrdinalIgnoreCase))
                {
                    detail = "User env " + item.EnvVarName + " is '" + persisted + "', expected '" + destNorm + "'.";
                    return false;
                }
                envOverride[item.EnvVarName] = destNorm;
                detail = item.EnvVarName + "=" + destNorm;
            }

            // For pnpm-store, verify via 'pnpm store path' (may append \v3 or \v10) AND config get.
            if (!string.IsNullOrEmpty(item.VerifyTool) && !string.IsNullOrEmpty(item.VerifyArgs))
            {
                if (ToolchainCatalog.ResolveToolPath(item.VerifyTool) == null)
                {
                    if (item.Mechanism == ConfigMechanism.UserEnvVar)
                    {
                        detail += " (CLI '" + item.VerifyTool + "' not installed; env var verified.)";
                        return true;
                    }
                    detail = "Verification tool '" + item.VerifyTool + "' not found on PATH.";
                    return false;
                }

                int code; string outp, err;
                if (!ToolchainCatalog.RunTool(item.VerifyTool, item.VerifyArgs, envOverride, 10000, out code, out outp, out err) || code != 0)
                {
                    detail = item.VerifyTool + " " + item.VerifyArgs + " failed: " + (string.IsNullOrEmpty(err) ? outp : err);
                    return false;
                }

                string line = ToolchainCatalog.FirstNonEmptyLine(outp);
                // 'dotnet nuget locals global-packages --list' outputs: "global-packages: E:\DevCaches\nuget-packages\"
                int colonIdx = line.IndexOf(": ", StringComparison.Ordinal);
                if (item.Id == "nuget-packages" && colonIdx >= 0)
                    line = line.Substring(colonIdx + 2).Trim();

                bool allowSub = string.Equals(item.Id, "pnpm-store", StringComparison.OrdinalIgnoreCase);
                if (!PathMatchesDest(line, destNorm, allowSub))
                {
                    detail = item.VerifyTool + " " + item.VerifyArgs + " reported '" + line + "', expected '" + destNorm + "'.";
                    return false;
                }
                detail = item.VerifyTool + " " + item.VerifyArgs + " -> " + line;
            }

            return true;
        }

        /// <summary>
        /// 6-stage transactional relocation:
        /// 1) Pre-flight guard &amp; process check, 2) save previous value to relocations.json,
        /// 3) optional reparse-safe copy + count/bytes verification, 4) apply env/CLI config &amp; broadcast WM_SETTINGCHANGE,
        /// 5) read-only verification with updated env, 6) mark VerifiedDest (NEVER auto-deletes the old C: copy).
        /// </summary>
        public static RelocationResult Relocate(ToolchainItem item, string destRoot, bool copyExisting, CancellationToken ct, IProgress<string> prog)
        {
            if (item == null) return new RelocationResult { Ok = false, Message = "No toolchain selected." };
            if (string.IsNullOrWhiteSpace(item.ActivePath)) return new RelocationResult { Ok = false, Message = "Active path could not be determined." };

            string oldPath = NormalizeForCompare(item.ActivePath);
            string destPath;
            try { destPath = NormalizeForCompare(ResolveDestinationPath(item, destRoot)); }
            catch (Exception e) { return new RelocationResult { Ok = false, Message = "Invalid destination path: " + e.Message }; }

            // Stage 1: Pre-flight checks (running process conflict + destination guard + space budget)
            if (ToolchainCatalog.IsProcessRunning(item.ActiveProcesses))
            {
                item.RunningConflict = true;
                return new RelocationResult
                {
                    Ok = false,
                    Message = "Refused: " + string.Join(", ", item.ActiveProcesses) + " is currently running. Close it and try again."
                };
            }

            bool srcExists = Directory.Exists(oldPath);
            long requiredBytes = FreshBufferBytes;
            if (copyExisting && srcExists)
            {
                if (prog != null) prog.Report("Measuring " + item.Name + " for space check...");
                long logical = CleanOps.DirSize(oldPath, ct, null);
                requiredBytes = (long)Math.Ceiling(logical * 1.2) + CopyBufferBytes;
            }

            string why;
            if (!RelocateGuard.CheckDestination(destPath, requiredBytes, out why))
                return new RelocationResult { Ok = false, Message = "Destination blocked: " + why };

            if (string.Equals(oldPath, destPath, StringComparison.OrdinalIgnoreCase) ||
                oldPath.StartsWith(destPath + "\\", StringComparison.OrdinalIgnoreCase) ||
                destPath.StartsWith(oldPath + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return new RelocationResult { Ok = false, Message = "Source and destination cannot be identical or nested inside each other." };
            }

            if (copyExisting && srcExists && Directory.Exists(destPath))
            {
                try
                {
                    if (Directory.EnumerateFileSystemEntries(destPath).Any())
                        return new RelocationResult { Ok = false, Message = "Destination already exists and is not empty: " + destPath + ". Pick a fresh folder or uncheck Copy existing." };
                }
                catch (Exception e) { return new RelocationResult { Ok = false, Message = "Cannot inspect destination: " + e.Message }; }
            }

            // Stage 2: Save previous env/config value to relocations.json before mutating anything.
            if (prog != null) prog.Report("Backing up previous configuration...");
            string prevVal = ReadPreviousValue(item);
            string cfgKey = item.Mechanism == ConfigMechanism.UserEnvVar ? item.EnvVarName : item.ConfigKey;
            var rec = new RelocationRecord
            {
                TimeUtc = DateTime.UtcNow.ToString("o"),
                ToolchainId = item.Id,
                OldPath = oldPath,
                NewPath = destPath,
                ConfigKey = cfgKey,
                PreviousValue = prevVal ?? "",
                OldCleaned = false
            };
            var records = LoadRecords();
            records.Add(rec);
            if (!SaveRecords(records))
                return new RelocationResult { Ok = false, Message = "Could not persist rollback record to " + RecordsPath + "." };

            // Stage 3: Copy existing files safely (or create empty folder) BEFORE changing config.
            int copiedFiles = 0;
            long copiedBytes = 0;
            try
            {
                if (copyExisting && srcExists)
                {
                    if (prog != null) prog.Report("Copying " + oldPath + " -> " + destPath + "...");
                    CopyDirectorySafe(oldPath, destPath, ct, prog, out copiedFiles, out copiedBytes);
                }
                else
                {
                    Directory.CreateDirectory(destPath);
                }
            }
            catch (Exception e)
            {
                // Roll back uncommitted record since config has not been changed yet.
                records.Remove(rec);
                SaveRecords(records);
                return new RelocationResult
                {
                    Ok = false,
                    NewPath = destPath,
                    CopiedFiles = copiedFiles,
                    CopiedBytes = copiedBytes,
                    Message = (e is OperationCanceledException ? "Cancelled before changing configuration." : "Copy failed before changing configuration: " + e.Message)
                };
            }

            // Stage 4: Apply User env var or CLI config and broadcast WM_SETTINGCHANGE.
            if (prog != null) prog.Report("Applying " + item.MechanismText + " -> " + destPath + "...");
            string applyErr;
            if (!ApplyConfig(item, destPath, out applyErr))
            {
                return new RelocationResult
                {
                    Ok = false,
                    NewPath = destPath,
                    CopiedFiles = copiedFiles,
                    CopiedBytes = copiedBytes,
                    Message = "Config update failed (record saved for revert): " + applyErr
                };
            }
            BroadcastEnvironmentChange();

            // Stage 5: Read-only verification with updated env.
            if (prog != null) prog.Report("Verifying " + item.Name + " resolves to " + destPath + "...");
            string verifyDetail;
            bool verified = VerifyConfig(item, destPath, out verifyDetail);
            if (!verified)
            {
                item.Status = "Config applied, verification failed: " + verifyDetail;
                Log.Write("RELOCATE UNVERIFIED " + item.Id + " -> " + destPath + " :: " + verifyDetail);
                return new RelocationResult
                {
                    Ok = false,
                    Verified = false,
                    NewPath = destPath,
                    CopiedFiles = copiedFiles,
                    CopiedBytes = copiedBytes,
                    Message = "Applied config, but verification failed (" + verifyDetail + "). Old copy was NOT touched; you can Revert Config in the history table."
                };
            }

            // Stage 6: Mark VerifiedDest (NEVER auto-delete old copy on C:).
            string cleanWhy;
            item.VerifiedDest = destPath;
            item.OldRecordedPath = oldPath;
            item.CanCleanOld = RelocateGuard.CheckOldCopyCleanup(oldPath, destPath, out cleanWhy);
            item.Status = "Verified at " + destPath + " (" + verifyDetail + "). Old copy kept until you clean it.";
            Log.Write("RELOCATE OK " + item.Id + " " + oldPath + " -> " + destPath + " copied=" + copiedFiles + " (" + Fmt.Size(copiedBytes) + ") :: " + verifyDetail);

            return new RelocationResult
            {
                Ok = true,
                Verified = true,
                NewPath = destPath,
                CopiedFiles = copiedFiles,
                CopiedBytes = copiedBytes,
                Message = "Relocated and verified (" + verifyDetail + ")." +
                          (copyExisting && srcExists ? " Copied " + copiedFiles + " file(s) (" + Fmt.Size(copiedBytes) + ")." : " Started fresh.") +
                          " Old copy on " + AppInfo.SystemDrive + " was NOT deleted."
            };
        }

        /// <summary>Restores the previous env/config value from a relocation record and broadcasts WM_SETTINGCHANGE.</summary>
        public static bool Revert(RelocationRecord rec, out string err)
        {
            err = "";
            if (rec == null) { err = "No relocation record selected."; return false; }
            var def = ToolchainCatalog.BuildDefinitions().FirstOrDefault(d => string.Equals(d.Id, rec.ToolchainId, StringComparison.OrdinalIgnoreCase));
            if (def == null) { err = "Unknown toolchain id: " + rec.ToolchainId; return false; }

            if (!ApplyConfig(def, rec.PreviousValue ?? "", out err)) return false;
            BroadcastEnvironmentChange();

            var records = LoadRecords();
            records.RemoveAll(r =>
                string.Equals(r.TimeUtc, rec.TimeUtc, StringComparison.Ordinal) &&
                string.Equals(r.ToolchainId, rec.ToolchainId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.NewPath, rec.NewPath, StringComparison.OrdinalIgnoreCase));
            SaveRecords(records);

            Log.Write("RELOCATE REVERT " + rec.ToolchainId + " -> " + (string.IsNullOrEmpty(rec.PreviousValue) ? "(unset)" : rec.PreviousValue));
            return true;
        }

        /// <summary>
        /// Deletes the old copy of a verified relocated toolchain after double-checking RelocateGuard and CleanGuard.
        /// </summary>
        public static bool CleanVerifiedOldCopy(ToolchainItem item, out long freed, out string err)
        {
            freed = 0;
            err = "";
            if (item == null) { err = "No toolchain selected."; return false; }
            if (ToolchainCatalog.IsProcessRunning(item.ActiveProcesses))
            {
                item.RunningConflict = true;
                err = "Close running process (" + string.Join(", ", item.ActiveProcesses) + ") before cleaning the old copy.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(item.VerifiedDest))
            {
                err = item.Name + " has not been verified at a new destination yet.";
                return false;
            }

            var records = LoadRecords();
            var rec = records.LastOrDefault(r =>
                string.Equals(r.ToolchainId, item.Id, StringComparison.OrdinalIgnoreCase) &&
                !r.OldCleaned &&
                string.Equals(r.NewPath, item.VerifiedDest, StringComparison.OrdinalIgnoreCase));
            if (rec == null)
            {
                err = "No uncleaned verified relocation record found for " + item.Name + ".";
                return false;
            }

            string why;
            if (!RelocateGuard.CheckOldCopyCleanup(rec.OldPath, rec.NewPath, out why))
            {
                err = "Cleanup refused: " + why;
                return false;
            }
            if (!CleanGuard.Check(rec.OldPath, true, out why))
            {
                err = "Cleanup blocked by CleanGuard: " + why;
                return false;
            }

            bool hardlinkAware = Settings.Current.HardlinkAwareSizing && (item.Id.Contains("pnpm") || item.Id.Contains("uv"));
            var skips = new List<string>();
            freed = CleanOps.DeleteTree(rec.OldPath, skips, hardlinkAware);
            foreach (var s in skips) Log.Write(s);

            if (skips.Count > 0)
            {
                err = skips.Count + " item(s) could not be deleted (first: " + Fmt.Mid(skips[0], 140) + ").";
                return false;
            }

            rec.OldCleaned = true;
            SaveRecords(records);
            item.CanCleanOld = false;
            item.Status = "Old copy cleaned (" + Fmt.Size(freed) + " freed). Active: " + rec.NewPath;
            Log.Write("RELOCATE CLEANED OLD " + item.Id + " " + rec.OldPath + " freed=" + Fmt.Size(freed));
            return true;
        }
    }
}
