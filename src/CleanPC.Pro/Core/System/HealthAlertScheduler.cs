using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace CleanPC.Pro
{
    public class HealthAlertResult
    {
        public List<string> Warnings = new List<string>();
        public int CheckedDrives;
        public int CheckedDisks;
    }

    /// <summary>Manages a daily Task Scheduler health check and shows a transient balloon only when warnings are found.</summary>
    public static class HealthAlertScheduler
    {
        public const string TaskName = "CleanPC-Pro Daily Health Alert";
        const double BytesPerGb = 1073741824.0;
        const int BalloonDurationMs = 8000;
        const int BalloonWaitMs = 8500;
        const int MaxBalloonBodyChars = 240;

        static readonly Regex TimeRegex = new Regex(@"^([01]\d|2[0-3]):[0-5]\d\z", RegexOptions.Compiled);

        public static bool Exists()
        {
            int c;
            Proc.Run("schtasks.exe", "/query /tn \"" + TaskName + "\"", 20000, out c);
            return c == 0;
        }

        /// <summary>Creates or updates the daily health alert task. Returns null on success, otherwise an error message.</summary>
        public static string Create(string timeHHmm = "10:00")
        {
            string time = (timeHHmm ?? "").Trim();
            if (!TimeRegex.IsMatch(time))
                return "Invalid time format. Use 24-hour HH:mm (for example, 10:00).";

            string tr = "\\\"" + AppInfo.ExePath + "\\\" --health-alert";
            string baseArgs = "/create /tn \"" + TaskName + "\" /tr \"" + tr + "\" /sc daily /st " + time;

            int c;
            string o = Proc.Run("schtasks.exe", baseArgs + " /rl highest /f", 30000, out c);
            Log.Write("HEALTH_ALERT create (highest) exit=" + c + " " + (o ?? "").Trim());
            if (c == 0) return null;

            if (!AppInfo.IsAdmin || LooksLikeAccessDenied(o))
            {
                string oFallback = Proc.Run("schtasks.exe", baseArgs + " /f", 30000, out c);
                Log.Write("HEALTH_ALERT create (standard fallback) exit=" + c + " " + (oFallback ?? "").Trim());
                if (c == 0) return null;
                string errFallback = (oFallback ?? "").Trim();
                return errFallback.Length > 0 ? errFallback : ("schtasks exited with code " + c);
            }

            string err = (o ?? "").Trim();
            return err.Length > 0 ? err : ("schtasks exited with code " + c);
        }

        /// <summary>Removes the daily health alert task. Returns null on success, otherwise an error message.</summary>
        public static string Remove()
        {
            int c;
            string o = Proc.Run("schtasks.exe", "/delete /tn \"" + TaskName + "\" /f", 30000, out c);
            Log.Write("HEALTH_ALERT delete exit=" + c + " " + (o ?? "").Trim());
            if (c == 0) return null;
            string err = (o ?? "").Trim();
            return err.Length > 0 ? err : ("schtasks exited with code " + c);
        }

        /// <summary>Evaluates drive free space and physical disk SMART/status metrics against configured alert thresholds.</summary>
        public static HealthAlertResult EvaluateAlerts(IList<DriveEntry> drives, IList<PhysicalDiskInfo> disks, double minFreeGb, int minHealthPct, int maxTempC)
        {
            var res = new HealthAlertResult();

            if (drives != null)
            {
                foreach (var d in drives)
                {
                    if (d == null) continue;
                    res.CheckedDrives++;
                    if (d.Free >= 0)
                    {
                        double freeGb = d.Free / BytesPerGb;
                        if (freeGb < minFreeGb)
                        {
                            string letter = string.IsNullOrWhiteSpace(d.Letter) ? "Drive" : d.Letter.Trim();
                            res.Warnings.Add(string.Format("{0}: low free space ({1:N1} GB free, below {2:N1} GB threshold).", letter, freeGb, minFreeGb));
                        }
                    }
                }
            }

            if (disks != null)
            {
                foreach (var disk in disks)
                {
                    if (disk == null) continue;
                    res.CheckedDisks++;

                    string name = string.IsNullOrWhiteSpace(disk.Model)
                        ? ("Disk " + disk.DeviceIndex)
                        : ("Disk " + disk.DeviceIndex + " (" + disk.Model.Trim() + ")");

                    if (disk.HealthPercent.HasValue && disk.HealthPercent.Value < minHealthPct)
                    {
                        res.Warnings.Add(string.Format("{0}: health is {1}% (below {2}% threshold).", name, disk.HealthPercent.Value, minHealthPct));
                    }

                    if (disk.TemperatureC.HasValue && disk.TemperatureC.Value >= maxTempC)
                    {
                        res.Warnings.Add(string.Format("{0}: temperature is {1} °C (at or above {2} °C threshold).", name, disk.TemperatureC.Value, maxTempC));
                    }

                    if (string.Equals(disk.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(disk.HealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase))
                    {
                        res.Warnings.Add(string.Format("{0}: health status reported as {1}.", name, disk.HealthStatus));
                    }
                }
            }

            return res;
        }

        /// <summary>Runs the headless scheduled health check, logs results, and displays a transient balloon only if warnings exist.</summary>
        public static int RunAlertCheckHeadless()
        {
            try
            {
                Log.Write("=== Health alert check start (v" + AppInfo.InformationalVersion + ") === admin=" + AppInfo.IsAdmin);
                var settings = Settings.Current;

                SpaceHistory.Record("health-alert");

                var drives = Drives.Fixed();

                if (settings.AutoDailySnapshot)
                {
                    try
                    {
                        var letters = drives.Select(d => d.Letter).ToList();
                        if (letters.Count == 0) letters.Add(AppInfo.SystemDrive);
                        FolderSnapshotStore.MaybeCaptureAutoDaily(letters, settings.SnapshotRetention, CancellationToken.None);
                    }
                    catch (Exception e)
                    {
                        Log.Error("health-alert snapshot", e);
                    }
                }

                List<PhysicalDiskInfo> disks;
                try
                {
                    disks = DiskHealthScanner.ScanAll(CancellationToken.None);
                }
                catch (Exception e)
                {
                    Log.Error("health-alert disk scan", e);
                    disks = new List<PhysicalDiskInfo>();
                }

                var result = EvaluateAlerts(
                    drives,
                    disks,
                    settings.LowSpaceWarnGB,
                    settings.HealthAlertMinPct,
                    settings.HealthAlertMaxTempC);

                Log.Write(string.Format("HEALTH_ALERT checked drives={0} disks={1} warnings={2}",
                    result.CheckedDrives, result.CheckedDisks, result.Warnings.Count));
                foreach (string w in result.Warnings)
                    Log.Write("HEALTH_ALERT WARN: " + w);

                if (result.Warnings.Count > 0)
                {
                    string title = AppInfo.Name + " — Health Alert (" + result.Warnings.Count + ")";
                    string body = BuildBalloonText(result.Warnings);
                    ShowTransientBalloon(title, body);
                }

                Log.Write("=== Health alert check end ===");
                return 0;
            }
            catch (Exception e)
            {
                Log.Error("health-alert headless", e);
                return 1;
            }
        }

        static void ShowTransientBalloon(string title, string body)
        {
            Icon icon = null;
            bool ownsIcon = false;
            try
            {
                try
                {
                    icon = Icon.ExtractAssociatedIcon(AppInfo.ExePath);
                    ownsIcon = icon != null;
                }
                catch { }

                if (icon == null)
                {
                    icon = SystemIcons.Warning;
                    ownsIcon = false;
                }

                using (var ni = new NotifyIcon())
                {
                    try
                    {
                        ni.Icon = icon;
                        ni.Text = AppInfo.Name;
                        ni.BalloonTipIcon = ToolTipIcon.Warning;
                        ni.BalloonTipTitle = title;
                        ni.BalloonTipText = body;
                        ni.Visible = true;
                        ni.ShowBalloonTip(BalloonDurationMs, title, body, ToolTipIcon.Warning);
                        Thread.Sleep(BalloonWaitMs);
                    }
                    finally
                    {
                        try { ni.Visible = false; } catch { }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("health-alert balloon", e);
            }
            finally
            {
                if (ownsIcon && icon != null)
                {
                    try { icon.Dispose(); } catch { }
                }
            }
        }

        static string BuildBalloonText(IList<string> warnings)
        {
            if (warnings == null || warnings.Count == 0) return "";
            string joined = string.Join(Environment.NewLine, warnings);
            if (joined.Length <= MaxBalloonBodyChars) return joined;

            var lines = new List<string>();
            int used = 0;
            int shown = 0;
            foreach (string w in warnings)
            {
                int reserve = warnings.Count > shown + 1 ? 20 : 0;
                int addLen = (lines.Count > 0 ? Environment.NewLine.Length : 0) + w.Length;
                if (used + addLen + reserve <= MaxBalloonBodyChars)
                {
                    lines.Add(w);
                    used += addLen;
                    shown++;
                }
                else
                {
                    break;
                }
            }

            if (shown == 0)
                return warnings[0].Substring(0, Math.Min(warnings[0].Length, MaxBalloonBodyChars - 3)) + "...";

            int remaining = warnings.Count - shown;
            if (remaining > 0)
                lines.Add("(+" + remaining + " more in log)");
            return string.Join(Environment.NewLine, lines);
        }

        static bool LooksLikeAccessDenied(string output)
        {
            if (string.IsNullOrEmpty(output)) return false;
            return output.IndexOf("access is denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   output.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   output.IndexOf("privilege", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   output.IndexOf("elevat", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
