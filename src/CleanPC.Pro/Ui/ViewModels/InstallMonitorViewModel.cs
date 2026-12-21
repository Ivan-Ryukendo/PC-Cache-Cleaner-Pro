using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Win32;

namespace CleanPC.Pro.Ui
{
    /// <summary>Install Monitor tab: pure user-mode pre/post install tracker (USN Journal or Snapshot Fallback).</summary>
    public class InstallMonitorViewModel : TabViewModel
    {
        readonly InstallMonitorSession _session = new InstallMonitorSession();

        string _traceName = "";
        public string TraceName
        {
            get { return _traceName; }
            set { Set(ref _traceName, value ?? ""); }
        }

        string _installerPath = "";
        public string InstallerPath
        {
            get { return _installerPath; }
            set
            {
                if (Set(ref _installerPath, value ?? ""))
                    Raise("HasInstallerPath");
            }
        }
        public bool HasInstallerPath { get { return !string.IsNullOrWhiteSpace(_installerPath); } }

        bool _launchInstaller = true;
        public bool LaunchInstaller
        {
            get { return _launchInstaller; }
            set { Set(ref _launchInstaller, value); }
        }

        string _modeText = InstallMonitor.ModeSnapshotFallback;
        public string ModeText
        {
            get { return _modeText; }
            private set
            {
                if (Set(ref _modeText, value ?? InstallMonitor.ModeSnapshotFallback))
                {
                    Raise("IsUsnMode");
                    Raise("ModeTooltip");
                }
            }
        }

        public bool IsUsnMode { get { return string.Equals(_modeText, InstallMonitor.ModeUsnJournal, StringComparison.Ordinal); } }

        public string ModeTooltip
        {
            get
            {
                return IsUsnMode
                    ? "Running elevated with NTFS USN Change Journal access — instant baseline and low-overhead change tracking."
                    : "Not elevated or USN Journal unavailable — automatically using fast directory metadata snapshot diff (no kernel driver required).";
            }
        }

