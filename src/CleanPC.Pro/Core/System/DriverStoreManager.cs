using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanPC.Pro
{
    public class DriverPackageInfo : ObservableObject, ITickable
    {
        bool _isChecked;
        public bool IsChecked
        {
            get { return _isChecked; }
            set { Set(ref _isChecked, CanDelete && value); }
        }

        string _publishedName = "";
        public string PublishedName
        {
            get { return _publishedName; }
            set
            {
                string v = value ?? "";
                if (Set(ref _publishedName, v))
                {
                    Raise("IsOem");
                    EnforceDeleteInvariants();
                }
            }
        }

        string _originalName = "";
        public string OriginalName
        {
            get { return _originalName; }
            set { Set(ref _originalName, value ?? ""); }
        }

        string _provider = "";
        public string Provider
        {
            get { return _provider; }
            set { Set(ref _provider, value ?? ""); }
        }

        string _className = "";
        public string ClassName
        {
            get { return _className; }
            set { Set(ref _className, value ?? ""); }
        }

        string _versionString = "";
        public string VersionString
        {
            get { return _versionString; }
            set { Set(ref _versionString, value ?? ""); }
        }

        string _dateString = "";
        public string DateString
        {
            get { return _dateString; }
            set { Set(ref _dateString, value ?? ""); }
        }

        Version _versionSortable = new Version(0, 0, 0, 0);
        public Version VersionSortable
        {
            get { return _versionSortable; }
            set { Set(ref _versionSortable, value ?? new Version(0, 0, 0, 0)); }
        }

        DateTime _dateSortable = DateTime.MinValue;
        public DateTime DateSortable
        {
            get { return _dateSortable; }
            set { Set(ref _dateSortable, value); }
        }

        string _signer = "";
        public string Signer
        {
            get { return _signer; }
            set { Set(ref _signer, value ?? ""); }
        }

        string _fileRepositoryPath = "";
        public string FileRepositoryPath
        {
            get { return _fileRepositoryPath; }
            set { Set(ref _fileRepositoryPath, value ?? ""); }
        }

        long _sizeBytes;
        public long SizeBytes
        {
            get { return _sizeBytes; }
            set
            {
                if (Set(ref _sizeBytes, value))
                    Raise("SizeText");
            }
        }

        public string SizeText
        {
            get { return Fmt.Size(_sizeBytes); }
        }

        public bool IsOem
        {
            get { return DriverStoreManager.IsOemInfName(_publishedName); }
        }

        bool _isInUse;
        public bool IsInUse
        {
            get { return _isInUse; }
            set
            {
                if (Set(ref _isInUse, value))
                    EnforceDeleteInvariants();
            }
        }

        bool _isLatestInGroup;
        public bool IsLatestInGroup
        {
            get { return _isLatestInGroup; }
            set
            {
                if (Set(ref _isLatestInGroup, value))
                    EnforceDeleteInvariants();
            }
        }

        bool _canDelete;
        public bool CanDelete
        {
            get { return _canDelete && IsOem && !_isInUse && !_isLatestInGroup; }
            set
            {
                bool effective = value && IsOem && !_isInUse && !_isLatestInGroup;
                bool prev = _canDelete;
                _canDelete = effective;
                if (prev != effective)
                {
                    Raise("CanDelete");
                    Raise("RiskText");
                }
                if (!effective && _isChecked)
                {
                    _isChecked = false;
                    Raise("IsChecked");
                }
            }
        }

        string _statusText = "Protected";
        public string StatusText
        {
            get { return _statusText; }
            set { Set(ref _statusText, value ?? ""); }
        }

        public string RiskText
        {
            get { return CanDelete ? "Optional" : "Protected"; }
        }

        string _tooltipTitle = "";
        public string TooltipTitle
        {
            get { return _tooltipTitle; }
            set { Set(ref _tooltipTitle, value ?? ""); }
        }

        string _tooltipWhat = "";
        public string TooltipWhat
        {
            get { return _tooltipWhat; }
            set { Set(ref _tooltipWhat, value ?? ""); }
        }

        string _tooltipImpact = "";
        public string TooltipImpact
        {
            get { return _tooltipImpact; }
            set { Set(ref _tooltipImpact, value ?? ""); }
        }

        string _tooltipRecommendation = "";
        public string TooltipRecommendation
        {
            get { return _tooltipRecommendation; }
            set { Set(ref _tooltipRecommendation, value ?? ""); }
        }

        string _tooltipPaths = "";
        public string TooltipPaths
        {
            get { return _tooltipPaths; }
            set { Set(ref _tooltipPaths, value ?? ""); }
        }

        void EnforceDeleteInvariants()
        {
            if (_canDelete && (!IsOem || _isInUse || _isLatestInGroup))
            {
                _canDelete = false;
                Raise("CanDelete");
                Raise("RiskText");
            }
            if (!CanDelete && _isChecked)
            {
                _isChecked = false;
                Raise("IsChecked");
            }
        }
    }

    /// <summary>Enumerates Windows DriverStore packages, identifies superseded OEM duplicates, and safely deletes user-selected packages via pnputil without /force.</summary>
    public static class DriverStoreManager
    {
        static readonly Regex StrictOemInfRegex = new Regex(@"^oem[0-9]+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex LeadingDigitsRegex = new Regex(@"^\d+", RegexOptions.CultureInvariant);
        static readonly Version ZeroVersion = new Version(0, 0, 0, 0);

        static readonly string[] DateFormats =
        {
            "MM/dd/yyyy",
            "M/d/yyyy",
            "yyyy-MM-dd",
            "yyyy/MM/dd",
            "dd.MM.yyyy",
            "d.M.yyyy",
            "MM-dd-yyyy",
            "M-d-yyyy"
        };

        sealed class InfMeta
        {
            public bool Parsed;
            public Version Version;
            public DateTime Date = DateTime.MinValue;
            public string Provider = "";
        }

        internal static bool IsOemInfName(string publishedName)
        {
            if (string.IsNullOrWhiteSpace(publishedName)) return false;
            string s = publishedName.Trim();
            return s.StartsWith("oem", StringComparison.OrdinalIgnoreCase) &&
                   s.EndsWith(".inf", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Parses Windows pnputil /enum-drivers (and legacy -e) output into driver package entries. Never throws.</summary>
        public static List<DriverPackageInfo> ParsePnputilOutput(string output)
        {
            var result = new List<DriverPackageInfo>();
            if (string.IsNullOrWhiteSpace(output)) return result;

            string[] lines = output.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            DriverPackageInfo current = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    FlushPackage(result, ref current);
                    continue;
                }

                string trimmed = raw.Trim();
                int colon = trimmed.IndexOfAny(new[] { ':', '\uFF1A' });
                if (colon <= 0) continue;

                string key = NormalizeLabel(trimmed.Substring(0, colon));
                string val = trimmed.Substring(colon + 1).Trim();

                if (IsPublishedNameLabel(key))
                {
                    if (current != null && !string.IsNullOrWhiteSpace(current.PublishedName))
                        FlushPackage(result, ref current);
                    if (current == null) current = new DriverPackageInfo();
                    current.PublishedName = val;
                    continue;
                }

                if (current == null)
                {
                    // Fallback for localized pnputil headers whose first field value is a strict oemN.inf name.
                    if (StrictOemInfRegex.IsMatch(val))
                    {
                        current = new DriverPackageInfo { PublishedName = val };
                    }
                    continue;
                }

                if (key == "class guid" || key == "extension id" || key == "attributes" || key == "whql logo" || key == "catalog file" || key == "inbox")
                {
                    continue;
                }

                if (key == "original name" || key == "original inf name" || key == "inf name")
                {
                    current.OriginalName = val;
                }
                else if (key == "provider name" || key == "driver package provider" || key == "provider")
                {
                    current.Provider = val;
                }
                else if (key == "class name" || key == "class")
                {
                    current.ClassName = val;
                }
                else if (key == "driver version" || key == "driver date and version" || key == "version")
                {
                    ParseDriverVersionField(val, current);
                }
                else if (key == "signer name" || key == "signer")
                {
                    current.Signer = val;
                }
            }

            FlushPackage(result, ref current);
            return result;
        }

        /// <summary>Marks active drivers, identifies the latest package per (Provider, OriginalName, ClassName) OEM group, and updates CanDelete/StatusText/RiskText/tooltips.</summary>
        public static void ClassifySuperseded(IList<DriverPackageInfo> packages, ISet<string> activeOemInfs)
        {
            if (packages == null) return;

            var activeIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (activeOemInfs != null)
            {
                foreach (string inf in activeOemInfs)
                {
                    if (!string.IsNullOrWhiteSpace(inf))
                        activeIgnoreCase.Add(inf.Trim());
                }
            }

            var groups = new Dictionary<string, List<DriverPackageInfo>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < packages.Count; i++)
            {
                DriverPackageInfo p = packages[i];
                if (p == null) continue;

                string pub = (p.PublishedName ?? "").Trim();
                p.IsInUse = pub.Length > 0 && activeIgnoreCase.Contains(pub);
                p.IsLatestInGroup = false;
                p.CanDelete = false;

                if (!p.IsOem) continue;

                string orig = (p.OriginalName ?? "").Trim();
                if (orig.Length == 0)
                {
                    // Fail safe: never merge packages missing OriginalName into one group.
                    p.IsLatestInGroup = true;
                    continue;
                }

                string key = (p.Provider ?? "").Trim().ToUpperInvariant() + "\0" +
                             orig.ToUpperInvariant() + "\0" +
                             (p.ClassName ?? "").Trim().ToUpperInvariant();

                List<DriverPackageInfo> list;
                if (!groups.TryGetValue(key, out list))
                {
                    list = new List<DriverPackageInfo>();
                    groups[key] = list;
                }
                list.Add(p);
            }

            foreach (var kv in groups)
            {
                List<DriverPackageInfo> group = kv.Value;
                if (group.Count == 0) continue;

                DriverPackageInfo latest = group[0];
                for (int i = 1; i < group.Count; i++)
                {
                    if (CompareForLatest(group[i], latest) > 0)
                        latest = group[i];
                }
                latest.IsLatestInGroup = true;
            }

            for (int i = 0; i < packages.Count; i++)
            {
                DriverPackageInfo p = packages[i];
                if (p == null) continue;

                p.CanDelete = p.IsOem && !p.IsInUse && !p.IsLatestInGroup;
                if (!p.CanDelete) p.IsChecked = false;

                if (!p.IsOem)
                    p.StatusText = "Inbox Protected";
                else if (p.IsInUse)
                    p.StatusText = "Active (In Use)";
                else if (p.IsLatestInGroup)
                    p.StatusText = "Latest Version";
                else
                    p.StatusText = "Superseded Duplicate";

                UpdateTooltips(p, null);
            }
        }

        /// <summary>Scans installed DriverStore packages, queries active drivers via WMI (fail-safe if unavailable/empty), measures FileRepository sizes, and classifies superseded OEM packages.</summary>
        public static List<DriverPackageInfo> ScanAll(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            int exitCode;
            string pnputilPath = GetPnputilPath();
            string output = Proc.Run(pnputilPath, "/enum-drivers", 60000, out exitCode);
            if (exitCode != 0)
            {
                Log.Write("DriverStore pnputil /enum-drivers exit=" + exitCode);
            }

            List<DriverPackageInfo> packages = ParsePnputilOutput(output);
            if (packages.Count == 0) return packages;

            ct.ThrowIfCancellationRequested();

            // Query active driver INF names via WMI. Fail safe if WMI fails or returns empty.
            var activeOemInfs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool activeSetValid = false;
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT InfName FROM Win32_PnPSignedDriver"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementBaseObject mo in results)
                    {
                        using (mo)
                        {
                            ct.ThrowIfCancellationRequested();
                            object raw = mo["InfName"];
                            string inf = raw == null ? "" : raw.ToString().Trim();
                            if (inf.Length > 0) activeOemInfs.Add(inf);
                        }
                    }
                }
                activeSetValid = activeOemInfs.Count > 0;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Log.Error("DriverStore Win32_PnPSignedDriver", e);
                activeSetValid = false;
            }

            if (!activeSetValid)
            {
                Log.Write("DriverStore: active driver set unavailable or empty; failing safe (all packages protected).");
            }

            // Measure FileRepository folders with disambiguation by INF DriverVer when multiple folders match.
            MeasureFileRepositorySizes(packages, ct);

            ClassifySuperseded(packages, activeOemInfs);

            if (!activeSetValid)
            {
                const string safetyNote = "Active driver check (WMI Win32_PnPSignedDriver) failed or returned empty. All packages are marked Protected as a fail-safe.";
                for (int i = 0; i < packages.Count; i++)
                {
                    DriverPackageInfo p = packages[i];
                    p.CanDelete = false;
                    p.IsChecked = false;
                    if (p.IsOem && !p.IsLatestInGroup)
                        p.StatusText = "Protected (Unverified)";
                    UpdateTooltips(p, p.IsOem ? safetyNote : null);
                }
            }

            packages.Sort(CompareForDisplay);
            return packages;
        }

        /// <summary>Deletes validated superseded OEM driver packages via pnputil.exe /delete-driver (never /force).</summary>
        public static void DeleteSelected(IEnumerable<DriverPackageInfo> selected, out int deletedCount, out long freedBytes, out List<string> errors)
        {
            deletedCount = 0;
            freedBytes = 0;
            errors = new List<string>();
            if (selected == null) return;

            string pnputilPath = GetPnputilPath();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (DriverPackageInfo p in selected)
            {
                if (p == null) continue;
                string pub = (p.PublishedName ?? "").Trim();

                if (!p.CanDelete || !p.IsOem || p.IsInUse || p.IsLatestInGroup || !StrictOemInfRegex.IsMatch(pub))
                {
                    string label = pub.Length > 0 ? pub : "(unknown)";
                    errors.Add(label + ": skipped (protected or invalid OEM driver package name)");
                    Log.Write("DriverStore SKIP " + label + " (failed safety re-check)");
                    continue;
                }

                if (!seen.Add(pub)) continue;

                int code;
                string output = Proc.Run(pnputilPath, "/delete-driver " + pub, 120000, out code);
                if (code == 0)
                {
                    deletedCount++;
                    if (p.SizeBytes > 0) freedBytes += p.SizeBytes;
                    Log.Write("DriverStore DELETED " + pub + " (" + p.OriginalName + ", " + p.SizeText + ")");
                }
                else
                {
                    string detail = CompactError(output);
                    string msg = pub + ": pnputil exit " + code + (detail.Length > 0 ? " — " + detail : "");
                    errors.Add(msg);
                    Log.Write("DriverStore FAIL " + msg);
                }
            }
        }

        static void FlushPackage(List<DriverPackageInfo> list, ref DriverPackageInfo current)
        {
            if (current != null && !string.IsNullOrWhiteSpace(current.PublishedName))
            {
                current.PublishedName = current.PublishedName.Trim();
                current.OriginalName = (current.OriginalName ?? "").Trim();
                current.Provider = (current.Provider ?? "").Trim();
                current.ClassName = (current.ClassName ?? "").Trim();
                current.Signer = (current.Signer ?? "").Trim();
                UpdateTooltips(current, null);
                list.Add(current);
            }
            current = null;
        }

        static string NormalizeLabel(string label)
        {
            if (string.IsNullOrWhiteSpace(label)) return "";
            var sb = new StringBuilder(label.Length);
            bool prevSpace = false;
            for (int i = 0; i < label.Length; i++)
            {
                char ch = label[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (!prevSpace && sb.Length > 0) sb.Append(' ');
                    prevSpace = true;
                }
                else
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    prevSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        static bool IsPublishedNameLabel(string key)
        {
            return key == "published name";
        }

        static void ParseDriverVersionField(string raw, DriverPackageInfo pkg)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;

            string[] tokens = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return;

            if (tokens.Length == 1)
            {
                DateTime singleDt;
                if (TryParseDriverDate(tokens[0], out singleDt))
                {
                    pkg.DateString = tokens[0];
                    pkg.DateSortable = singleDt;
                }
                else
                {
                    pkg.VersionString = tokens[0];
                    pkg.VersionSortable = ParseVersionSortable(tokens[0]);
                }
                return;
            }

            DateTime dt;
            if (TryParseDriverDate(tokens[0], out dt))
            {
                pkg.DateString = tokens[0].Trim().TrimEnd(',', ';');
                pkg.DateSortable = dt;
                string ver = tokens[1].Trim().TrimEnd(',', ';');
                pkg.VersionString = ver;
                pkg.VersionSortable = ParseVersionSortable(ver);
                return;
            }

            // Fallback: locate a date token and/or version-like token anywhere in the value.
            bool gotDate = false;
            bool gotVer = false;
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i].Trim().TrimEnd(',', ';');
                if (!gotDate && TryParseDriverDate(tok, out dt))
                {
                    pkg.DateString = tok;
                    pkg.DateSortable = dt;
                    gotDate = true;
                }
                else if (!gotVer && tok.IndexOf('.') >= 0)
                {
                    Version v = ParseVersionSortable(tok);
                    if (v != ZeroVersion || tok.StartsWith("0.", StringComparison.Ordinal))
                    {
                        pkg.VersionString = tok;
                        pkg.VersionSortable = v;
                        gotVer = true;
                    }
                }
            }

            if (!gotVer && !gotDate)
            {
                pkg.VersionString = raw.Trim();
                pkg.VersionSortable = ParseVersionSortable(raw.Trim());
            }
        }

        static bool TryParseDriverDate(string text, out DateTime result)
        {
            result = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string t = text.Trim().TrimEnd(',', ';');
            if (DateTime.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
                return true;

            int dots = 0;
            for (int i = 0; i < t.Length; i++)
                if (t[i] == '.') dots++;
            if (dots == 1 || dots >= 3) return false;

            if (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
                return true;
            if (DateTime.TryParse(t, CultureInfo.CurrentCulture, DateTimeStyles.None, out result))
                return true;
            return false;
        }

        static Version ParseVersionSortable(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return ZeroVersion;

            string[] parts = text.Trim().Split('.');
            int[] nums = new int[4];
            bool any = false;

            for (int i = 0; i < parts.Length && i < 4; i++)
            {
                string part = parts[i].Trim();
                int n;
                if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 0)
                {
                    nums[i] = n;
                    any = true;
                }
                else
                {
                    Match m = LeadingDigitsRegex.Match(part);
                    if (m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 0)
                    {
                        nums[i] = n;
                        any = true;
                    }
                }
            }

            return any ? new Version(nums[0], nums[1], nums[2], nums[3]) : ZeroVersion;
        }

        static Version NormalizeVersion(Version v)
        {
            if (v == null) return ZeroVersion;
            int maj = v.Major < 0 ? 0 : v.Major;
            int min = v.Minor < 0 ? 0 : v.Minor;
            int bld = v.Build < 0 ? 0 : v.Build;
            int rev = v.Revision < 0 ? 0 : v.Revision;
            return new Version(maj, min, bld, rev);
        }

        static int CompareVersions(Version a, Version b)
        {
            return NormalizeVersion(a).CompareTo(NormalizeVersion(b));
        }

        static int CompareForLatest(DriverPackageInfo a, DriverPackageInfo b)
        {
            int c = CompareVersions(a.VersionSortable, b.VersionSortable);
            if (c != 0) return c;

            c = a.DateSortable.CompareTo(b.DateSortable);
            if (c != 0) return c;

            if (a.IsInUse != b.IsInUse) return a.IsInUse ? 1 : -1;

            int numA = ExtractOemNumber(a.PublishedName);
            int numB = ExtractOemNumber(b.PublishedName);
            if (numA != numB) return numA.CompareTo(numB);

            return string.Compare(a.PublishedName, b.PublishedName, StringComparison.OrdinalIgnoreCase);
        }

        static int ExtractOemNumber(string publishedName)
        {
            if (string.IsNullOrWhiteSpace(publishedName)) return -1;
            string s = publishedName.Trim();
            if (!StrictOemInfRegex.IsMatch(s)) return -1;
            int n;
            if (int.TryParse(s.Substring(3, s.Length - 7), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                return n;
            return -1;
        }

        static int CompareForDisplay(DriverPackageInfo a, DriverPackageInfo b)
        {
            int rankA = DisplayRank(a);
            int rankB = DisplayRank(b);
            if (rankA != rankB) return rankA.CompareTo(rankB);

            int sz = b.SizeBytes.CompareTo(a.SizeBytes);
            if (sz != 0) return sz;

            int orig = string.Compare(a.OriginalName, b.OriginalName, StringComparison.OrdinalIgnoreCase);
            if (orig != 0) return orig;

            return string.Compare(a.PublishedName, b.PublishedName, StringComparison.OrdinalIgnoreCase);
        }

        static int DisplayRank(DriverPackageInfo p)
        {
            if (p.CanDelete) return 0;
            if (p.IsOem && !p.IsInUse && !p.IsLatestInGroup) return 1; // Unverified OEM when WMI failed
            if (p.IsInUse) return 2;
            if (p.IsLatestInGroup) return 3;
            return 4;
        }

        static void MeasureFileRepositorySizes(List<DriverPackageInfo> packages, CancellationToken ct)
        {
            string repoDir = GetFileRepositoryPath();
            if (!Directory.Exists(repoDir)) return;

            var byInf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(repoDir))
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name)) continue;

                    int marker = name.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
                    if (marker <= 0) continue;

                    string infKey = name.Substring(0, marker + 4);
                    List<string> list;
                    if (!byInf.TryGetValue(infKey, out list))
                    {
                        list = new List<string>();
                        byInf[infKey] = list;
                    }
                    list.Add(dir);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Log.Error("DriverStore FileRepository enum", e);
                return;
            }

            // Count how many packages share each OriginalName so single-folder collisions do not misattribute size.
            var pkgCountByOrig = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < packages.Count; i++)
            {
                string orig = (packages[i].OriginalName ?? "").Trim();
                if (orig.Length == 0) continue;
                int count;
                pkgCountByOrig.TryGetValue(orig, out count);
                pkgCountByOrig[orig] = count + 1;
            }

            var metaCache = new Dictionary<string, InfMeta>(StringComparer.OrdinalIgnoreCase);
            var sizeCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Resolve packages with exact OriginalName matches first (OEM packages before inbox).
            var ordered = packages.OrderByDescending(p => p.IsOem).ThenByDescending(p => p.DateSortable).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                DriverPackageInfo p = ordered[i];
                string orig = (p.OriginalName ?? "").Trim();
                if (orig.Length == 0) continue;

                List<string> candidates;
                if (!byInf.TryGetValue(orig, out candidates) || candidates.Count == 0) continue;

                string chosen = null;
                int sharedCount;
                pkgCountByOrig.TryGetValue(orig, out sharedCount);

                if (candidates.Count == 1 && sharedCount == 1)
                {
                    chosen = candidates[0];
                }
                else
                {
                    int bestScore = 0;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        string folder = candidates[c];
                        InfMeta meta;
                        if (!metaCache.TryGetValue(folder, out meta))
                        {
                            meta = ReadInfMeta(folder, orig);
                            metaCache[folder] = meta;
                        }

                        int score = ScoreCandidate(p, meta);
                        if (score <= 0) continue;

                        bool isClaimed = claimed.Contains(folder);
                        int effectiveScore = isClaimed ? score - 1 : score;
                        if (effectiveScore > bestScore)
                        {
                            bestScore = effectiveScore;
                            chosen = folder;
                        }
                    }

                    if (chosen == null && candidates.Count == 1 && !claimed.Contains(candidates[0]))
                    {
                        InfMeta meta;
                        if (!metaCache.TryGetValue(candidates[0], out meta))
                        {
                            meta = ReadInfMeta(candidates[0], orig);
                            metaCache[candidates[0]] = meta;
                        }
                        if (!meta.Parsed) chosen = candidates[0];
                    }
                }

                if (chosen == null) continue;

                claimed.Add(chosen);
                p.FileRepositoryPath = chosen;

                long size;
                if (!sizeCache.TryGetValue(chosen, out size))
                {
                    size = CleanOps.DirSize(chosen, ct, null);
                    sizeCache[chosen] = size;
                }
                p.SizeBytes = size;
            }
        }

        static int ScoreCandidate(DriverPackageInfo pkg, InfMeta meta)
        {
            if (meta == null || !meta.Parsed) return 0;

            bool verMatch = meta.Version != null && CompareVersions(pkg.VersionSortable, ZeroVersion) != 0 &&
                            CompareVersions(pkg.VersionSortable, meta.Version) == 0;
            bool dateMatch = meta.Date != DateTime.MinValue && pkg.DateSortable != DateTime.MinValue &&
                             pkg.DateSortable.Date == meta.Date.Date;

            int score = 0;
            if (verMatch && dateMatch) score = 60;
            else if (verMatch) score = 40;
            else if (dateMatch) score = 20;

            if (score > 0 && !string.IsNullOrEmpty(meta.Provider) && !string.IsNullOrEmpty(pkg.Provider) &&
                string.Equals(meta.Provider, pkg.Provider, StringComparison.OrdinalIgnoreCase))
            {
                score += 5;
            }

            return score;
        }

        static InfMeta ReadInfMeta(string folderPath, string expectedOriginalName)
        {
            var meta = new InfMeta();
            try
            {
                string infPath = null;
                if (!string.IsNullOrWhiteSpace(expectedOriginalName))
                {
                    string direct = Path.Combine(folderPath, expectedOriginalName);
                    if (File.Exists(direct)) infPath = direct;
                }

                if (infPath == null)
                {
                    foreach (string f in Directory.EnumerateFiles(folderPath, "*.inf", SearchOption.TopDirectoryOnly))
                    {
                        infPath = f;
                        break;
                    }
                }

                if (infPath == null) return meta;
                var fi = new FileInfo(infPath);
                if (!fi.Exists || CleanOps.IsReparse(fi)) return meta;

                bool inVersion = false;
                int lineCount = 0;
                using (var sr = new StreamReader(infPath, Encoding.Default, true))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null && lineCount < 500)
                    {
                        lineCount++;
                        string trimmed = line.Trim();
                        if (trimmed.Length == 0 || trimmed[0] == ';') continue;

                        if (trimmed[0] == '[' && trimmed.IndexOf(']') > 0)
                        {
                            string section = trimmed.Substring(1, trimmed.IndexOf(']') - 1).Trim();
                            if (inVersion) break;
                            inVersion = string.Equals(section, "Version", StringComparison.OrdinalIgnoreCase);
                            continue;
                        }

                        if (!inVersion) continue;

                        int eq = trimmed.IndexOf('=');
                        if (eq <= 0) continue;

                        string key = trimmed.Substring(0, eq).Trim();
                        string val = StripInfComment(trimmed.Substring(eq + 1)).Trim();

                        if (string.Equals(key, "DriverVer", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] parts = val.Split(',');
                            if (parts.Length >= 1)
                            {
                                DateTime dt;
                                if (TryParseDriverDate(parts[0].Trim().Trim('"'), out dt))
                                {
                                    meta.Date = dt;
                                    meta.Parsed = true;
                                }
                            }
                            if (parts.Length >= 2)
                            {
                                Version v = ParseVersionSortable(parts[1].Trim().Trim('"'));
                                if (CompareVersions(v, ZeroVersion) != 0)
                                {
                                    meta.Version = v;
                                    meta.Parsed = true;
                                }
                            }
                        }
                        else if (string.Equals(key, "Provider", StringComparison.OrdinalIgnoreCase))
                        {
                            string prov = val.Trim().Trim('"');
                            if (prov.Length > 0 && !(prov.StartsWith("%", StringComparison.Ordinal) && prov.EndsWith("%", StringComparison.Ordinal)))
                                meta.Provider = prov;
                        }
                    }
                }
            }
            catch { }
            return meta;
        }

        static string StripInfComment(string value)
        {
            bool inQuotes = false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch == '"') inQuotes = !inQuotes;
                else if (ch == ';' && !inQuotes) return value.Substring(0, i);
            }
            return value;
        }

        static void UpdateTooltips(DriverPackageInfo p, string safetyNote)
        {
            string titleBase = !string.IsNullOrEmpty(p.OriginalName) ? p.OriginalName : p.PublishedName;
            p.TooltipTitle = string.IsNullOrEmpty(p.PublishedName) || string.Equals(titleBase, p.PublishedName, StringComparison.OrdinalIgnoreCase)
                ? titleBase
                : titleBase + " (" + p.PublishedName + ")";

            var what = new StringBuilder();
            if (!string.IsNullOrEmpty(p.Provider)) what.Append(p.Provider);
            if (!string.IsNullOrEmpty(p.ClassName))
            {
                if (what.Length > 0) what.Append(" — ");
                what.Append(p.ClassName).Append(" driver");
            }
            else if (what.Length > 0)
            {
                what.Append(" driver package");
            }
            else
            {
                what.Append("Windows driver package");
            }

            if (!string.IsNullOrEmpty(p.VersionString))
                what.Append(", version ").Append(p.VersionString);
            if (!string.IsNullOrEmpty(p.DateString))
                what.Append(" (").Append(p.DateString).Append(")");
            if (!string.IsNullOrEmpty(p.Signer))
                what.Append(". Signed by ").Append(p.Signer).Append(".");
            else
                what.Append(".");
            p.TooltipWhat = what.ToString();

            if (!string.IsNullOrEmpty(safetyNote))
            {
                p.TooltipImpact = safetyNote;
                p.TooltipRecommendation = "Do not delete — retry scanning once WMI active driver detection succeeds.";
            }
            else if (!p.IsOem)
            {
                p.TooltipImpact = "Inbox Windows driver package. Protected so Windows hardware support and boot stability remain intact.";
                p.TooltipRecommendation = "Protected — cannot be removed.";
            }
            else if (p.IsInUse)
            {
                p.TooltipImpact = "This driver package is currently bound to an active device in Windows.";
                p.TooltipRecommendation = "Protected — kept automatically while in use.";
            }
            else if (p.IsLatestInGroup)
            {
                p.TooltipImpact = "Newest installed version for this Provider / INF / Class group.";
                p.TooltipRecommendation = "Protected — kept automatically as the latest package.";
            }
            else
            {
                p.TooltipImpact = "Older superseded OEM driver package not currently bound to any device. Deleting removes the offline rollback copy from DriverStore.";
                p.TooltipRecommendation = "Optional — safe to prune (uses pnputil /delete-driver without /force).";
            }

            var paths = new StringBuilder();
            if (!string.IsNullOrEmpty(p.FileRepositoryPath))
                paths.AppendLine(p.FileRepositoryPath);
            paths.Append("Published: ").Append(string.IsNullOrEmpty(p.PublishedName) ? "—" : p.PublishedName)
                 .Append("   Size: ").Append(p.SizeText)
                 .Append("   Status: ").Append(p.StatusText);
            p.TooltipPaths = paths.ToString();
        }

        static string GetPnputilPath()
        {
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            string sub = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
            string full = Path.Combine(sysRoot, sub, "pnputil.exe");
            return File.Exists(full) ? full : "pnputil.exe";
        }

        static string GetFileRepositoryPath()
        {
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            string sub = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
            return Path.Combine(sysRoot, sub, "DriverStore", "FileRepository");
        }

        static string CompactError(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return "";
            string[] lines = output.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("Microsoft PnP Utility", StringComparison.OrdinalIgnoreCase)) continue;
                kept.Add(t);
            }
            string joined = string.Join(" ", kept);
            return joined.Length > 220 ? joined.Substring(0, 217) + "..." : joined;
        }
    }
}
