using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CleanPC.Pro.Ui
{
    /// <summary>Space Growth Analyzer tab: answers what grew recently via live time-window scans or saved folder snapshots.</summary>
    public class GrowthViewModel : TabViewModel
    {
        readonly Action<string> _jumpToRelocator;

        /// <summary>Optional hook wired by MainViewModel/Shell to switch to the Relocator view.</summary>
        public Action OpenRelocatorAction { get; set; }

        int _windowDays = 7;
        public int WindowDays
        {
            get { return _windowDays; }
            set
            {
                if (Set(ref _windowDays, value))
                {
                    Raise("IsWindow24h");
                    Raise("IsWindow7d");
                    Raise("IsWindow30d");
                }
            }
        }

        public bool IsWindow24h { get { return !ShowSnapshotDiff && WindowDays == 1; } }
        public bool IsWindow7d { get { return !ShowSnapshotDiff && WindowDays == 7; } }
        public bool IsWindow30d { get { return !ShowSnapshotDiff && WindowDays == 30; } }

        bool _showSnapshotDiff;
        public bool ShowSnapshotDiff
        {
            get { return _showSnapshotDiff; }
            set
            {
                if (Set(ref _showSnapshotDiff, value))
                {
                    Raise("IsWindow24h");
                    Raise("IsWindow7d");
                    Raise("IsWindow30d");
                    Raise("HasDiffBanner");
                }
            }
        }

        string _diffBanner = "";
        public string DiffBanner
        {
            get { return _diffBanner; }
            private set { if (Set(ref _diffBanner, value)) Raise("HasDiffBanner"); }
        }
        public bool HasDiffBanner { get { return ShowSnapshotDiff && !string.IsNullOrEmpty(DiffBanner); } }

        ObservableCollection<GrowingFolderRow> _folders = new ObservableCollection<GrowingFolderRow>();
        public ObservableCollection<GrowingFolderRow> Folders
        {
            get { return _folders; }
            private set
            {
                if (Set(ref _folders, value))
                {
                    Raise("HasFolders");
                    Raise("FoldersTabHeader");
                }
            }
        }

        ObservableCollection<FileRow> _recentFiles = new ObservableCollection<FileRow>();
        public ObservableCollection<FileRow> RecentFiles
        {
            get { return _recentFiles; }
            private set
            {
                if (Set(ref _recentFiles, value))
                {
                    Raise("HasFiles");
                    Raise("FilesTabHeader");
                }
            }
        }

        ObservableCollection<RecentAppRow> _recentApps = new ObservableCollection<RecentAppRow>();
        public ObservableCollection<RecentAppRow> RecentApps
        {
            get { return _recentApps; }
            private set
            {
                if (Set(ref _recentApps, value))
                {
                    Raise("HasApps");
                    Raise("AppsTabHeader");
                }
            }
        }

        ObservableCollection<FolderSnapshot> _snapshots = new ObservableCollection<FolderSnapshot>();
        public ObservableCollection<FolderSnapshot> Snapshots
        {
            get { return _snapshots; }
            private set
            {
                if (Set(ref _snapshots, value))
                {
                    Raise("HasSnapshots");
                    Raise("CanCompareSnapshots");
                }
            }
        }

        FolderSnapshot _olderSnapshot;
        public FolderSnapshot OlderSnapshot
        {
            get { return _olderSnapshot; }
            set { if (Set(ref _olderSnapshot, value)) Raise("CanCompareSnapshots"); }
        }

        FolderSnapshot _newerSnapshot;
        public FolderSnapshot NewerSnapshot
        {
            get { return _newerSnapshot; }
            set { if (Set(ref _newerSnapshot, value)) Raise("CanCompareSnapshots"); }
        }

        string _summary = "Pick a time window (24h / 7d / 30d) or compare two saved snapshots to see what filled your drive.";
        public string Summary { get { return _summary; } private set { Set(ref _summary, value); } }

        string _emptyHint = "No scan run yet. Choose Last 24h, Last 7 days, Last 30 days, or Take Snapshot Now.";
        public string EmptyHint { get { return _emptyHint; } private set { Set(ref _emptyHint, value); } }

        public bool HasFolders { get { return Folders != null && Folders.Count > 0; } }
        public bool HasFiles { get { return RecentFiles != null && RecentFiles.Count > 0; } }
        public bool HasApps { get { return RecentApps != null && RecentApps.Count > 0; } }
        public bool HasSnapshots { get { return Snapshots != null && Snapshots.Count > 0; } }
        public bool CanCompareSnapshots { get { return IsIdle && OlderSnapshot != null && NewerSnapshot != null && OlderSnapshot.Id != NewerSnapshot.Id; } }

        public string FoldersTabHeader { get { return "Growing Folders (" + (Folders != null ? Folders.Count : 0) + ")"; } }
        public string FilesTabHeader { get { return "Recent Large Files (" + (RecentFiles != null ? RecentFiles.Count : 0) + ")"; } }
        public string AppsTabHeader { get { return "Recent Installs (" + (RecentApps != null ? RecentApps.Count : 0) + ")"; } }

        public RelayCommand Scan24hCommand { get; private set; }
        public RelayCommand Scan7dCommand { get; private set; }
        public RelayCommand Scan30dCommand { get; private set; }
        public RelayCommand TakeSnapshotCommand { get; private set; }
        public RelayCommand CompareSnapshotsCommand { get; private set; }
        public RelayCommand OpenCommand { get; private set; }
        public RelayCommand ExcludeCommand { get; private set; }
        public RelayCommand RecycleFileCommand { get; private set; }
        public RelayCommand RelocateCommand { get; private set; }

        public GrowthViewModel(MainViewModel main, Action<string> jumpToRelocator = null) : base(main)
        {
            _jumpToRelocator = jumpToRelocator;

            Scan24hCommand = new RelayCommand(() => { var t = ScanWindowAsync(1); }, () => IsIdle);
            Scan7dCommand = new RelayCommand(() => { var t = ScanWindowAsync(7); }, () => IsIdle);
            Scan30dCommand = new RelayCommand(() => { var t = ScanWindowAsync(30); }, () => IsIdle);
            TakeSnapshotCommand = new RelayCommand(() => { var t = TakeSnapshotAsync(); }, () => IsIdle);
            CompareSnapshotsCommand = new RelayCommand(() => { var t = CompareSnapshotsAsync(); }, () => CanCompareSnapshots);
            OpenCommand = new RelayCommand(OpenItem);
            ExcludeCommand = new RelayCommand(ExcludeItem);
            RecycleFileCommand = new RelayCommand(p => { var f = p as FileRow; if (f != null) { var t = RecycleFileAsync(f); } }, p => IsIdle && CanRecycleItem(p));
            RelocateCommand = new RelayCommand(RelocateItem, p => CanRelocateItem(p));

            ReloadSnapshots();
        }

        public void ReloadSnapshots()
        {
            var list = FolderSnapshotStore.LoadAll();
            Snapshots = new ObservableCollection<FolderSnapshot>(list);
            if (list.Count >= 2)
            {
                OlderSnapshot = list[list.Count - 2];
                NewerSnapshot = list[list.Count - 1];
            }
            else if (list.Count == 1)
            {
                OlderSnapshot = list[0];
                NewerSnapshot = list[0];
            }
            else
            {
                OlderSnapshot = null;
                NewerSnapshot = null;
            }
            Raise("HasSnapshots");
            Raise("CanCompareSnapshots");
        }

        /// <summary>Called from the low-space-drop banner ("See what grew ->"): diffs the last 2 snapshots if available, else scans 7 days.</summary>
        public Task RunQuickDropAnalysisAsync()
        {
            ReloadSnapshots();
            if (Snapshots.Count >= 2)
            {
                OlderSnapshot = Snapshots[Snapshots.Count - 2];
                NewerSnapshot = Snapshots[Snapshots.Count - 1];
                return CompareSnapshotsAsync();
            }
            return ScanWindowAsync(7);
        }

        public Task ScanWindowAsync(int days)
        {
            WindowDays = days;
            ShowSnapshotDiff = false;
            DiffBanner = "";
            string label = days == 1 ? "last 24 hours" : ("last " + days + " days");
            return RunAsync("Scanning growth over the " + label + "...", async (ct, prog) =>
            {
                var drives = Main != null ? Main.SelectedDrives : new List<string> { AppInfo.SystemDrive };
                if (drives.Count == 0)
                {
                    Dialogs.Info("Space Growth Analyzer", "Tick at least one drive first.");
                    return;
                }

                var report = await Task.Run(() => GrowthAnalyzer.ScanWindow(drives, days, prog, ct), ct);
                Folders = new ObservableCollection<GrowingFolderRow>(report.Folders);
                RecentFiles = new ObservableCollection<FileRow>(report.RecentFiles);
                RecentApps = new ObservableCollection<RecentAppRow>(report.RecentApps);
                Summary = report.Summary;
                EmptyHint = "No new growth found in the " + label + " on " + string.Join(", ", drives) + ".";
                Status = report.Summary;
            });
        }

        public Task TakeSnapshotAsync()
        {
            return RunAsync("Capturing folder-size snapshot...", async (ct, prog) =>
            {
                var drives = Main != null ? Main.SelectedDrives : new List<string> { AppInfo.SystemDrive };
                if (drives.Count == 0) drives = new List<string> { AppInfo.SystemDrive };
                int retain = CleanPC.Pro.Settings.Current.SnapshotRetention;

                var snap = await Task.Run(() => FolderSnapshotStore.Capture(drives, "manual", ct, prog), ct);
                if (ct.IsCancellationRequested) return;

                bool saved = FolderSnapshotStore.SaveSnapshot(snap, retain);
                ReloadSnapshots();
                Summary = saved
                    ? "Saved snapshot (" + snap.FolderSizes.Count + " folders, " + snap.InstalledApps.Count + " apps). Total saved: " + Snapshots.Count + "."
                    : "Failed to save snapshot — check permissions or free space in AppData.";
                Status = Summary;
                if (Snapshots.Count < 2)
                {
                    EmptyHint = "First snapshot captured! Take another snapshot later (or let auto-daily snapshots run) to compare exact folder growth.";
                }
            });
        }

        public Task CompareSnapshotsAsync()
        {
            var older = OlderSnapshot;
            var newer = NewerSnapshot;
            if (older == null || newer == null) return Task.FromResult(0);
            if (string.Equals(older.Id, newer.Id, StringComparison.Ordinal))
            {
                Dialogs.Info("Compare snapshots", "Select two different snapshots to compare.");
                return Task.FromResult(0);
            }

            // Ensure chronological order even if the user picked them reversed.
            if (string.Compare(older.TimeUtc ?? "", newer.TimeUtc ?? "", StringComparison.Ordinal) > 0)
            {
                var tmp = older;
                older = newer;
                newer = tmp;
            }

            return RunAsync("Comparing saved snapshots...", async (ct, prog) =>
            {
                var diff = await Task.Run(() => FolderSnapshotStore.Diff(older, newer), ct);
                ShowSnapshotDiff = true;

                var rows = diff.GrownFolders.Select(d => new GrowingFolderRow
                {
                    Path = d.Path,
                    Name = System.IO.Path.GetFileName(d.Path.TrimEnd('\\')),
                    TotalBytes = d.NewerBytes,
                    RecentBytes = d.DeltaBytes,
                    DeltaBytes = d.DeltaBytes,
                    DeltaText = d.DeltaText,
                    IsNew = d.IsNew,
                    Safety = d.Safety,
                    OwnerGuess = GrowthAnalyzer.DetectFileOwner(d.Path),
                    Explanation = d.Explanation
                }).ToList();

                var appRows = new List<RecentAppRow>();
                foreach (var a in diff.NewApps)
                {
                    appRows.Add(new RecentAppRow
                    {
                        Name = a.Name,
                        Version = a.Version,
                        InstallDate = a.InstallDate,
                        InstallLocation = a.InstallLocation,
                        Source = "NEW since snapshot"
                    });
                }
                foreach (var a in diff.UpdatedApps)
                {
                    appRows.Add(new RecentAppRow
                    {
                        Name = a.Name,
                        Version = a.Version,
                        InstallDate = a.InstallDate,
                        InstallLocation = a.InstallLocation,
                        Source = "UPDATED since snapshot"
                    });
                }

                Folders = new ObservableCollection<GrowingFolderRow>(rows);
                RecentApps = new ObservableCollection<RecentAppRow>(appRows);
                RecentFiles = new ObservableCollection<FileRow>();

                string t1 = FormatSnapshotTime(diff.OlderTime);
                string t2 = FormatSnapshotTime(diff.NewerTime);
                DiffBanner = string.Format(
                    "Snapshot Diff: {0}  ->  {1}   ({2} grown folder(s), {3} new app(s), {4} updated app(s))",
                    t1, t2, rows.Count, diff.NewApps.Count, diff.UpdatedApps.Count);
                Summary = DiffBanner;
                EmptyHint = "No folder growth detected between the two selected snapshots.";
                Status = DiffBanner;
            });
        }

        void OpenItem(object param)
        {
            if (param is GrowingFolderRow gf && !string.IsNullOrEmpty(gf.Path))
                Dialogs.Reveal(gf.Path);
            else if (param is FileRow f && !string.IsNullOrEmpty(f.Path))
                Dialogs.Reveal(f.Path);
            else if (param is RecentAppRow a && !string.IsNullOrEmpty(a.InstallLocation))
                Dialogs.Reveal(a.InstallLocation);
        }

        void ExcludeItem(object param)
        {
            string target = null;
            if (param is GrowingFolderRow gf) target = gf.Path;
            else if (param is FileRow f) target = f.Dir;
            if (string.IsNullOrWhiteSpace(target)) return;

            var s = CleanPC.Pro.Settings.Current;
            if (!s.Exclusions.Any(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase)))
            {
                s.Exclusions.Add(target);
                s.Save();
                Status = "Added to exclusions: " + target;
            }
            else
            {
                Status = "Already excluded: " + target;
            }
        }

        bool CanRecycleItem(object param)
        {
            var f = param as FileRow;
            if (f == null || string.IsNullOrEmpty(f.Path)) return false;
            var safety = SafetyClassifier.Classify(f.Path);
            return safety.Level != SafetyLevel.Protected;
        }

        async Task RecycleFileAsync(FileRow file)
        {
            if (file == null || string.IsNullOrEmpty(file.Path)) return;
            var safety = SafetyClassifier.Classify(file.Path);
            if (safety.Level == SafetyLevel.Protected)
            {
                Dialogs.Info("Protected item", "This file is protected and cannot be recycled:\n\n" + file.Path + "\n\nReason: " + safety.Reason);
                return;
            }

            if (!Dialogs.Confirm(
                "Send to Recycle Bin",
                "Send this file to the Recycle Bin (you can restore it from there)?\n\n" + file.Path + "\nSize: " + file.SizeText + "\n\nSafety: " + safety.Label + " — " + safety.Reason,
                "Send to Recycle Bin",
                "Cancel"))
            {
                return;
            }

            await RunAsync("Sending file to Recycle Bin...", async (ct, prog) =>
            {
                string err = await Task.Run(() => CleanOps.RecycleUserFile(file.Path));
                if (err == null)
                {
                    RecentFiles.Remove(file);
                    Raise("HasFiles");
                    Raise("FilesTabHeader");
                    if (Main != null) Main.RefreshDrives();
                    Log.Write("RECYCLED (Growth) " + file.Path);
                    Status = "Sent to Recycle Bin: " + file.Name + " (" + file.SizeText + ").";
                    SpaceHistory.Record("clean");
                }
                else
                {
                    file.Status = "Not recycled: " + err;
                    Status = "Could not recycle " + file.Name + ": " + err;
                    Log.Write("SKIP (Growth) " + file.Path + ": " + err);
                }
            });
        }

        bool CanRelocateItem(object param)
        {
            var gf = param as GrowingFolderRow;
            return gf != null && gf.CanRelocate;
        }

        void RelocateItem(object param)
        {
            var gf = param as GrowingFolderRow;
            if (gf == null || !gf.CanRelocate) return;

            if (_jumpToRelocator != null)
            {
                _jumpToRelocator(gf.Path);
            }
            else if (OpenRelocatorAction != null)
            {
                OpenRelocatorAction();
            }
            else
            {
                Dialogs.Info("Relocate toolchain / store", "Open the Relocator tool to safely move '" + gf.Name + "' off the system drive:\n\n" + gf.Path);
            }
        }

        static string FormatSnapshotTime(string isoUtc)
        {
            DateTime dt;
            if (DateTime.TryParse(isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
            {
                return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
            return isoUtc ?? "";
        }
    }
}
