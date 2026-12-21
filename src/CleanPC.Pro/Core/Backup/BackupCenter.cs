using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public class BackupEntry
    {
        public string Id { get; set; }
        public string TimeUtc { get; set; }
        public string Category { get; set; }
        public string Description { get; set; }
        public string RegPath { get; set; }
        public string KeySummary { get; set; }
        public int ItemCount { get; set; }
        public bool Restored { get; set; }

        [ScriptIgnore]
        public string TimeText
        {
            get
            {
                DateTime dt;
                if (DateTime.TryParse(TimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                    return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                return TimeUtc ?? "";
            }
        }

        [ScriptIgnore]
        public string StatusText { get { return Restored ? "Restored" : "Available"; } }

        [ScriptIgnore]
        public string RiskText { get { return Restored ? "Info" : "Safe"; } }
    }

    /// <summary>
    /// Backup-first UTF-16 LE Windows Registry Editor (.reg v5.00) exporter and undo store.
    /// Every registry deletion or UX tweak writes a restorable .reg backup before touching the registry.
    /// </summary>
    public static class BackupCenter
    {
        const string RegHeader = "Windows Registry Editor Version 5.00";
        static readonly Encoding RegEncoding = new UnicodeEncoding(false, true); // UTF-16 LE with BOM
        static readonly object Gate = new object();

        public static string BackupsDir
        {
            get
            {
                string d = Path.Combine(AppInfo.DataDir, "backups");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        static string IndexPath
        {
            get { return Path.Combine(AppInfo.DataDir, "backups.json"); }
        }

        internal static RegistryView RegView
        {
            get { return Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default; }
        }

        public static bool BackupRegKeys(string category, string description, IEnumerable<string> fullRegPaths, out BackupEntry entry, out string err)
        {
            entry = null;
            err = null;

            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (fullRegPaths != null)
            {
                foreach (var raw in fullRegPaths)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string trimmed = raw.Trim().TrimEnd('\\');
                    if (trimmed.Length > 0 && seen.Add(trimmed))
                        paths.Add(trimmed);
                }
            }

            if (paths.Count == 0)
            {
                err = "No registry keys specified for backup.";
                return false;
            }

            var sb = new StringBuilder();
            sb.Append(RegHeader).Append("\r\n\r\n");

            int exportedTopKeys = 0;
            var notes = new List<string>();
            string firstCanonical = null;

            foreach (var p in paths)
            {
                RegistryHive hive;
                string rootName;
                string subKey;
                string parseErr;
                if (!TryParseFullKeyPath(p, out hive, out rootName, out subKey, out parseErr))
                {
                    notes.Add(parseErr);
                    sb.Append("; skipped invalid path: ").Append(p).Append("\r\n\r\n");
                    continue;
                }

                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, RegView))
                    using (var key = string.IsNullOrEmpty(subKey) ? null : baseKey.OpenSubKey(subKey, false))
                    {
                        if (key == null)
                        {
                            notes.Add("Key not found: " + rootName + "\\" + subKey);
                            sb.Append("; key not found: ").Append(rootName).Append('\\').Append(subKey).Append("\r\n\r\n");
                            continue;
                        }

                        ExportKeyRecursive(key, rootName, subKey, sb);
                        exportedTopKeys++;
                        if (firstCanonical == null)
                            firstCanonical = rootName + "\\" + subKey;
                    }
                }
                catch (Exception ex)
                {
                    notes.Add(rootName + "\\" + subKey + ": " + ex.Message);
                    sb.Append("; unreadable key: ").Append(rootName).Append('\\').Append(subKey).Append(" (").Append(ex.Message).Append(")\r\n\r\n");
                }
            }

            if (exportedTopKeys == 0)
            {
                err = notes.Count > 0
                    ? "Backup aborted (no readable keys): " + string.Join("; ", notes.Take(3))
                    : "Backup aborted: none of the specified registry keys exist.";
                return false;
            }

            string id = Guid.NewGuid().ToString("N");
            string filePath = Path.Combine(BackupsDir, BuildFileName(category, id));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                File.WriteAllText(filePath, sb.ToString(), RegEncoding);
            }
            catch (Exception ex)
            {
                err = "Failed to write backup file: " + ex.Message;
                Log.Error("backup write " + filePath, ex);
                return false;
            }

            string keySummary = exportedTopKeys == 1
                ? firstCanonical
                : firstCanonical + " (+" + (exportedTopKeys - 1) + " more)";

            var created = new BackupEntry
            {
                Id = id,
                TimeUtc = DateTime.UtcNow.ToString("o"),
                Category = string.IsNullOrWhiteSpace(category) ? "Registry" : category,
                Description = string.IsNullOrWhiteSpace(description) ? "Registry key backup" : description,
                RegPath = filePath,
                KeySummary = keySummary,
                ItemCount = exportedTopKeys,
                Restored = false
            };

            if (!AppendEntry(created, out err))
                return false;

            entry = created;
            Log.Write("BACKUP saved " + filePath + " (" + exportedTopKeys + " key(s))");
            return true;
        }

        public static bool BackupRegValue(string category, string description, string fullKeyPath, string valueName, out BackupEntry entry, out string err)
        {
            entry = null;
            err = null;

            RegistryHive hive;
            string rootName;
            string subKey;
            string parseErr;
            if (!TryParseFullKeyPath(fullKeyPath, out hive, out rootName, out subKey, out parseErr))
            {
                err = parseErr;
                return false;
            }

            string vName = valueName ?? "";
            string canonical = string.IsNullOrEmpty(subKey) ? rootName : (rootName + "\\" + subKey);

            var sb = new StringBuilder();
            sb.Append(RegHeader).Append("\r\n\r\n");

            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, RegView))
                using (var key = string.IsNullOrEmpty(subKey) ? baseKey : baseKey.OpenSubKey(subKey, false))
                {
                    if (key == null)
                    {
                        // Key did not exist previously: restore removes the key cleanly instead of creating an empty key.
                        sb.Append("; key did not exist prior to change\r\n");
                        sb.Append("[-").Append(canonical).Append("]\r\n\r\n");
                    }
                    else
                    {
                        var names = key.GetValueNames();
                        bool exists = names != null && names.Any(n => string.Equals(n ?? "", vName, StringComparison.OrdinalIgnoreCase));
                        sb.Append('[').Append(canonical).Append("]\r\n");

                        if (!exists)
                        {
                            sb.Append("; value did not exist prior to change\r\n");
                            sb.Append(FormatValueName(vName)).Append("=-\r\n\r\n");
                        }
                        else
                        {
                            object val = key.GetValue(vName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            RegistryValueKind kind = key.GetValueKind(vName);
                            string line = FormatValueEntry(vName, val, kind);
                            if (line != null)
                                sb.Append(line).Append("\r\n\r\n");
                            else
                            {
                                sb.Append("; unsupported value kind ").Append(kind).Append("\r\n");
                                err = "Unsupported registry value kind: " + kind;
                                return false;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                err = "Failed to read registry value for backup: " + ex.Message;
                Log.Error("backup value " + canonical, ex);
                return false;
            }

            string id = Guid.NewGuid().ToString("N");
            string filePath = Path.Combine(BackupsDir, BuildFileName(category, id));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                File.WriteAllText(filePath, sb.ToString(), RegEncoding);
            }
            catch (Exception ex)
            {
                err = "Failed to write backup file: " + ex.Message;
                Log.Error("backup value write " + filePath, ex);
                return false;
            }

            string displayVal = vName.Length == 0 ? "(Default)" : vName;
            var created = new BackupEntry
            {
                Id = id,
                TimeUtc = DateTime.UtcNow.ToString("o"),
                Category = string.IsNullOrWhiteSpace(category) ? "Registry Value" : category,
                Description = string.IsNullOrWhiteSpace(description) ? ("Backup of " + displayVal) : description,
                RegPath = filePath,
                KeySummary = canonical + " [" + displayVal + "]",
                ItemCount = 1,
                Restored = false
            };

            if (!AppendEntry(created, out err))
                return false;

            entry = created;
            Log.Write("BACKUP value saved " + filePath + " (" + created.KeySummary + ")");
            return true;
        }

        public static List<BackupEntry> LoadAll()
        {
            lock (Gate)
            {
                var list = Json.Load<List<BackupEntry>>(IndexPath);
                if (list == null) return new List<BackupEntry>();
                return list.OrderByDescending(e => e.TimeUtc ?? "", StringComparer.Ordinal).ToList();
            }
        }

        public static bool Restore(BackupEntry entry, out string err)
        {
            err = null;
            if (entry == null)
            {
                err = "No backup entry selected.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(entry.RegPath) || !File.Exists(entry.RegPath))
            {
                err = "Backup .reg file not found: " + (entry.RegPath ?? "(empty)");
                return false;
            }

            if (!RestoreRegFileToKey(entry.RegPath, out err))
                return false;

            entry.Restored = true;
            lock (Gate)
            {
                var list = Json.Load<List<BackupEntry>>(IndexPath) ?? new List<BackupEntry>();
                var match = list.FirstOrDefault(e => string.Equals(e.Id, entry.Id, StringComparison.Ordinal));
                if (match != null)
                {
                    match.Restored = true;
                    Json.Save(IndexPath, list);
                }
            }

            Log.Write("BACKUP restored " + entry.RegPath);
            return true;
        }

        public static bool ExportKeyToRegFile(RegistryKey root, string rootName, string subKeyPath, string regFilePath, out string err)
        {
            err = null;
            if (root == null)
            {
                err = "Registry root key is null.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(regFilePath))
            {
                err = "Output .reg file path is empty.";
                return false;
            }

            string normalizedRoot = NormalizeRootName(rootName);
            string cleanSub = (subKeyPath ?? "").Trim().TrimStart('\\').TrimEnd('\\');
            bool disposeKey = false;
            RegistryKey target = null;

            try
            {
                if (cleanSub.Length == 0)
                {
                    target = root;
                }
                else
                {
                    target = root.OpenSubKey(cleanSub, false);
                    disposeKey = true;
                }

                if (target == null)
                {
                    err = "Registry key not found: " + normalizedRoot + "\\" + cleanSub;
                    return false;
                }

                var sb = new StringBuilder();
                sb.Append(RegHeader).Append("\r\n\r\n");
                ExportKeyRecursive(target, normalizedRoot, cleanSub, sb);

                string dir = Path.GetDirectoryName(regFilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(regFilePath, sb.ToString(), RegEncoding);
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                Log.Error("export reg " + regFilePath, ex);
                return false;
            }
            finally
            {
                if (disposeKey && target != null)
                    target.Dispose();
            }
        }

        public static bool RestoreRegFileToKey(string regFilePath, out string err)
        {
            err = null;
            if (string.IsNullOrWhiteSpace(regFilePath) || !File.Exists(regFilePath))
            {
                err = "Backup .reg file does not exist: " + (regFilePath ?? "(empty)");
                return false;
            }

            string regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
            if (!File.Exists(regExe)) regExe = "reg.exe";

            int exitCode;
            string output = Proc.Run(regExe, "import \"" + regFilePath + "\"", 30000, out exitCode);
            if (exitCode == 0)
                return true;

            err = string.IsNullOrWhiteSpace(output)
                ? ("reg.exe import failed with exit code " + exitCode)
                : output.Trim();
            Log.Write("BACKUP restore failed (" + exitCode + ") " + regFilePath + ": " + err);
            return false;
        }

        internal static bool TryParseFullKeyPath(string fullPath, out RegistryHive hive, out string canonicalRoot, out string subKey, out string err)
        {
            hive = RegistryHive.CurrentUser;
            canonicalRoot = "";
            subKey = "";
            err = null;

            if (string.IsNullOrWhiteSpace(fullPath))
            {
                err = "Registry path is empty.";
                return false;
            }

            string p = fullPath.Trim().TrimEnd('\\');
            int slash = p.IndexOf('\\');
            string rootToken = slash < 0 ? p : p.Substring(0, slash);
            subKey = slash < 0 ? "" : p.Substring(slash + 1).TrimStart('\\');

            switch (rootToken.ToUpperInvariant())
            {
                case "HKCU":
                case "HKEY_CURRENT_USER":
                    hive = RegistryHive.CurrentUser;
                    canonicalRoot = "HKEY_CURRENT_USER";
                    return true;
                case "HKLM":
                case "HKEY_LOCAL_MACHINE":
                    hive = RegistryHive.LocalMachine;
                    canonicalRoot = "HKEY_LOCAL_MACHINE";
                    return true;
                case "HKCR":
                case "HKEY_CLASSES_ROOT":
                    hive = RegistryHive.ClassesRoot;
                    canonicalRoot = "HKEY_CLASSES_ROOT";
                    return true;
                case "HKU":
                case "HKEY_USERS":
                    hive = RegistryHive.Users;
                    canonicalRoot = "HKEY_USERS";
                    return true;
                case "HKCC":
                case "HKEY_CURRENT_CONFIG":
                    hive = RegistryHive.CurrentConfig;
                    canonicalRoot = "HKEY_CURRENT_CONFIG";
                    return true;
                default:
                    err = "Unsupported registry root: " + rootToken;
                    return false;
            }
        }

        internal static string NormalizeRootName(string rootName)
        {
            string r = (rootName ?? "").Trim().TrimEnd('\\');
            switch (r.ToUpperInvariant())
            {
                case "HKCU":
                case "HKEY_CURRENT_USER":
                    return "HKEY_CURRENT_USER";
                case "HKLM":
                case "HKEY_LOCAL_MACHINE":
                    return "HKEY_LOCAL_MACHINE";
                case "HKCR":
                case "HKEY_CLASSES_ROOT":
                    return "HKEY_CLASSES_ROOT";
                case "HKU":
                case "HKEY_USERS":
                    return "HKEY_USERS";
                case "HKCC":
                case "HKEY_CURRENT_CONFIG":
                    return "HKEY_CURRENT_CONFIG";
                default:
                    return r;
            }
        }

        static void ExportKeyRecursive(RegistryKey key, string rootName, string subKeyPath, StringBuilder sb)
        {
            string fullHeader = string.IsNullOrEmpty(subKeyPath) ? rootName : (rootName + "\\" + subKeyPath);
            sb.Append('[').Append(fullHeader).Append("]\r\n");

            string[] valueNames = null;
            try { valueNames = key.GetValueNames(); }
            catch (Exception ex) { sb.Append("; unreadable values: ").Append(ex.Message).Append("\r\n"); }

            if (valueNames != null)
            {
                Array.Sort(valueNames, (a, b) =>
                {
                    if (string.IsNullOrEmpty(a)) return string.IsNullOrEmpty(b) ? 0 : -1;
                    if (string.IsNullOrEmpty(b)) return 1;
                    return StringComparer.OrdinalIgnoreCase.Compare(a, b);
                });

                foreach (var vn in valueNames)
                {
                    try
                    {
                        object val = key.GetValue(vn, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        RegistryValueKind kind = key.GetValueKind(vn);
                        string line = FormatValueEntry(vn, val, kind);
                        if (line != null)
                            sb.Append(line).Append("\r\n");
                    }
                    catch (Exception ex)
                    {
                        sb.Append("; skipped value ").Append(string.IsNullOrEmpty(vn) ? "@" : vn).Append(": ").Append(ex.Message).Append("\r\n");
                    }
                }
            }

            sb.Append("\r\n");

            string[] subNames = null;
            try { subNames = key.GetSubKeyNames(); }
            catch (Exception ex) { sb.Append("; unreadable subkeys: ").Append(ex.Message).Append("\r\n\r\n"); }

            if (subNames != null)
            {
                Array.Sort(subNames, StringComparer.OrdinalIgnoreCase);
                foreach (var sn in subNames)
                {
                    string childPath = string.IsNullOrEmpty(subKeyPath) ? sn : (subKeyPath + "\\" + sn);
                    try
                    {
                        using (var child = key.OpenSubKey(sn, false))
                        {
                            if (child != null)
                                ExportKeyRecursive(child, rootName, childPath, sb);
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.Append("; skipped unreadable subkey: ").Append(rootName).Append('\\').Append(childPath)
                          .Append(" (").Append(ex.Message).Append(")\r\n\r\n");
                    }
                }
            }
        }

        static string FormatValueName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "@";
            return "\"" + EscapeRegString(name) + "\"";
        }

        static string EscapeRegString(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        static string FormatValueEntry(string name, object val, RegistryValueKind kind)
        {
            string prefix = FormatValueName(name) + "=";
            switch (kind)
            {
                case RegistryValueKind.String:
                    {
                        string s = val as string ?? Convert.ToString(val) ?? "";
                        if (s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\0') >= 0)
                        {
                            byte[] bytes = Encoding.Unicode.GetBytes(s + "\0");
                            return FormatHexWrapped(prefix + "hex(1):", bytes);
                        }
                        return prefix + "\"" + EscapeRegString(s) + "\"";
                    }
                case RegistryValueKind.ExpandString:
                    {
                        string s = val as string ?? Convert.ToString(val) ?? "";
                        byte[] bytes = Encoding.Unicode.GetBytes(s + "\0");
                        return FormatHexWrapped(prefix + "hex(2):", bytes);
                    }
                case RegistryValueKind.MultiString:
                    {
                        string[] arr = val as string[] ?? new string[0];
                        string joined = arr.Length == 0 ? "\0" : (string.Join("\0", arr) + "\0\0");
                        byte[] bytes = Encoding.Unicode.GetBytes(joined);
                        return FormatHexWrapped(prefix + "hex(7):", bytes);
                    }
                case RegistryValueKind.DWord:
                    {
                        uint u = val is int ? unchecked((uint)(int)val) : unchecked((uint)Convert.ToInt32(val));
                        return prefix + "dword:" + u.ToString("x8");
                    }
                case RegistryValueKind.QWord:
                    {
                        long q = val is long ? (long)val : Convert.ToInt64(val);
                        byte[] bytes = BitConverter.GetBytes(q);
                        return FormatHexWrapped(prefix + "hex(b):", bytes);
                    }
                case RegistryValueKind.Binary:
                    {
                        byte[] bytes = val as byte[] ?? new byte[0];
                        return FormatHexWrapped(prefix + "hex:", bytes);
                    }
                case RegistryValueKind.None:
                    {
                        byte[] bytes = val as byte[] ?? new byte[0];
                        return FormatHexWrapped(prefix + "hex(0):", bytes);
                    }
                default:
                    {
                        var bytes = val as byte[];
                        if (bytes != null)
                            return FormatHexWrapped(prefix + "hex(" + ((int)kind).ToString("x") + "):", bytes);
                        return null;
                    }
            }
        }

        static string FormatHexWrapped(string prefix, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return prefix;

            var sb = new StringBuilder(prefix.Length + bytes.Length * 3 + 16);
            sb.Append(prefix);
            int lineLen = prefix.Length;

            for (int i = 0; i < bytes.Length; i++)
            {
                bool isLast = i == bytes.Length - 1;
                string chunk = bytes[i].ToString("x2") + (isLast ? "" : ",");
                if (lineLen + chunk.Length > 78 && i > 0)
                {
                    sb.Append("\\\r\n  ");
                    lineLen = 2;
                }
                sb.Append(chunk);
                lineLen += chunk.Length;
            }
            return sb.ToString();
        }

        static bool AppendEntry(BackupEntry entry, out string err)
        {
            err = null;
            lock (Gate)
            {
                var list = Json.Load<List<BackupEntry>>(IndexPath) ?? new List<BackupEntry>();
                list.Add(entry);
                if (!Json.Save(IndexPath, list))
                {
                    err = "Failed to update backup index: " + IndexPath;
                    return false;
                }
                return true;
            }
        }

        static string BuildFileName(string category, string id)
        {
            string cat = string.IsNullOrWhiteSpace(category) ? "reg" : category.Trim().ToLowerInvariant();
            var sb = new StringBuilder();
            foreach (char c in cat)
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                    sb.Append(c);
                else if (c == ' ')
                    sb.Append('-');
            }
            string slug = sb.Length == 0 ? "reg" : sb.ToString().Trim('-');
            if (slug.Length > 24) slug = slug.Substring(0, 24);
            string shortId = (id ?? Guid.NewGuid().ToString("N")).Substring(0, 6);
            return DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + slug + "-" + shortId + ".reg";
        }
    }
}
