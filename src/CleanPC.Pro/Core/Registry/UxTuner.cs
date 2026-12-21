using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CleanPC.Pro
{
    public enum UxValueKind
    {
        DWord,
        String,
        KeyPresence
    }

    public class UxTweak : ObservableObject
    {
        public string Id { get; set; }
        public string Category { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string RegistrySubKey { get; set; }
        public string ValueName { get; set; }
        public UxValueKind ValueKind { get; set; }
        public object AppliedValue { get; set; }
        public object DefaultValue { get; set; }
        public bool RequiresExplorerRestart { get; set; }
        public string RiskText { get; set; } = "Safe";

        public string TooltipTitle { get; set; }
        public string TooltipWhat { get; set; }
        public string TooltipImpact { get; set; }
        public string TooltipRecommendation { get; set; }
        public string TooltipPaths { get; set; }

        bool _isApplied;
        public bool IsApplied
        {
            get { return _isApplied; }
            set
            {
                if (Set(ref _isApplied, value))
                {
                    Raise("StateText");
                    Raise("ActionLabel");
                }
            }
        }

        public string StateText { get { return _isApplied ? "Applied" : "Default"; } }
        public string ActionLabel { get { return _isApplied ? "Restore Default" : "Apply"; } }
    }

    /// <summary>
    /// 18 curated, safe, reversible per-user (HKCU) Windows 10/11 Explorer and Privacy UX tweaks.
    /// Zero security-weakening, zero Defender disabling, zero memory hacks.
    /// </summary>
    public static class UxTuner
    {
        static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        const uint WM_SETTINGCHANGE = 0x001A;
        const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
            uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        public static List<UxTweak> LoadAll()
        {
            var list = BuildCatalog();
            RefreshAll(list);
            return list;
        }

        public static void RefreshAll(IEnumerable<UxTweak> tweaks)
        {
            if (tweaks == null) return;
            try
            {
                using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                {
                    foreach (var t in tweaks)
                        t.IsApplied = ReadIsApplied(hkcu, t);
                }
            }
            catch (Exception ex) { Log.Error("ux refresh", ex); }
        }

        public static bool Apply(UxTweak tweak, bool enable, out string err)
        {
            err = null;
            if (tweak == null)
            {
                err = "No tweak specified.";
                return false;
            }

            try
            {
                using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, BackupCenter.RegView))
                {
                    if (!ApplyToKey(hkcu, "HKEY_CURRENT_USER", tweak, enable, out err))
                        return false;
                    tweak.IsApplied = ReadIsApplied(hkcu, tweak);
                }
            }
            catch (Exception ex)
            {
                err = ex.Message;
                Log.Error("ux apply " + tweak.Id, ex);
                return false;
            }

            BroadcastSettingChange();
            return true;
        }

        public static bool RestoreDefault(UxTweak tweak, out string err)
        {
            return Apply(tweak, false, out err);
        }

        public static void RestoreAllDefaults(IEnumerable<UxTweak> tweaks, out int restored, out List<string> errors)
        {
            restored = 0;
            errors = new List<string>();
            if (tweaks == null) return;

            var targets = tweaks.Where(t => t != null && t.IsApplied).ToList();
            foreach (var t in targets)
            {
                string err;
                if (RestoreDefault(t, out err))
                    restored++;
                else
                    errors.Add(t.Name + ": " + (err ?? "failed"));
            }
        }

        public static bool ApplyToKey(RegistryKey root, string rootName, UxTweak tweak, bool enable, out string err)
        {
            err = null;
            if (root == null || tweak == null)
            {
                err = "Invalid registry root or tweak.";
                return false;
            }

            string canonicalRoot = (rootName ?? "HKEY_CURRENT_USER").Trim().TrimEnd('\\');
            string fullKeyPath = string.IsNullOrEmpty(tweak.RegistrySubKey)
                ? canonicalRoot
                : (canonicalRoot + "\\" + tweak.RegistrySubKey);

            BackupEntry backup;
            string backupErr;
            if (!BackupCenter.BackupRegValue(
                "Windows UX Tweaks",
                (enable ? "Apply: " : "Restore default: ") + tweak.Name,
                fullKeyPath,
                tweak.ValueName ?? "",
                out backup,
                out backupErr))
            {
                err = "Backup failed — tweak was not changed. " + (backupErr ?? "");
                return false;
            }

            try
            {
                switch (tweak.ValueKind)
                {
                    case UxValueKind.KeyPresence:
                        if (enable)
                        {
                            using (var k = root.CreateSubKey(tweak.RegistrySubKey, true))
                            {
                                if (k == null) { err = "Failed to create registry key."; return false; }
                                k.SetValue("", "", RegistryValueKind.String);
                            }
                        }
                        else
                        {
                            root.DeleteSubKeyTree(tweak.RegistrySubKey, false);
                        }
                        break;

                    case UxValueKind.DWord:
                        using (var k = root.CreateSubKey(tweak.RegistrySubKey, true))
                        {
                            if (k == null) { err = "Failed to open/create registry key."; return false; }
                            int val = Convert.ToInt32(enable ? tweak.AppliedValue : tweak.DefaultValue);
                            k.SetValue(tweak.ValueName, val, RegistryValueKind.DWord);
                        }
                        break;

                    case UxValueKind.String:
                        using (var k = root.CreateSubKey(tweak.RegistrySubKey, true))
                        {
                            if (k == null) { err = "Failed to open/create registry key."; return false; }
                            string val = Convert.ToString(enable ? tweak.AppliedValue : tweak.DefaultValue) ?? "";
                            k.SetValue(tweak.ValueName, val, RegistryValueKind.String);
                        }
                        break;
                }

                tweak.IsApplied = ReadIsApplied(root, tweak);
                Log.Write("UX TWEAK " + (enable ? "APPLIED " : "RESTORED ") + tweak.Id);
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                Log.Error("ux apply key " + fullKeyPath, ex);
                return false;
            }
        }

        public static bool ReadIsApplied(RegistryKey root, UxTweak tweak)
        {
            if (root == null || tweak == null) return false;
            try
            {
                using (var k = root.OpenSubKey(tweak.RegistrySubKey, false))
                {
                    if (tweak.ValueKind == UxValueKind.KeyPresence)
                        return k != null;

                    if (k == null) return false;
                    object val = k.GetValue(tweak.ValueName, null);
                    if (val == null) return false;

                    if (tweak.ValueKind == UxValueKind.DWord)
                        return Convert.ToInt32(val) == Convert.ToInt32(tweak.AppliedValue);

                    if (tweak.ValueKind == UxValueKind.String)
                        return string.Equals(Convert.ToString(val), Convert.ToString(tweak.AppliedValue), StringComparison.OrdinalIgnoreCase);

                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        static void BroadcastSettingChange()
        {
            try
            {
                UIntPtr res;
                SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, "ShellState", SMTO_ABORTIFHUNG, 500, out res);
                SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, "TraySettings", SMTO_ABORTIFHUNG, 500, out res);
            }
            catch { }
        }

        static UxTweak Make(
            string id, string category, string name, string desc,
            string subKey, string valueName, UxValueKind kind,
            object appliedVal, object defaultVal, string riskText,
            bool restartExplorer, string what, string impact, string rec)
        {
            string pathText = "HKCU\\" + subKey + (string.IsNullOrEmpty(valueName) ? "" : " [" + valueName + "]");
            if (kind == UxValueKind.KeyPresence)
                pathText += " (key presence)";
            else
                pathText += "  (applied=" + appliedVal + ", default=" + defaultVal + ")";
            if (restartExplorer)
                pathText += "\nNote: may require restarting File Explorer or signing out.";

            return new UxTweak
            {
                Id = id,
                Category = category,
                Name = name,
                Description = desc,
                RegistrySubKey = subKey,
                ValueName = valueName,
                ValueKind = kind,
                AppliedValue = appliedVal,
                DefaultValue = defaultVal,
                RequiresExplorerRestart = restartExplorer,
                RiskText = riskText,
                TooltipTitle = name,
                TooltipWhat = what,
                TooltipImpact = impact,
                TooltipRecommendation = rec,
                TooltipPaths = pathText
            };
        }

        static List<UxTweak> BuildCatalog()
        {
            const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

            return new List<UxTweak>
            {
                // Explorer
                Make("show-ext", "Explorer", "Show file extensions",
                    "Always display file extensions (.exe, .pdf, .zip) in File Explorer.",
                    Adv, "HideFileExt", UxValueKind.DWord, 0, 1, "Safe", false,
                    "Toggles Explorer's HideFileExt setting so extensions are visible on every filename.",
                    "Reversible at any time. Helps spot disguised executables like invoice.pdf.exe.",
                    "Recommended for clarity and security."),

                Make("show-hidden", "Explorer", "Show hidden files and folders",
                    "Display hidden items such as AppData and .git folders in File Explorer.",
                    Adv, "Hidden", UxValueKind.DWord, 1, 2, "Optional", false,
                    "Shows files/folders with the Hidden attribute (protected OS files stay hidden).",
                    "Makes user config and cache folders visible. Fully reversible.",
                    "Optional — useful for power users and developers."),

                Make("classic-ctx", "Explorer", "Classic Windows 11 context menu",
                    "Open the full right-click menu immediately without clicking 'Show more options'.",
                    @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", UxValueKind.KeyPresence, "", null, "Optional", true,
                    "Creates the standard per-user COM override key to show the classic right-click menu on Windows 11.",
                    "Restoring removes the key cleanly. Restart File Explorer or sign out to see the change.",
                    "Optional preference for faster desktop/Explorer workflows."),

                Make("launch-this-pc", "Explorer", "Open File Explorer to This PC",
                    "Start new File Explorer windows at This PC (drives) instead of Home/Quick access.",
                    Adv, "LaunchTo", UxValueKind.DWord, 1, 2, "Safe", false,
                    "Changes Explorer's startup folder from Home/Quick access to This PC.",
                    "Zero risk and immediately reversible.",
                    "Recommended if you prefer seeing your drives first."),

                Make("compact-view", "Explorer", "Compact Explorer view",
                    "Reduce vertical spacing between rows in File Explorer lists.",
                    Adv, "UseCompactMode", UxValueKind.DWord, 1, 0, "Safe", false,
                    "Enables Explorer's built-in compact spacing mode.",
                    "Shows more files per screen. Fully reversible.",
                    "Optional — great for laptops and dense folders."),

                Make("full-path-title", "Explorer", "Show full path in Explorer title bar",
                    "Display the complete folder path instead of just the current folder name.",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState", "FullPath", UxValueKind.DWord, 1, 0, "Safe", true,
                    "Turns on full-path display in File Explorer window captions.",
                    "Helps avoid working in the wrong duplicate folder. May require reopening Explorer windows.",
                    "Recommended for developers and multi-folder workflows."),

                // Privacy & Start
                Make("no-bing-search", "Privacy & Start", "Disable Start menu Bing web search",
                    "Keep Windows Start search local instead of showing Bing web suggestions.",
                    @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", UxValueKind.DWord, 1, 0, "Safe", true,
                    "Sets the per-user Explorer policy DisableSearchBoxSuggestions to stop Start search web queries.",
                    "Faster, cleaner local Start search. Restart Explorer or sign out to take effect.",
                    "Recommended if you never want web hits in Start search."),

                Make("no-lock-tips", "Privacy & Start", "Disable Lock Screen tips & fun facts",
                    "Hide promotional overlays and tips on the Windows Spotlight lock screen.",
                    Cdm, "RotatingLockScreenOverlayEnabled", UxValueKind.DWord, 0, 1, "Safe", false,
                    "Disables ContentDeliveryManager lock-screen overlay tips while keeping wallpapers intact.",
                    "Removes clutter from the lock screen with zero functional downside.",
                    "Recommended."),

                Make("no-soft-landing", "Privacy & Start", "Disable Spotlight / Windows tips",
                    "Stop Windows tips, tricks, and 'suggested app' pop-ups.",
                    Cdm, "SoftLandingEnabled", UxValueKind.DWord, 0, 1, "Safe", false,
                    "Disables SoftLanding tip notifications managed by ContentDeliveryManager.",
                    "Reduces promotional pop-ups. Does not affect security notifications.",
                    "Recommended."),

                Make("no-ad-id", "Privacy & Start", "Disable Advertising ID",
                    "Prevent apps from using your Windows advertising ID for personalized ads.",
                    @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", UxValueKind.DWord, 0, 1, "Safe", false,
                    "Turns off the per-user Windows Advertising ID setting found in Privacy & Security.",
                    "Stops cross-app ad tracking. Apps still work normally.",
                    "Recommended."),

                Make("no-tailored-exp", "Privacy & Start", "Disable Tailored Experiences",
                    "Prevent Microsoft from using diagnostic data for personalized tips and ads.",
                    @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", UxValueKind.DWord, 0, 1, "Safe", false,
                    "Matches Settings > Privacy & security > Diagnostics & feedback > Tailored experiences.",
                    "Stops personalized promotional prompts based on usage telemetry.",
                    "Recommended."),

                Make("no-start-recs", "Privacy & Start", "Disable Start menu recommendations",
                    "Hide recently opened files and tracked documents in Start & Jump Lists.",
                    Adv, "Start_TrackDocs", UxValueKind.DWord, 0, 1, "Optional", false,
                    "Turns off Start_TrackDocs to stop tracking/showing recent documents in Start recommendations.",
                    "Cleaner Start menu, though Jump Lists will stop listing recent files.",
                    "Optional — good for privacy on shared screens."),

                // Windowing & Taskbar
                Make("no-snap-flyout", "Windowing & Taskbar", "Disable Snap Assist suggestions",
                    "Stop the 'pick another window' grid when snapping a window to one side.",
                    Adv, "EnableSnapAssistFlyout", UxValueKind.DWord, 0, 1, "Optional", false,
                    "Turns off the Snap Assist layout hover flyout (snapping itself still works).",
                    "Avoids accidental snap popups when hovering over maximize buttons.",
                    "Optional personal preference."),

                Make("no-aero-shake", "Windowing & Taskbar", "Disable Aero Shake minimize",
                    "Prevent shaking a window title bar from minimizing every other open window.",
                    Adv, "DisallowShaking", UxValueKind.DWord, 1, 0, "Safe", false,
                    "Disables the title-bar shake gesture that minimizes background windows.",
                    "Prevents accidental minimizing when dragging windows rapidly.",
                    "Recommended if you move windows quickly across monitors."),

                Make("taskbar-end-task", "Windowing & Taskbar", "Enable End Task on taskbar right-click",
                    "Add 'End task' directly to taskbar app context menus on Windows 11.",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", UxValueKind.DWord, 1, 0, "Safe", false,
                    "Enables Windows 11's built-in taskbar right-click End Task option (same as System > For developers).",
                    "Quickly close frozen apps without opening Task Manager. Fully reversible.",
                    "Recommended on Windows 11."),

                Make("hide-task-view", "Windowing & Taskbar", "Hide Task View button on taskbar",
                    "Remove the Task View icon from the taskbar for extra breathing room (Win+Tab still works).",
                    Adv, "ShowTaskViewButton", UxValueKind.DWord, 0, 1, "Optional", false,
                    "Hides the Task View button without disabling virtual desktops or Win+Tab.",
                    "Frees taskbar space and is reversible in one click.",
                    "Optional visual preference."),

                // Input & Accessibility
                Make("no-sticky-prompt", "Input & Accessibility", "Disable Sticky Keys 5x-Shift prompt",
                    "Stop the popup dialog when tapping Shift five times rapidly.",
                    @"Control Panel\Accessibility\StickyKeys", "Flags", UxValueKind.String, "506", "510", "Optional", false,
                    "Sets StickyKeys Flags from 510 (hotkey enabled) to 506 (hotkey disabled).",
                    "Stops accidental popups in games/editors. Only change if you do not rely on the Sticky Keys shortcut.",
                    "Optional — leave Default if you use Sticky Keys."),

                Make("no-mouse-accel", "Input & Accessibility", "Disable Enhance Pointer Precision",
                    "Use linear 1:1 mouse movement without Windows pointer acceleration.",
                    @"Control Panel\Mouse", "MouseSpeed", UxValueKind.String, "0", "1", "Optional", true,
                    "Sets MouseSpeed to 0 (same as unchecking Enhance pointer precision in Mouse Properties).",
                    "Provides consistent pointer distance for gaming and design work. May require signing out to apply fully.",
                    "Optional — best for mouse users; touchpad users often prefer Default.")
            };
        }
    }
}
