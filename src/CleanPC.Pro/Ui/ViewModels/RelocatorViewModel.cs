using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace CleanPC.Pro.Ui
{
    /// <summary>Dev Cache &amp; Toolchain Relocator tab: safely moves dev caches/toolchains off the system drive.</summary>
    public class RelocatorViewModel : TabViewModel
    {
        ObservableCollection<ToolchainItem> _items = new ObservableCollection<ToolchainItem>();
        public ObservableCollection<ToolchainItem> Items { get { return _items; } private set { Set(ref _items, value); } }

        ObservableCollection<RelocationRecord> _records = new ObservableCollection<RelocationRecord>();
        public ObservableCollection<RelocationRecord> Records { get { return _records; } private set { Set(ref _records, value); } }

        ObservableCollection<DriveEntry> _targetDrives = new ObservableCollection<DriveEntry>();
        public ObservableCollection<DriveEntry> TargetDrives { get { return _targetDrives; } private set { Set(ref _targetDrives, value); } }

        DriveEntry _selectedDrive;
        public DriveEntry SelectedDrive
        {
            get { return _selectedDrive; }
            set { if (Set(ref _selectedDrive, value)) { Raise("DestinationPreview"); InvalidateCommands(); } }
        }

        string _baseFolder = "DevCaches";
        public string BaseFolder
        {
            get { return _baseFolder; }
            set { if (Set(ref _baseFolder, value ?? "")) { Raise("DestinationPreview"); InvalidateCommands(); } }
        }

        bool _copyExisting;
        public bool CopyExisting
        {
            get { return _copyExisting; }
            set { Set(ref _copyExisting, value); }
        }

        ToolchainItem _selectedItem;
        public ToolchainItem SelectedItem
        {
            get { return _selectedItem; }
            set
            {
                if (Set(ref _selectedItem, value))
                {
                    Raise("DestinationPreview");
                    InvalidateCommands();
                }
            }
        }

        RelocationRecord _selectedRecord;
        public RelocationRecord SelectedRecord
        {
            get { return _selectedRecord; }
            set { if (Set(ref _selectedRecord, value)) InvalidateCommands(); }
        }

        string _summary = "";
        public string Summary { get { return _summary; } private set { Set(ref _summary, value); } }

        public string DestinationPreview
        {
            get
            {
                if (_selectedDrive == null) return "No non-system fixed drive available.";
                string root = BuildDestRoot();
                if (_selectedItem == null) return root;
                try { return CacheRelocator.ResolveDestinationPath(_selectedItem, root); }
                catch { return root; }
            }
        }

        public RelayCommand ScanCommand { get; private set; }
        public RelayCommand RelocateCommand { get; private set; }
        public RelayCommand CleanOldCommand { get; private set; }
        public RelayCommand RevertCommand { get; private set; }
        public RelayCommand OpenActiveCommand { get; private set; }
        public RelayCommand OpenNewCommand { get; private set; }

        public RelocatorViewModel(MainViewModel main) : base(main)
        {
            RefreshTargetDrives();
            ReloadRecords();

            ScanCommand = new RelayCommand(() => { var t = ScanAsync(); }, () => IsIdle);
            RelocateCommand = new RelayCommand(p => { var t = RelocateAsync(p as ToolchainItem ?? SelectedItem); },
                p => IsIdle && SelectedDrive != null && CanRelocateItem(p as ToolchainItem ?? SelectedItem));
            CleanOldCommand = new RelayCommand(p => { var t = CleanOldAsync(p as ToolchainItem ?? SelectedItem); },
                p => IsIdle && CanCleanOldItem(p as ToolchainItem ?? SelectedItem));
            RevertCommand = new RelayCommand(p => { var t = RevertAsync(p as RelocationRecord ?? SelectedRecord); },
                p => IsIdle && (p as RelocationRecord ?? SelectedRecord) != null);
            OpenActiveCommand = new RelayCommand(p => OpenActive(p as ToolchainItem ?? SelectedItem),
                p => HasActivePath(p as ToolchainItem ?? SelectedItem));
            OpenNewCommand = new RelayCommand(p => OpenNew(p),
                p => HasNewPath(p));

            UpdateSummary();
            Status = "Press Scan toolchains to measure dev caches on " + AppInfo.SystemDrive + " and check active configs.";
        }

        static bool CanRelocateItem(ToolchainItem item) { return item != null && item.CanRelocate; }
        static bool CanCleanOldItem(ToolchainItem item) { return item != null && item.CanCleanOld && !item.RunningConflict; }
        static bool HasActivePath(ToolchainItem item) { return item != null && !string.IsNullOrWhiteSpace(item.ActivePath); }

        bool HasNewPath(object param)
        {
            var rec = param as RelocationRecord;
            if (rec != null) return !string.IsNullOrWhiteSpace(rec.NewPath);
            var item = param as ToolchainItem ?? SelectedItem;
            return item != null && !string.IsNullOrWhiteSpace(item.VerifiedDest);
        }

        static void InvalidateCommands()
        {
            CommandManager.InvalidateRequerySuggested();
        }

        string BuildDestRoot()
        {
            if (_selectedDrive == null) return "";
            string baseName = (_baseFolder ?? "").Trim().Trim('\\', '/');
            if (string.IsNullOrEmpty(baseName)) return _selectedDrive.Letter + "\\";
            return Path.Combine(_selectedDrive.Letter + "\\", baseName);
        }

        void RefreshTargetDrives()
        {
            string prevLetter = _selectedDrive == null ? null : _selectedDrive.Letter;
            var sys = AppInfo.SystemDrive;
            var drives = Drives.Fixed()
                .Where(d => !string.Equals(d.Letter, sys, StringComparison.OrdinalIgnoreCase))
                .ToList();
            TargetDrives = new ObservableCollection<DriveEntry>(drives);
            SelectedDrive = (prevLetter != null ? drives.FirstOrDefault(d => string.Equals(d.Letter, prevLetter, StringComparison.OrdinalIgnoreCase)) : null)
                            ?? drives.FirstOrDefault();
            Raise("DestinationPreview");
        }

        void ReloadRecords()
        {
            var list = CacheRelocator.LoadRecords();
            list.Reverse();
            Records = new ObservableCollection<RelocationRecord>(list);
        }

        void UpdateSummary()
        {
            long onSysBytes = Items.Where(i => i.IsOnSystemDrive && i.SizeBytes > 0).Sum(i => i.SizeBytes);
            int onSysCount = Items.Count(i => i.IsOnSystemDrive);
            int verifiedCount = Items.Count(i => !string.IsNullOrEmpty(i.VerifiedDest));
            int conflicts = Items.Count(i => i.RunningConflict);
            Summary = Items.Count == 0
                ? "No scan run yet."
                : Items.Count + " toolchains checked. On " + AppInfo.SystemDrive + ": " + onSysCount + " (" + Fmt.Size(onSysBytes) + ")." +
                  (verifiedCount > 0 ? " Verified relocated: " + verifiedCount + "." : "") +
                  (conflicts > 0 ? " Running conflicts: " + conflicts + "." : "") +
                  " Target drives available: " + TargetDrives.Count + ".";
        }

        static string DescribeActionCommand(ToolchainItem item, string destPath)
        {
            switch (item.Mechanism)
            {
                case ConfigMechanism.PnpmConfig:
                    return "pnpm config set " + item.ConfigKey + " \"" + destPath + "\"";
                case ConfigMechanism.NpmConfig:
                    return "npm config set " + item.ConfigKey + " \"" + destPath + "\"";
                case ConfigMechanism.GoEnv:
                    return "go env -w \"" + item.ConfigKey + "=" + destPath + "\"";
                default:
                    return "Set User env var " + item.EnvVarName + " = \"" + destPath + "\"";
            }
        }

        static string DescribeRevertCommand(ToolchainItem def, RelocationRecord rec)
        {
            bool unset = string.IsNullOrEmpty(rec.PreviousValue);
            string prev = unset ? "(unset / default)" : "\"" + rec.PreviousValue + "\"";
            if (def == null) return "Restore " + rec.ConfigKey + " -> " + prev;
            switch (def.Mechanism)
            {
                case ConfigMechanism.PnpmConfig:
                    return unset ? "pnpm config delete " + def.ConfigKey : "pnpm config set " + def.ConfigKey + " " + prev;
                case ConfigMechanism.NpmConfig:
                    return unset ? "npm config delete " + def.ConfigKey : "npm config set " + def.ConfigKey + " " + prev;
                case ConfigMechanism.GoEnv:
                    return unset ? "go env -u " + def.ConfigKey : "go env -w \"" + def.ConfigKey + "=" + rec.PreviousValue + "\"";
                default:
                    return unset ? "Delete User env var " + def.EnvVarName : "Set User env var " + def.EnvVarName + " = " + prev;
            }
        }

        public Task ScanAsync()
        {
            return RunAsync("Scanning dev toolchains and cache sizes...", async (ct, prog) =>
            {
                RefreshTargetDrives();
                string prevId = SelectedItem == null ? null : SelectedItem.Id;
                var list = await Task.Run(() => ToolchainCatalog.Detect(ct, prog), ct);
                Items = new ObservableCollection<ToolchainItem>(list);
                SelectedItem = (prevId != null ? list.FirstOrDefault(i => i.Id == prevId) : null) ?? list.FirstOrDefault();
                ReloadRecords();
                UpdateSummary();
                Status = "Found " + list.Count + " toolchain definitions (" + list.Count(i => i.IsOnSystemDrive && i.SizeBytes > 0) + " with data on " + AppInfo.SystemDrive + ").";
                InvalidateCommands();
            });
        }

        Task RelocateAsync(ToolchainItem item)
        {
            if (item == null) { Dialogs.Info("Relocator", "Select a toolchain row first."); return Task.FromResult(0); }
            if (SelectedDrive == null) { Dialogs.Info("Relocator", "No non-system fixed drive is available for relocation."); return Task.FromResult(0); }

            string destRoot = BuildDestRoot();
            string destPath;
            try { destPath = CacheRelocator.ResolveDestinationPath(item, destRoot); }
            catch (Exception e) { Dialogs.Info("Invalid destination", e.Message); return Task.FromResult(0); }

            string actionCmd = DescribeActionCommand(item, destPath);
            string modeText = CopyExisting
                ? "Copy existing files (" + item.SizeText + ") with reparse-safe copy and verify file count + byte total before applying config."
                : "Start fresh at the new location (existing files on " + AppInfo.SystemDrive + " remain untouched).";

            var lines = new List<string>
            {
                "Toolchain: " + item.Name + " (" + item.Id + ")",
                "Current path: " + item.ActivePath,
                "New path: " + destPath,
                "Config change: " + actionCmd,
                "Broadcast: WM_SETTINGCHANGE (\"Environment\")",
                "",
                "Mode: " + modeText,
                "Safety: The old copy on " + AppInfo.SystemDrive + " will NOT be deleted automatically."
            };
            if (!string.IsNullOrWhiteSpace(item.CrossVolumeNote))
            {
                lines.Add("");
                lines.Add("Important note:");
                lines.Add(item.CrossVolumeNote);
            }

            if (!Dialogs.Confirm("Relocate " + item.Name + "?", string.Join("\n", lines), "Relocate", "Cancel"))
                return Task.FromResult(0);

            bool copy = CopyExisting;
            return RunAsync("Relocating " + item.Name + "...", async (ct, prog) =>
            {
                var res = await Task.Run(() => CacheRelocator.Relocate(item, destRoot, copy, ct, prog), ct);
                ReloadRecords();
                RefreshTargetDrives();
                Main.RefreshDrives();
                if (res.Ok && res.Verified)
                {
                    item.ActivePath = res.NewPath;
                    item.IsOnSystemDrive = res.NewPath.StartsWith(AppInfo.SystemDrive + "\\", StringComparison.OrdinalIgnoreCase);
                    item.CanRelocate = false;
                }
                UpdateSummary();
                Status = res.Message;
                InvalidateCommands();
                if (!res.Ok) Dialogs.Info("Relocation result", res.Message);
            });
        }

        Task CleanOldAsync(ToolchainItem item)
        {
            if (item == null) { Dialogs.Info("Relocator", "Select a relocated toolchain row first."); return Task.FromResult(0); }
            var rec = CacheRelocator.LoadRecords().LastOrDefault(r =>
                string.Equals(r.ToolchainId, item.Id, StringComparison.OrdinalIgnoreCase) &&
                !r.OldCleaned &&
                string.Equals(r.NewPath, item.VerifiedDest, StringComparison.OrdinalIgnoreCase));
            if (rec == null)
            {
                Dialogs.Info("Clean old copy", "No verified, uncleaned relocation record was found for " + item.Name + ".");
                return Task.FromResult(0);
            }

            string msg = "Permanently delete the old copy of " + item.Name + "?\n\n" +
                         "Old folder to DELETE:\n  " + rec.OldPath + "\n\n" +
                         "Verified new location (kept):\n  " + rec.NewPath + "\n\n" +
                         "Make sure your terminals, editors, and builds work with the new location before confirming. This deletion is permanent.";
            if (!Dialogs.Confirm("Clean verified old copy?", msg, "Delete Old Copy", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Cleaning verified old copy of " + item.Name + "...", async (ct, prog) =>
            {
                long freed = 0;
                string err = "";
                bool ok = await Task.Run(() => CacheRelocator.CleanVerifiedOldCopy(item, out freed, out err), ct);
                ReloadRecords();
                Main.RefreshDrives();
                UpdateSummary();
                Status = ok
                    ? "Deleted old copy of " + item.Name + " (" + Fmt.Size(freed) + " freed)."
                    : "Cleanup incomplete: " + err + (freed > 0 ? " (" + Fmt.Size(freed) + " freed before skipping.)" : "");
                InvalidateCommands();
                if (!ok) Dialogs.Info("Clean old copy", Status);
            });
        }

        Task RevertAsync(RelocationRecord rec)
        {
            if (rec == null) { Dialogs.Info("Revert config", "Select a relocation record first."); return Task.FromResult(0); }
            var def = ToolchainCatalog.BuildDefinitions().FirstOrDefault(d => string.Equals(d.Id, rec.ToolchainId, StringComparison.OrdinalIgnoreCase));
            string cmdDesc = DescribeRevertCommand(def, rec);
            string msg = "Revert configuration for " + rec.ToolchainId + "?\n\n" +
                         "Command: " + cmdDesc + "\n" +
                         "Previous location: " + rec.OldPath + "\n" +
                         "Current relocated location (NOT deleted): " + rec.NewPath + "\n\n" +
                         "No files will be moved or deleted. WM_SETTINGCHANGE will be broadcast so new terminals pick up the change.";
            if (!Dialogs.Confirm("Revert relocation config?", msg, "Revert Config", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Reverting config for " + rec.ToolchainId + "...", async (ct, prog) =>
            {
                string err = "";
                bool ok = await Task.Run(() => CacheRelocator.Revert(rec, out err), ct);
                ReloadRecords();
                if (ok)
                {
                    var item = Items.FirstOrDefault(i => string.Equals(i.Id, rec.ToolchainId, StringComparison.OrdinalIgnoreCase));
                    if (item != null)
                    {
                        item.ActivePath = rec.OldPath;
                        item.VerifiedDest = "";
                        item.OldRecordedPath = "";
                        item.CanCleanOld = false;
                        item.IsOnSystemDrive = !string.IsNullOrEmpty(rec.OldPath) && rec.OldPath.StartsWith(AppInfo.SystemDrive + "\\", StringComparison.OrdinalIgnoreCase);
                        item.CanRelocate = item.IsOnSystemDrive && !item.RunningConflict;
                        item.Status = "Reverted to " + (string.IsNullOrEmpty(rec.PreviousValue) ? "default (" + rec.OldPath + ")" : rec.PreviousValue) + ".";
                    }
                    Status = "Reverted config for " + rec.ToolchainId + ".";
                }
                else
                {
                    Status = "Revert failed: " + err;
                    Dialogs.Info("Revert config", Status);
                }
                UpdateSummary();
                InvalidateCommands();
            });
        }

        static void OpenActive(ToolchainItem item)
        {
            if (item != null && !string.IsNullOrWhiteSpace(item.ActivePath)) Dialogs.Reveal(item.ActivePath);
        }

        void OpenNew(object param)
        {
            var rec = param as RelocationRecord;
            if (rec != null && !string.IsNullOrWhiteSpace(rec.NewPath))
            {
                Dialogs.Reveal(rec.NewPath);
                return;
            }
            var item = param as ToolchainItem ?? SelectedItem;
            if (item != null && !string.IsNullOrWhiteSpace(item.VerifiedDest)) Dialogs.Reveal(item.VerifiedDest);
        }
    }
}
