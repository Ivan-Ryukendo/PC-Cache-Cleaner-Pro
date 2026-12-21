using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace CleanPC.Pro.Ui
{
    /// <summary>System Storage, Old Driver Store Pruner, and Empty Folders &amp; Dead Shortcuts view model.</summary>
    public class SystemStorageViewModel : TabViewModel
    {
        const int MaxOutputChars = 32000;

        public bool IsNotAdmin { get { return !AppInfo.IsAdmin; } }
        public string NonAdminMessage
        {
            get
            {
                return "Running as standard user — changing hibernation, resizing/pruning shadow copies, CompactOS, .vhdx compaction, SSD Retrim, and removing driver packages require Administrator privileges.";
            }
        }

        // Shared drive selector list
        ObservableCollection<DriveEntry> _storageDrives = new ObservableCollection<DriveEntry>();
        public ObservableCollection<DriveEntry> StorageDrives
        {
            get { return _storageDrives; }
            private set { Set(ref _storageDrives, value); }
        }

        // -------- Sub-tab 1: Windows Storage & Overhead --------
        string _hiberStatus = "Click Refresh Overview to inspect hibernation state.";
        public string HibernationStatus { get { return _hiberStatus; } private set { Set(ref _hiberStatus, value); } }
        string _hiberModeText = "—";
        public string HibernationModeText { get { return _hiberModeText; } private set { Set(ref _hiberModeText, value); } }
        string _hiberSizeText = "—";
        public string HibernationSizeText { get { return _hiberSizeText; } private set { Set(ref _hiberSizeText, value); } }
        string _fastStartupText = "—";
        public string FastStartupText { get { return _fastStartupText; } private set { Set(ref _fastStartupText, value); } }

        DriveEntry _selectedShadowDrive;
        public DriveEntry SelectedShadowDrive
        {
            get { return _selectedShadowDrive; }
            set { Set(ref _selectedShadowDrive, value); }
        }
        string _shadowStatus = "Click Refresh Overview to query VSS shadow copy usage.";
        public string ShadowStatus { get { return _shadowStatus; } private set { Set(ref _shadowStatus, value); } }
        string _shadowUsedText = "—";
        public string ShadowUsedText { get { return _shadowUsedText; } private set { Set(ref _shadowUsedText, value); } }
        string _shadowAllocatedText = "—";
        public string ShadowAllocatedText { get { return _shadowAllocatedText; } private set { Set(ref _shadowAllocatedText, value); } }
        string _shadowMaxText = "—";
        public string ShadowMaxText { get { return _shadowMaxText; } private set { Set(ref _shadowMaxText, value); } }
        string _shadowCountText = "0";
        public string ShadowCountText { get { return _shadowCountText; } private set { Set(ref _shadowCountText, value); } }
        string _shadowMaxGbText = "10";
        public string ShadowMaxGbText { get { return _shadowMaxGbText; } set { Set(ref _shadowMaxGbText, value ?? ""); } }
        ObservableCollection<ShadowCopyEntry> _shadows = new ObservableCollection<ShadowCopyEntry>();
        public ObservableCollection<ShadowCopyEntry> Shadows
        {
            get { return _shadows; }
            private set { if (Set(ref _shadows, value)) Raise("CanPruneShadows"); }
        }
        public bool CanPruneShadows { get { return _shadows != null && _shadows.Count >= 2; } }

        string _compactOsStatus = "Click Refresh Overview to query CompactOS state.";
        public string CompactOsStatus { get { return _compactOsStatus; } private set { Set(ref _compactOsStatus, value); } }
        bool _compactOsIsCompact;
        public bool CompactOsIsCompact
        {
            get { return _compactOsIsCompact; }
            private set { if (Set(ref _compactOsIsCompact, value)) Raise("CompactOsActionLabel"); }
        }
        public string CompactOsActionLabel { get { return _compactOsIsCompact ? "Disable CompactOS" : "Enable CompactOS"; } }
        string _lzxFolderPath = "";
        public string LzxFolderPath { get { return _lzxFolderPath; } set { Set(ref _lzxFolderPath, value ?? ""); } }

        ObservableCollection<VhdxEntry> _virtualDisks = new ObservableCollection<VhdxEntry>();
        public ObservableCollection<VhdxEntry> VirtualDisks
        {
            get { return _virtualDisks; }
            private set { if (Set(ref _virtualDisks, value)) Raise("HasVirtualDisks"); }
        }
        public bool HasVirtualDisks { get { return _virtualDisks != null && _virtualDisks.Count > 0; } }
        VhdxEntry _selectedVhdx;
        public VhdxEntry SelectedVhdx { get { return _selectedVhdx; } set { Set(ref _selectedVhdx, value); } }
        string _vhdxStatus = "Click 'Find Virtual Disks' to locate WSL2, Docker, WSA, and Hyper-V .vhdx files.";
        public string VhdxStatus { get { return _vhdxStatus; } private set { Set(ref _vhdxStatus, value); } }

        DriveEntry _selectedTrimDrive;
        public DriveEntry SelectedTrimDrive { get { return _selectedTrimDrive; } set { Set(ref _selectedTrimDrive, value); } }
        string _trimStatus = "Click Refresh Overview to query NTFS TRIM status.";
        public string TrimStatus { get { return _trimStatus; } private set { Set(ref _trimStatus, value); } }

        string _outputLog = "Tool output will appear here.";
        public string OutputLog { get { return _outputLog; } private set { Set(ref _outputLog, value); } }

        // -------- Sub-tab 2: Old Driver Store Pruner --------
        ObservableCollection<DriverPackageInfo> _drivers = new ObservableCollection<DriverPackageInfo>();
        public ObservableCollection<DriverPackageInfo> Drivers
        {
            get { return _drivers; }
            private set
            {
                if (Set(ref _drivers, value))
                {
                    Raise("HasDrivers");
                    Raise("DriversTabHeader");
                    UpdateDriverSelectionSummary();
                }
            }
        }
        public bool HasDrivers { get { return _drivers != null && _drivers.Count > 0; } }
        public string DriversTabHeader { get { return "Old Driver Store Pruner (" + (_drivers != null ? _drivers.Count : 0) + ")"; } }
        string _driverSummary = "Click Scan Driver Store to enumerate third-party OEM driver packages via pnputil.";
        public string DriverSummary { get { return _driverSummary; } private set { Set(ref _driverSummary, value); } }
        string _driverSelectionSummary = "0 selected";
        public string DriverSelectionSummary { get { return _driverSelectionSummary; } private set { Set(ref _driverSelectionSummary, value); } }

        // -------- Sub-tab 3: Empty Folders & Dead Shortcuts --------
        ObservableCollection<EmptyOrShortcutItem> _emptyItems = new ObservableCollection<EmptyOrShortcutItem>();
        public ObservableCollection<EmptyOrShortcutItem> EmptyItems
        {
            get { return _emptyItems; }
            private set
            {
                if (Set(ref _emptyItems, value))
                {
                    Raise("HasEmptyItems");
                    Raise("EmptyTabHeader");
                    UpdateEmptySelectionSummary();
                }
            }
        }
        public bool HasEmptyItems { get { return _emptyItems != null && _emptyItems.Count > 0; } }
        public string EmptyTabHeader { get { return "Empty Folders & Dead Shortcuts (" + (_emptyItems != null ? _emptyItems.Count : 0) + ")"; } }
        string _emptySummary = "Pick a folder or drive to find empty folders, or click Scan Broken Shortcuts.";
        public string EmptySummary { get { return _emptySummary; } private set { Set(ref _emptySummary, value); } }
        string _emptySelectionSummary = "0 selected";
        public string EmptySelectionSummary { get { return _emptySelectionSummary; } private set { Set(ref _emptySelectionSummary, value); } }
        string _emptyRootPath = "";
        public string EmptyRootPath { get { return _emptyRootPath; } set { Set(ref _emptyRootPath, value ?? ""); } }
        DriveEntry _selectedEmptyDrive;
        public DriveEntry SelectedEmptyDrive { get { return _selectedEmptyDrive; } set { Set(ref _selectedEmptyDrive, value); } }

        // Commands
        public RelayCommand RefreshOverviewCommand { get; private set; }
        public RelayCommand SetHibernationOffCommand { get; private set; }
        public RelayCommand SetHibernationReducedCommand { get; private set; }
        public RelayCommand SetHibernationFullCommand { get; private set; }
        public RelayCommand RefreshShadowCommand { get; private set; }
        public RelayCommand ApplyShadowCapCommand { get; private set; }
        public RelayCommand PruneOldShadowsCommand { get; private set; }
        public RelayCommand ToggleCompactOsCommand { get; private set; }
        public RelayCommand PickLzxFolderCommand { get; private set; }
        public RelayCommand CompressFolderLzxCommand { get; private set; }
        public RelayCommand FindVhdxCommand { get; private set; }
        public RelayCommand CompactVhdxCommand { get; private set; }
        public RelayCommand RevealVhdxCommand { get; private set; }
        public RelayCommand RunRetrimCommand { get; private set; }
        public RelayCommand ClearLogCommand { get; private set; }
        public RelayCommand CopyLogCommand { get; private set; }

        public RelayCommand ScanDriversCommand { get; private set; }
        public RelayCommand SelectInactiveDuplicatesCommand { get; private set; }
        public RelayCommand ClearDriverSelectionCommand { get; private set; }
        public RelayCommand RemoveSelectedDriversCommand { get; private set; }

        public RelayCommand PickEmptyFolderCommand { get; private set; }
        public RelayCommand ScanEmptyFolderCommand { get; private set; }
        public RelayCommand ScanEmptyDriveCommand { get; private set; }
        public RelayCommand ScanBrokenShortcutsCommand { get; private set; }
        public RelayCommand SelectAllEmptyCommand { get; private set; }
        public RelayCommand ClearEmptySelectionCommand { get; private set; }
        public RelayCommand RecycleEmptySelectedCommand { get; private set; }

        public SystemStorageViewModel(MainViewModel main) : base(main)
        {
            ReloadDrives();

            RefreshOverviewCommand = new RelayCommand(() => { var t = RefreshOverviewAsync(); }, () => IsIdle);
            SetHibernationOffCommand = new RelayCommand(() => { var t = ChangeHibernationAsync("off"); }, () => IsIdle);
            SetHibernationReducedCommand = new RelayCommand(() => { var t = ChangeHibernationAsync("reduced"); }, () => IsIdle);
            SetHibernationFullCommand = new RelayCommand(() => { var t = ChangeHibernationAsync("full"); }, () => IsIdle);
            RefreshShadowCommand = new RelayCommand(() => { var t = RefreshShadowAsync(); }, () => IsIdle && SelectedShadowDrive != null);
            ApplyShadowCapCommand = new RelayCommand(() => { var t = ApplyShadowCapAsync(); }, () => IsIdle && SelectedShadowDrive != null);
            PruneOldShadowsCommand = new RelayCommand(() => { var t = PruneOldShadowsAsync(); }, () => IsIdle && SelectedShadowDrive != null && CanPruneShadows);
            ToggleCompactOsCommand = new RelayCommand(() => { var t = ToggleCompactOsAsync(); }, () => IsIdle);
            PickLzxFolderCommand = new RelayCommand(PickLzxFolder, () => IsIdle);
            CompressFolderLzxCommand = new RelayCommand(() => { var t = CompressFolderLzxAsync(); }, () => IsIdle && !string.IsNullOrWhiteSpace(LzxFolderPath));
            FindVhdxCommand = new RelayCommand(() => { var t = FindVhdxAsync(); }, () => IsIdle);
            CompactVhdxCommand = new RelayCommand(() => { var t = CompactVhdxAsync(); }, () => IsIdle && SelectedVhdx != null);
            RevealVhdxCommand = new RelayCommand(() => { if (SelectedVhdx != null) Dialogs.Reveal(SelectedVhdx.Path); }, () => SelectedVhdx != null);
            RunRetrimCommand = new RelayCommand(() => { var t = RunRetrimAsync(); }, () => IsIdle && SelectedTrimDrive != null);
            ClearLogCommand = new RelayCommand(() => OutputLog = "");
            CopyLogCommand = new RelayCommand(() =>
            {
                try { Clipboard.SetText(OutputLog ?? ""); Status = "Copied output log to clipboard."; }
                catch (Exception e) { Status = "Copy failed: " + e.Message; }
            });

            ScanDriversCommand = new RelayCommand(() => { var t = ScanDriversAsync(); }, () => IsIdle);
            SelectInactiveDuplicatesCommand = new RelayCommand(SelectInactiveDuplicates, () => IsIdle && Drivers.Count > 0);
            ClearDriverSelectionCommand = new RelayCommand(() =>
            {
                foreach (var d in Drivers) d.IsChecked = false;
                UpdateDriverSelectionSummary();
            }, () => IsIdle && Drivers.Count > 0);
            RemoveSelectedDriversCommand = new RelayCommand(() => { var t = RemoveSelectedDriversAsync(); }, () => IsIdle && Drivers.Any(d => d.IsChecked && d.CanDelete && !d.IsInUse && !d.IsLatestInGroup));

            PickEmptyFolderCommand = new RelayCommand(PickEmptyFolder, () => IsIdle);
            ScanEmptyFolderCommand = new RelayCommand(() => { var t = ScanEmptyPathAsync(EmptyRootPath); }, () => IsIdle && !string.IsNullOrWhiteSpace(EmptyRootPath));
            ScanEmptyDriveCommand = new RelayCommand(() => { var t = ScanEmptyPathAsync(SelectedEmptyDrive != null ? SelectedEmptyDrive.Letter + "\\" : ""); }, () => IsIdle && SelectedEmptyDrive != null);
            ScanBrokenShortcutsCommand = new RelayCommand(() => { var t = ScanBrokenShortcutsAsync(); }, () => IsIdle);
            SelectAllEmptyCommand = new RelayCommand(() =>
            {
                foreach (var item in EmptyItems) item.IsChecked = true;
                UpdateEmptySelectionSummary();
            }, () => IsIdle && EmptyItems.Count > 0);
            ClearEmptySelectionCommand = new RelayCommand(() =>
            {
                foreach (var item in EmptyItems) item.IsChecked = false;
                UpdateEmptySelectionSummary();
            }, () => IsIdle && EmptyItems.Count > 0);
            RecycleEmptySelectedCommand = new RelayCommand(() => { var t = RecycleEmptySelectedAsync(); }, () => IsIdle && EmptyItems.Any(i => i.IsChecked));
        }

        public void ReloadDrives()
        {
            string prevShadow = _selectedShadowDrive != null ? _selectedShadowDrive.Letter : AppInfo.SystemDrive;
            string prevTrim = _selectedTrimDrive != null ? _selectedTrimDrive.Letter : AppInfo.SystemDrive;
            string prevEmpty = _selectedEmptyDrive != null ? _selectedEmptyDrive.Letter : AppInfo.SystemDrive;

            var list = CleanPC.Pro.Drives.Fixed();
            StorageDrives = new ObservableCollection<DriveEntry>(list);
            SelectedShadowDrive = list.FirstOrDefault(d => string.Equals(d.Letter, prevShadow, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
            SelectedTrimDrive = list.FirstOrDefault(d => string.Equals(d.Letter, prevTrim, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
            SelectedEmptyDrive = list.FirstOrDefault(d => string.Equals(d.Letter, prevEmpty, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
        }

        public Task RefreshOverviewAsync()
        {
            ReloadDrives();
            string shadowDrive = SelectedShadowDrive != null ? SelectedShadowDrive.Letter : AppInfo.SystemDrive;
            return RunAsync("Refreshing Windows storage overview...", async (ct, prog) =>
            {
                prog.Report("Checking hibernation, shadow copies, CompactOS, and TRIM...");
                var hiber = await Task.Run(() => SystemStorageManager.GetHibernationInfo(), ct);
                var shadow = await Task.Run(() => SystemStorageManager.GetShadowInfo(shadowDrive), ct);
                var compact = await Task.Run(() => SystemStorageManager.GetCompactOsInfo(), ct);
                var trim = await Task.Run(() => SystemStorageManager.GetTrimStatus(), ct);

                ApplyHibernation(hiber);
                ApplyShadow(shadow);
                ApplyCompactOs(compact);
                TrimStatus = trim.StatusText;
                Status = "Storage overview updated.";
            });
        }

        void ApplyHibernation(HibernationInfo h)
        {
            HibernationModeText = h.HiberFileType;
            HibernationSizeText = h.HiberfilText;
            FastStartupText = h.FastStartupEnabled ? "Enabled" : "Disabled";
            HibernationStatus = h.StatusText;
        }

        void ApplyShadow(ShadowStorageInfo s)
        {
            ShadowUsedText = s.UsedText;
            ShadowAllocatedText = s.AllocatedText;
            ShadowMaxText = s.MaxText;
            ShadowCountText = (s.Shadows != null ? s.Shadows.Count : 0).ToString();
            Shadows = new ObservableCollection<ShadowCopyEntry>(s.Shadows ?? new List<ShadowCopyEntry>());
            ShadowStatus = s.StatusText;
        }

        void ApplyCompactOs(CompactOsInfo c)
        {
            CompactOsIsCompact = c.IsCompact;
            CompactOsStatus = c.StatusText;
        }

        Task ChangeHibernationAsync(string mode)
        {
            string title = "Set Hibernation Mode: " + mode.ToUpperInvariant();
            string msg;
            if (mode == "off")
                msg = "Disable hibernation and delete hiberfil.sys?\n\nThis frees disk space equal to ~40-75% of RAM, but disables both Hibernate and Windows Fast Startup.";
            else if (mode == "reduced")
                msg = "Set hibernation to Reduced mode?\n\nKeeps Windows Fast Startup working while shrinking hiberfil.sys to ~20% of RAM (full Hibernate is disabled).";
            else
                msg = "Set hibernation to Full mode?\n\nEnables both full Hibernate and Fast Startup, increasing hiberfil.sys size on " + AppInfo.SystemDrive + ".";

            if (!Dialogs.Confirm(title, msg, "Apply", "Cancel")) return Task.FromResult(0);

            return RunAsync("Updating hibernation mode (" + mode + ")...", async (ct, prog) =>
            {
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.SetHibernationMode(mode, out output), ct);
                AppendOutput("powercfg /h " + mode, output);
                var fresh = await Task.Run(() => SystemStorageManager.GetHibernationInfo(), ct);
                ApplyHibernation(fresh);
                if (Main != null) Main.RefreshDrives();
                Status = ok ? "Hibernation mode set to " + fresh.HiberFileType + "." : "Hibernation change failed (see output console).";
                if (!ok) Dialogs.Info("Hibernation change failed", output);
            });
        }

        Task RefreshShadowAsync()
        {
            string drive = SelectedShadowDrive != null ? SelectedShadowDrive.Letter : AppInfo.SystemDrive;
            return RunAsync("Querying shadow copies on " + drive + "...", async (ct, prog) =>
            {
                var info = await Task.Run(() => SystemStorageManager.GetShadowInfo(drive), ct);
                ApplyShadow(info);
                Status = info.StatusText;
            });
        }

        Task ApplyShadowCapAsync()
        {
            string drive = SelectedShadowDrive != null ? SelectedShadowDrive.Letter : AppInfo.SystemDrive;
            int gb;
            if (!int.TryParse((ShadowMaxGbText ?? "").Trim(), out gb) || gb < 2)
            {
                Dialogs.Info("Invalid limit", "Please enter a whole number of GB of at least 2 GB (minimum safe System Restore cap).");
                return Task.FromResult(0);
            }

            if (!Dialogs.Confirm("Resize Shadow Copy Limit",
                "Set maximum shadow copy storage on " + drive + " to " + gb + " GB?\n\nCommand: vssadmin resize shadowstorage /for=" + drive + " /on=" + drive + " /maxsize=" + gb + "GB\n\nNote: reducing the cap below current usage causes Windows to drop the oldest restore points.",
                "Resize Limit", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Resizing shadow copy limit on " + drive + "...", async (ct, prog) =>
            {
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.ResizeShadowMax(drive, gb, out output), ct);
                AppendOutput("vssadmin resize " + drive + " (" + gb + " GB)", output);
                var info = await Task.Run(() => SystemStorageManager.GetShadowInfo(drive), ct);
                ApplyShadow(info);
                if (Main != null) Main.RefreshDrives();
                Status = ok ? "Shadow copy limit updated to " + gb + " GB." : "Resize failed (see output console).";
                if (!ok) Dialogs.Info("Resize failed", output);
            });
        }

        Task PruneOldShadowsAsync()
        {
            string drive = SelectedShadowDrive != null ? SelectedShadowDrive.Letter : AppInfo.SystemDrive;
            int count = Shadows.Count;
            if (count < 2)
            {
                Dialogs.Info("Nothing to prune", "At least 2 shadow copies are required. The newest shadow copy is always kept.");
                return Task.FromResult(0);
            }

            if (!Dialogs.Confirm("Prune Older Shadow Copies",
                "Delete the " + (count - 1) + " older shadow copy(s) on " + drive + "?\n\nThe newest restore point / shadow copy is ALWAYS protected and kept.",
                "Prune Older", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Pruning older shadow copies on " + drive + "...", async (ct, prog) =>
            {
                int deleted = 0;
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.DeleteOldestShadowsKeepLatest(drive, out deleted, out output), ct);
                AppendOutput("vssadmin prune shadows " + drive, output);
                var info = await Task.Run(() => SystemStorageManager.GetShadowInfo(drive), ct);
                ApplyShadow(info);
                if (Main != null) Main.RefreshDrives();
                Status = ok ? "Deleted " + deleted + " older shadow copy(s); latest kept." : "Prune did not delete any shadow copies.";
                if (!ok) Dialogs.Info("Shadow copy prune", output);
            });
        }

        Task ToggleCompactOsAsync()
        {
            bool enable = !CompactOsIsCompact;
            string msg = enable
                ? "Enable CompactOS (compact.exe /CompactOS:always)?\n\nCompresses Windows OS binaries in place using NTFS system compression. Typically saves 1.5–4 GB with minimal overhead on modern CPUs/SSDs. This can take several minutes."
                : "Disable CompactOS (compact.exe /CompactOS:never)?\n\nDecompresses Windows OS binaries back to normal uncompressed form. Requires extra free space on " + AppInfo.SystemDrive + " and can take several minutes.";

            if (!Dialogs.Confirm(enable ? "Enable CompactOS" : "Disable CompactOS", msg, enable ? "Enable" : "Disable", "Cancel"))
                return Task.FromResult(0);

            return RunAsync((enable ? "Enabling" : "Disabling") + " CompactOS...", async (ct, prog) =>
            {
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.SetCompactOs(enable, out output), ct);
                AppendOutput("compact /CompactOS:" + (enable ? "always" : "never"), output);
                var fresh = await Task.Run(() => SystemStorageManager.GetCompactOsInfo(), ct);
                ApplyCompactOs(fresh);
                if (Main != null) Main.RefreshDrives();
                Status = ok ? fresh.StatusText : "CompactOS operation failed (see output console).";
                if (!ok) Dialogs.Info("CompactOS failed", output);
            });
        }

        void PickLzxFolder()
        {
            string path = Dialogs.PickFolder("Choose a folder to compress with NTFS LZX (never pick Windows/System32/WinSxS or a drive root)");
            if (!string.IsNullOrWhiteSpace(path)) LzxFolderPath = path;
        }

        Task CompressFolderLzxAsync()
        {
            string folder = (LzxFolderPath ?? "").Trim();
            if (folder.Length == 0) return Task.FromResult(0);

            if (!Dialogs.Confirm("Compress Folder with LZX",
                "Run NTFS LZX transparent compression on:\n\n" + folder + "\n\nCommand: compact.exe /c /s:\"" + folder + "\" /exe:lzx\n\nFiles stay readable/writable in place with no archive needed. Protected OS folders and excluded paths are refused.",
                "Compress", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Compressing folder with LZX...", async (ct, prog) =>
            {
                long before = 0, after = 0;
                string err = "";
                bool ok = await Task.Run(() => SystemStorageManager.CompressFolderLzx(folder, ct, prog, out before, out after, out err), ct);
                long saved = Math.Max(0, before - after);
                string summary = ok
                    ? "LZX compressed " + folder + "\nBefore: " + Fmt.Size(before) + "  ->  After: " + Fmt.Size(after) + "  (Saved: " + Fmt.Size(saved) + ")"
                    : "LZX compression stopped/failed: " + err;
                AppendOutput("compact /exe:lzx", summary);
                if (Main != null) Main.RefreshDrives();
                Status = ok ? "LZX saved " + Fmt.Size(saved) + "." : "LZX failed: " + err;
                if (!ok) Dialogs.Info("LZX compression failed", err);
            });
        }

        Task FindVhdxAsync()
        {
            var drives = StorageDrives.Select(d => d.Letter).ToList();
            return RunAsync("Searching common locations for .vhdx virtual disks...", async (ct, prog) =>
            {
                var found = await Task.Run(() => SystemStorageManager.FindVirtualDisks(drives), ct);
                VirtualDisks = new ObservableCollection<VhdxEntry>(found);
                SelectedVhdx = found.FirstOrDefault();
                long total = found.Sum(v => v.SizeBytes);
                VhdxStatus = found.Count == 0
                    ? "No .vhdx files found in common WSL2/Docker/WSA/Hyper-V locations."
                    : found.Count + " virtual disk(s) found (" + Fmt.Size(total) + " total).";
                Status = VhdxStatus;
            });
        }

        Task CompactVhdxAsync()
        {
            var item = SelectedVhdx;
            if (item == null) return Task.FromResult(0);

            string prep = item.Kind == "WSL2" || item.Kind == "Docker"
                ? "Make sure Docker Desktop is quit and run 'wsl --shutdown' first!"
                : "Make sure the owning virtual machine / subsystem is shut down first!";

            if (!Dialogs.Confirm("Compact Virtual Disk (.vhdx)",
                prep + "\n\nTarget:\n" + item.Path + " (" + item.SizeText + ")\n\ndiskpart will attach the VHDX read-only, run 'compact vdisk', detach, and delete its temporary script.",
                "Compact VHDX", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Compacting " + item.Name + " via diskpart...", async (ct, prog) =>
            {
                long before = 0, after = 0;
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.CompactVhdx(item.Path, out before, out after, out output), ct);
                long saved = Math.Max(0, before - after);
                string summary = "Before: " + Fmt.Size(before) + " -> After: " + Fmt.Size(after) + " (Saved: " + Fmt.Size(saved) + ")\r\n" + output;
                AppendOutput("diskpart compact " + item.Name, summary);
                var fresh = await Task.Run(() => SystemStorageManager.FindVirtualDisks(StorageDrives.Select(d => d.Letter).ToList()), ct);
                VirtualDisks = new ObservableCollection<VhdxEntry>(fresh);
                SelectedVhdx = fresh.FirstOrDefault(v => string.Equals(v.Path, item.Path, StringComparison.OrdinalIgnoreCase)) ?? fresh.FirstOrDefault();
                if (Main != null) Main.RefreshDrives();
                Status = ok ? "Compacted " + item.Name + " — saved " + Fmt.Size(saved) + "." : "Compaction failed (see output console).";
                if (!ok) Dialogs.Info("VHDX compaction failed", summary);
            });
        }

        Task RunRetrimAsync()
        {
            string drive = SelectedTrimDrive != null ? SelectedTrimDrive.Letter : AppInfo.SystemDrive;
            if (!Dialogs.Confirm("Run SSD Retrim",
                "Run TRIM optimization (defrag.exe " + drive + " /L) on " + drive + "?\n\nRotational HDDs are automatically detected and refused.",
                "Run Retrim", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Running SSD Retrim on " + drive + "...", async (ct, prog) =>
            {
                string output = "";
                bool ok = await Task.Run(() => SystemStorageManager.RunSsdRetrim(drive, out output), ct);
                AppendOutput("defrag " + drive + " /L", output);
                Status = ok ? "SSD Retrim completed on " + drive + "." : "SSD Retrim refused/failed (see output console).";
                if (!ok) Dialogs.Info("SSD Retrim", output);
            });
        }

        // -------- Sub-tab 2: Old Driver Store Pruner --------

        public Task ScanDriversAsync()
        {
            return RunAsync("Scanning Windows Driver Store (pnputil)...", async (ct, prog) =>
            {
                var found = await Task.Run(() => DriverStoreManager.ScanAll(ct), ct);
                foreach (var old in _drivers)
                {
                    var npc = old as INotifyPropertyChanged;
                    if (npc != null) npc.PropertyChanged -= OnDriverRowChanged;
                }
                foreach (var d in found)
                {
                    var npc = d as INotifyPropertyChanged;
                    if (npc != null) npc.PropertyChanged += OnDriverRowChanged;
                }
                Drivers = new ObservableCollection<DriverPackageInfo>(found);
                int removable = found.Count(d => d.CanDelete && !d.IsInUse && !d.IsLatestInGroup);
                long removableBytes = found.Where(d => d.CanDelete && !d.IsInUse && !d.IsLatestInGroup).Sum(d => d.SizeBytes);
                DriverSummary = found.Count + " OEM driver package(s) scanned — " + removable +
                    " inactive duplicate(s) eligible (" + Fmt.Size(removableBytes) + "). Active and latest versions are locked.";
                Status = DriverSummary;
            });
        }

        void OnDriverRowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsChecked")
                UpdateDriverSelectionSummary();
        }

        void UpdateDriverSelectionSummary()
        {
            var sel = _drivers.Where(d => d.IsChecked && d.CanDelete && !d.IsInUse && !d.IsLatestInGroup).ToList();
            long bytes = sel.Sum(d => d.SizeBytes);
            DriverSelectionSummary = sel.Count + " selected (" + Fmt.Size(bytes) + ")";
        }

        void SelectInactiveDuplicates()
        {
            foreach (var d in Drivers)
            {
                d.IsChecked = d.CanDelete && !d.IsInUse && !d.IsLatestInGroup;
            }
            UpdateDriverSelectionSummary();
        }

        Task RemoveSelectedDriversAsync()
        {
            var selected = Drivers.Where(d => d.IsChecked && d.CanDelete && !d.IsInUse && !d.IsLatestInGroup).ToList();
            if (selected.Count == 0) return Task.FromResult(0);

            long est = selected.Sum(d => d.SizeBytes);
            if (!Dialogs.Confirm("Remove Selected Driver Packages",
                "Remove " + selected.Count + " inactive old driver package(s) (~" + Fmt.Size(est) + ") via pnputil?\n\nActive and latest packages per driver group remain protected.",
                "Remove Selected", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Removing " + selected.Count + " driver package(s)...", async (ct, prog) =>
            {
                int deleted = 0;
                long freed = 0;
                var errors = new List<string>();
                await Task.Run(() => DriverStoreManager.DeleteSelected(selected, out deleted, out freed, out errors), ct);

                var sb = new StringBuilder();
                sb.AppendLine("Deleted: " + deleted + " package(s), Freed: " + Fmt.Size(freed));
                foreach (var e in errors) sb.AppendLine("Error: " + e);
                AppendOutput("pnputil driver cleanup", sb.ToString().Trim());

                if (Main != null) Main.RefreshDrives();
                await ScanDriversAfterDeleteAsync(deleted, freed, errors);
            });
        }

        async Task ScanDriversAfterDeleteAsync(int deleted, long freed, List<string> errors)
        {
            var found = await Task.Run(() => DriverStoreManager.ScanAll(System.Threading.CancellationToken.None));
            foreach (var old in _drivers)
            {
                var npc = old as INotifyPropertyChanged;
                if (npc != null) npc.PropertyChanged -= OnDriverRowChanged;
            }
            foreach (var d in found)
            {
                var npc = d as INotifyPropertyChanged;
                if (npc != null) npc.PropertyChanged += OnDriverRowChanged;
            }
            Drivers = new ObservableCollection<DriverPackageInfo>(found);
            DriverSummary = "Removed " + deleted + " driver package(s) (" + Fmt.Size(freed) + " freed)" +
                (errors.Count > 0 ? ", " + errors.Count + " error(s)." : ".");
            Status = DriverSummary;
            if (errors.Count > 0)
                Dialogs.Info("Driver cleanup finished with errors", DriverSummary + "\n\n" + string.Join("\n", errors.Take(12).ToArray()));
        }

        // -------- Sub-tab 3: Empty Folders & Dead Shortcuts --------

        void PickEmptyFolder()
        {
            string path = Dialogs.PickFolder("Pick a folder to scan for empty directories");
            if (!string.IsNullOrWhiteSpace(path))
            {
                EmptyRootPath = path;
            }
        }

        Task ScanEmptyPathAsync(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return Task.FromResult(0);
            return RunAsync("Scanning for empty folders under " + root + "...", async (ct, prog) =>
            {
                var found = await Task.Run(() => EmptyAndShortcutScanner.ScanEmptyDirs(root, ct), ct);
                var keepShortcuts = EmptyItems.Where(i => i.Kind == "Broken Shortcut").ToList();
                var merged = new List<EmptyOrShortcutItem>(found);
                merged.AddRange(keepShortcuts);
                SetEmptyItems(merged);
                EmptySummary = found.Count + " empty folder(s) found under " + root +
                    (keepShortcuts.Count > 0 ? " (plus " + keepShortcuts.Count + " broken shortcut(s))." : ".");
                Status = EmptySummary;
            });
        }

        Task ScanBrokenShortcutsAsync()
        {
            return RunAsync("Scanning Desktop, Start Menu, SendTo, and Taskbar for broken shortcuts...", async (ct, prog) =>
            {
                var found = await Task.Run(() => EmptyAndShortcutScanner.ScanBrokenShortcuts(null, ct), ct);
                var keepFolders = EmptyItems.Where(i => i.Kind == "Empty Folder").ToList();
                var merged = new List<EmptyOrShortcutItem>(keepFolders);
                merged.AddRange(found);
                SetEmptyItems(merged);
                EmptySummary = found.Count + " broken shortcut(s) found" +
                    (keepFolders.Count > 0 ? " (plus " + keepFolders.Count + " empty folder(s))." : ".");
                Status = EmptySummary;
            });
        }

        void SetEmptyItems(List<EmptyOrShortcutItem> list)
        {
            foreach (var old in _emptyItems) old.PropertyChanged -= OnEmptyRowChanged;
            foreach (var item in list) item.PropertyChanged += OnEmptyRowChanged;
            EmptyItems = new ObservableCollection<EmptyOrShortcutItem>(list);
        }

        void OnEmptyRowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsChecked")
                UpdateEmptySelectionSummary();
        }

        void UpdateEmptySelectionSummary()
        {
            int count = _emptyItems.Count(i => i.IsChecked);
            EmptySelectionSummary = count + " selected";
        }

        Task RecycleEmptySelectedAsync()
        {
            var selected = EmptyItems.Where(i => i.IsChecked).ToList();
            if (selected.Count == 0) return Task.FromResult(0);

            int scCount = selected.Count(i => i.Kind == "Broken Shortcut");
            int dirCount = selected.Count(i => i.Kind == "Empty Folder");
            if (!Dialogs.Confirm("Send Selected Items to Recycle Bin",
                "Move " + dirCount + " empty folder(s) and " + scCount + " broken shortcut(s) to the Recycle Bin?\n\nNothing is permanently deleted. Folders are re-verified empty immediately before recycling.",
                "Recycle Selected", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Sending " + selected.Count + " item(s) to Recycle Bin...", async (ct, prog) =>
            {
                int recycled = 0;
                var errors = new List<string>();
                await Task.Run(() => EmptyAndShortcutScanner.RecycleSelected(selected, out recycled, out errors), ct);

                var failedPaths = new HashSet<string>(
                    errors.Select(err => { int idx = err.IndexOf(": ", StringComparison.Ordinal); return idx > 0 ? err.Substring(0, idx).Trim() : err; }),
                    StringComparer.OrdinalIgnoreCase);

                var remaining = EmptyItems.Where(i => !i.IsChecked || failedPaths.Contains(i.Path)).ToList();
                SetEmptyItems(remaining);

                var sb = new StringBuilder();
                sb.AppendLine("Recycled: " + recycled + " item(s).");
                foreach (var e in errors) sb.AppendLine("Skipped/Error: " + e);
                AppendOutput("Recycle empty folders & shortcuts", sb.ToString().Trim());

                EmptySummary = "Sent " + recycled + " item(s) to Recycle Bin" +
                    (errors.Count > 0 ? "; " + errors.Count + " skipped/failed." : ".");
                Status = EmptySummary;
                if (errors.Count > 0)
                    Dialogs.Info("Recycle summary", EmptySummary + "\n\n" + string.Join("\n", errors.Take(12).ToArray()));
            });
        }

        void AppendOutput(string title, string body)
        {
            string entry = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + title + Environment.NewLine +
                (string.IsNullOrWhiteSpace(body) ? "(no output)" : body.Trim()) + Environment.NewLine + Environment.NewLine;

            string cur = _outputLog == "Tool output will appear here." ? "" : (_outputLog ?? "");
            string combined = cur + entry;
            if (combined.Length > MaxOutputChars)
                combined = combined.Substring(combined.Length - MaxOutputChars);
            OutputLog = combined;
        }
    }
}