        bool _isWatching;
        public bool IsWatching
        {
            get { return _isWatching; }
            private set
            {
                if (Set(ref _isWatching, value))
                {
                    Raise("IsNotWatching");
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }
        public bool IsNotWatching { get { return !_isWatching; } }

        string _watchStatusText = "";
        public string WatchStatusText
        {
            get { return _watchStatusText; }
            private set { Set(ref _watchStatusText, value ?? ""); }
        }

        ObservableCollection<InstallTrace> _traces = new ObservableCollection<InstallTrace>();
        public ObservableCollection<InstallTrace> Traces
        {
            get { return _traces; }
            private set
            {
                if (Set(ref _traces, value))
                {
                    Raise("HasTraces");
                    Raise("TracesHeader");
                }
            }
        }
        public bool HasTraces { get { return Traces != null && Traces.Count > 0; } }
        public string TracesHeader { get { return "Saved Traces (" + (Traces != null ? Traces.Count : 0) + ")"; } }

        InstallTrace _selectedTrace;
        public InstallTrace SelectedTrace
        {
            get { return _selectedTrace; }
            set
            {
                if (Set(ref _selectedTrace, value))
                {
                    Raise("HasSelectedTrace");
                    RebuildCurrentItems();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }
        public bool HasSelectedTrace { get { return _selectedTrace != null; } }

        ObservableCollection<InstallTraceItem> _currentItems = new ObservableCollection<InstallTraceItem>();
        public ObservableCollection<InstallTraceItem> CurrentItems
        {
            get { return _currentItems; }
            private set
            {
                DetachItemHandlers(_currentItems);
                if (Set(ref _currentItems, value))
                {
                    AttachItemHandlers(_currentItems);
                    Raise("HasCurrentItems");
                    UpdateSelectionCounts();
                }
            }
        }
        public bool HasCurrentItems { get { return CurrentItems != null && CurrentItems.Count > 0; } }

        int _checkedCount;
        public int CheckedCount
        {
            get { return _checkedCount; }
            private set
            {
                if (Set(ref _checkedCount, value))
                {
                    Raise("UninstallButtonText");
                    Raise("CanUninstallTicked");
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool CanUninstallTicked { get { return IsIdle && !IsWatching && _checkedCount > 0; } }

        public string UninstallButtonText
        {
            get
            {
                return _checkedCount > 0
                    ? "Uninstall Ticked (" + _checkedCount + ") — Review"
                    : "Uninstall Ticked Items (Review)";
            }
        }

        string _summaryText = "Enter a trace name, optionally pick an installer, and click Start Watching.";
        public string SummaryText
        {
            get { return _summaryText; }
            private set { Set(ref _summaryText, value ?? ""); }
        }

        string _emptyItemsHint = "Select a saved trace on the left, or start a new watch session to inspect added files, folders, and registry keys.";
        public string EmptyItemsHint
        {
            get { return _emptyItemsHint; }
            private set { Set(ref _emptyItemsHint, value ?? ""); }
        }

        public RelayCommand BrowseInstallerCommand { get; private set; }
        public RelayCommand ClearInstallerCommand { get; private set; }
        public RelayCommand StartWatchingCommand { get; private set; }
        public RelayCommand StopAndDiffCommand { get; private set; }
        public RelayCommand OpenTraceFolderCommand { get; private set; }
        public RelayCommand DeleteTraceCommand { get; private set; }
        public RelayCommand SelectAllCommand { get; private set; }
        public RelayCommand SelectNoneCommand { get; private set; }
        public RelayCommand UninstallTickedCommand { get; private set; }
        public RelayCommand RevealItemCommand { get; private set; }

        public InstallMonitorViewModel(MainViewModel main) : base(main)
        {
            ModeText = InstallMonitor.DetectAvailableMode();

            BrowseInstallerCommand = new RelayCommand(BrowseInstaller, () => IsIdle && !IsWatching);
            ClearInstallerCommand = new RelayCommand(() => InstallerPath = "", () => IsIdle && !IsWatching && HasInstallerPath);
            StartWatchingCommand = new RelayCommand(() => { var t = StartWatchingAsync(); }, () => IsIdle && !IsWatching);
            StopAndDiffCommand = new RelayCommand(() => { var t = StopAndDiffAsync(); }, () => IsIdle && IsWatching);
            OpenTraceFolderCommand = new RelayCommand(OpenTraceFolder, () => IsIdle);
            DeleteTraceCommand = new RelayCommand(DeleteSelectedTrace, () => IsIdle && SelectedTrace != null);
            SelectAllCommand = new RelayCommand(() => SetAllChecked(true), () => IsIdle && HasCurrentItems);
            SelectNoneCommand = new RelayCommand(() => SetAllChecked(false), () => IsIdle && HasCurrentItems);
            UninstallTickedCommand = new RelayCommand(() => { var t = UninstallTickedAsync(); }, () => CanUninstallTicked);
            RevealItemCommand = new RelayCommand(p =>
            {
                var item = p as InstallTraceItem;
                if (item != null && !string.Equals(item.Kind, "Registry", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(item.Path))
                    Dialogs.Reveal(item.Path);
            });

            ReloadTraces(null);
        }

        public void ReloadTraces(string selectId)
        {
            var loaded = InstallMonitor.LoadTraces();
            Traces = new ObservableCollection<InstallTrace>(loaded);
            InstallTrace target = null;
            if (!string.IsNullOrEmpty(selectId))
                target = loaded.FirstOrDefault(t => string.Equals(t.Id, selectId, StringComparison.Ordinal));
            if (target == null && loaded.Count > 0) target = loaded[0];
            SelectedTrace = target;
        }

        void RebuildCurrentItems()
        {
            var list = new List<InstallTraceItem>();
            if (SelectedTrace != null)
            {
                if (SelectedTrace.FileItems != null)
                {
                    foreach (var fi in SelectedTrace.FileItems)
                    {
                        fi.IsChecked = false;
                        list.Add(fi);
                    }
                }
                if (SelectedTrace.RegistryItems != null)
                {
                    foreach (var ri in SelectedTrace.RegistryItems)
                    {
                        ri.IsChecked = false;
                        list.Add(ri);
                    }
                }
                SummaryText = SelectedTrace.Name + " — " + SelectedTrace.SummaryText + " · " + SelectedTrace.Mode + " · " + SelectedTrace.DisplayDate;
                EmptyItemsHint = list.Count == 0
                    ? "No non-noise files, folders, or registry changes were detected for this trace."
                    : "";
            }
            else
            {
                SummaryText = "Enter a trace name, optionally pick an installer, and click Start Watching.";
                EmptyItemsHint = "Select a saved trace on the left, or start a new watch session to inspect added files, folders, and registry keys.";
            }
            CurrentItems = new ObservableCollection<InstallTraceItem>(list);
        }

        void AttachItemHandlers(ObservableCollection<InstallTraceItem> items)
        {
            if (items == null) return;
            foreach (var it in items) it.PropertyChanged += Item_PropertyChanged;
        }

        void DetachItemHandlers(ObservableCollection<InstallTraceItem> items)
        {
            if (items == null) return;
            foreach (var it in items) it.PropertyChanged -= Item_PropertyChanged;
        }

        void Item_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsChecked") UpdateSelectionCounts();
        }

        void UpdateSelectionCounts()
        {
            CheckedCount = CurrentItems != null ? CurrentItems.Count(i => i.IsChecked) : 0;
        }

        void SetAllChecked(bool value)
        {
            if (CurrentItems == null) return;
            foreach (var it in CurrentItems) it.IsChecked = value;
            UpdateSelectionCounts();
        }

        void BrowseInstaller()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select installer to monitor (optional)",
                Filter = "Installers (*.exe;*.msi)|*.exe;*.msi|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true)
            {
                InstallerPath = dlg.FileName;
                if (string.IsNullOrWhiteSpace(TraceName))
                {
                    try { TraceName = Path.GetFileNameWithoutExtension(dlg.FileName); } catch { }
                }
            }
        }

        Task StartWatchingAsync()
        {
            string name = string.IsNullOrWhiteSpace(TraceName)
                ? (HasInstallerPath ? SafeStem(InstallerPath) : ("Install " + DateTime.Now.ToString("HH:mm")))
                : TraceName.Trim();
            TraceName = name;
            string installer = (InstallerPath ?? "").Trim();
            bool shouldLaunch = LaunchInstaller && !string.IsNullOrEmpty(installer);

            return RunAsync("Starting install monitor (" + ModeText + ")...", async (ct, prog) =>
            {
                await Task.Run(() => _session.Start(name, installer, ct, prog), ct);
                ModeText = _session.Mode;
                IsWatching = true;
                WatchStatusText = "Watching \"" + _session.TraceName + "\" since "
                    + _session.StartedUtc.ToLocalTime().ToString("HH:mm:ss")
                    + " via " + _session.Mode + ". Complete the install, then click Stop & Compute Diff.";
                Status = WatchStatusText;

                if (shouldLaunch)
                {
                    if (File.Exists(installer))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
                            WatchStatusText += " Installer launched.";
                        }
                        catch (Exception ex)
                        {
                            Log.Error("launch installer " + installer, ex);
                            Dialogs.Info("Could not launch installer",
                                "Install Monitor is still watching, but Windows could not launch:\n\n" + installer + "\n\n" + ex.Message + "\n\nRun the installer manually, then click Stop & Compute Diff.");
                        }
                    }
                    else
                    {
                        Dialogs.Info("Installer not found",
                            "Install Monitor is watching, but the selected installer file was not found:\n\n" + installer);
                    }
                }
            });
        }

        Task StopAndDiffAsync()
        {
            return RunAsync("Computing install diff...", async (ct, prog) =>
            {
                var trace = await Task.Run(() => _session.StopAndDiff(ct, prog), ct);
                IsWatching = false;
                WatchStatusText = "";
                bool saved = InstallMonitor.SaveTrace(trace);
                ReloadTraces(trace.Id);
                string msg = saved
                    ? "Saved trace \"" + trace.Name + "\": " + trace.SummaryText + "."
                    : "Computed trace \"" + trace.Name + "\" (" + trace.SummaryText + "), but failed to save JSON log.";
                Status = msg;
                if (trace.TotalItems == 0)
                    Dialogs.Info("Install trace complete", "No non-noise files, folders, or registry changes were detected during this session.");
            });
        }

        void OpenTraceFolder()
        {
            try { Directory.CreateDirectory(InstallMonitor.LogsDir); } catch { }
            Dialogs.Reveal(InstallMonitor.LogsDir);
        }

        void DeleteSelectedTrace()
        {
            var t = SelectedTrace;
            if (t == null) return;
            if (!Dialogs.Confirm(
                "Delete trace log",
                "Delete the saved trace log file for \"" + t.Name + "\"?\n\nThis removes only the JSON history log — it does NOT uninstall the program or delete tracked files.",
                "Delete Log",
                "Cancel"))
            {
                return;
            }
            bool ok = InstallMonitor.DeleteTraceFile(t);
            Status = ok ? ("Deleted trace log: " + t.Name) : ("Could not delete trace log: " + t.Name);
            ReloadTraces(null);
        }

        Task UninstallTickedAsync()
        {
            var picked = CurrentItems.Where(i => i.IsChecked).ToList();
            if (picked.Count == 0) return Task.FromResult(0);

            int fileCount = picked.Count(i => !string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase));
            int regCount = picked.Count - fileCount;

            string msg = "Proceed with removing " + picked.Count + " ticked item(s)?\n\n"
                + "• Files & folders (" + fileCount + "): sent to the Windows Recycle Bin (safe).\n"
                + "• Registry keys (" + regCount + "): automatically backed up to a .reg file BEFORE deletion. If backup fails, registry deletions are aborted.\n\n"
                + "Only proceed if you have verified every ticked item belongs solely to the tracked application.";

            if (!Dialogs.Confirm("Uninstall Ticked Items (Review)", msg, "Proceed Safely", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Removing " + picked.Count + " ticked item(s)...", async (ct, prog) =>
            {
                int recycledFiles = 0;
                int deletedRegKeys = 0;
                BackupEntry regBackup = null;
                List<string> errors = null;

                await Task.Run(() =>
                {
                    InstallMonitor.UninstallTraceItems(picked, out recycledFiles, out deletedRegKeys, out regBackup, out errors);
                }, ct);

                foreach (var it in picked) it.IsChecked = false;
                UpdateSelectionCounts();
                if (Main != null) Main.RefreshDrives();

                string summary = "Recycled files/folders: " + recycledFiles + "\n"
                    + "Deleted registry keys: " + deletedRegKeys;
                if (regBackup != null)
                {
                    summary += "\nRegistry backup saved: " + (string.IsNullOrEmpty(regBackup.RegPath) ? regBackup.Id : regBackup.RegPath);
                }
                if (errors != null && errors.Count > 0)
                {
                    var shown = errors.Take(12).ToList();
                    summary += "\n\nNotes / skipped (" + errors.Count + "):\n" + string.Join("\n", shown);
                    if (errors.Count > shown.Count)
                        summary += "\n...and " + (errors.Count - shown.Count) + " more (see log file).";
                }

                Status = "Uninstall complete: " + recycledFiles + " recycled, " + deletedRegKeys + " registry key(s) deleted"
                    + (errors != null && errors.Count > 0 ? (", " + errors.Count + " note(s).") : ".");
                Dialogs.Info("Install Monitor Uninstall Result", summary);
            });
        }

        static string SafeStem(string path)
        {
            try { return Path.GetFileNameWithoutExtension(path); }
            catch { return "Install"; }
        }
    }
}
