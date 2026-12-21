using System;
using System.Collections.Generic;
using System.IO;

namespace CleanPC.Pro
{
    /// <summary>User settings, stored in %APPDATA%\CleanPC-Pro\settings.json.</summary>
    public class Settings
    {
        public string Theme = "System";                 // System | Light | Dark
        public string Preset = "Safe";                  // Safe | Developer | Deep | Custom
        public List<string> CustomChecked = new List<string>();
        public List<string> Exclusions = new List<string>();
        public bool RestorePointBeforeClean = false;
        public int StaleDays = 90;
        public int LargeTopN = 100;
        public int DuplicateMinMB = 1;
        public double WarnDropGB = 10;

        // v1.3.0-beta.3+ flexible scan, UX & accessibility options
        public bool ShowHoverExplanations = true;
        public bool HardlinkAwareSizing = true;
        public bool ScanElectronUpdaters = true;
        public bool ScanSquirrelPackages = true;
        public bool ScanDevPackageCaches = true;
        public bool ScanAiAgentCaches = true;
        public bool ScanIdeExtensionCaches = true;
        public bool ScanAdobeTelemetry = true;
        public bool ScanClosedAppAutosaves = true;
        public int AutosaveMinAgeDays = 14;
        public bool AutoDailySnapshot = true;
        public int SnapshotRetention = 14;
        public double LowSpaceWarnGB = 5;
        public double FontScale = 1.0;                  // 1.0 | 1.15 | 1.30
        public bool CompactRows = false;
        public bool SidebarCollapsed = false;
        public List<string> HiddenModules = new List<string>();
        public List<string> PortableSearchDirs = new List<string>();
        public int HealthAlertMinPct = 70;
        public int HealthAlertMaxTempC = 60;
        public bool StartOnOverview = false;

        static readonly object Gate = new object();
        static Settings _cur;
        public static string FilePath { get { return Path.Combine(AppInfo.DataDir, "settings.json"); } }

        public static Settings Current
        {
            get
            {
                lock (Gate)
                {
                    if (_cur == null)
                    {
                        _cur = Json.Load<Settings>(FilePath);
                        if (_cur.Exclusions == null) _cur.Exclusions = new List<string>();
                        if (_cur.CustomChecked == null) _cur.CustomChecked = new List<string>();
                        if (_cur.HiddenModules == null) _cur.HiddenModules = new List<string>();
                        if (_cur.PortableSearchDirs == null) _cur.PortableSearchDirs = new List<string>();
                        if (_cur.HealthAlertMinPct < 10 || _cur.HealthAlertMinPct > 99) _cur.HealthAlertMinPct = 70;
                        if (_cur.HealthAlertMaxTempC < 35 || _cur.HealthAlertMaxTempC > 95) _cur.HealthAlertMaxTempC = 60;
                        if (_cur.AutosaveMinAgeDays < 1) _cur.AutosaveMinAgeDays = 14;
                        if (_cur.SnapshotRetention < 2) _cur.SnapshotRetention = 14;
                        if (_cur.LowSpaceWarnGB < 0.5) _cur.LowSpaceWarnGB = 5;
                        if (_cur.FontScale < 0.8 || _cur.FontScale > 2.0) _cur.FontScale = 1.0;
                        CleanGuard.SetExclusions(_cur.Exclusions);
                    }
                    return _cur;
                }
            }
        }

        public static void Reload()
        {
            lock (Gate) { _cur = null; }
            var _ = Current;
        }

        public void Save()
        {
            CleanGuard.SetExclusions(Exclusions);
            Json.Save(FilePath, this);
        }
    }
}
