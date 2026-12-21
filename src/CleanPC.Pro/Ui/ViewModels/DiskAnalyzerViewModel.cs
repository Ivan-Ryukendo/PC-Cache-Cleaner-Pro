using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace CleanPC.Pro.Ui
{
    /// <summary>Disk Analyzer &amp; Treemap tab: direct NTFS MFT / fast Win32 space scanner, folder tree, search, file types &amp; treemap.</summary>
    public class DiskAnalyzerViewModel : TabViewModel
    {
        const int MaxGridChildren = 25000;

        string _customFolder;
        DiskScanResult _lastResult;

        public ObservableCollection<DriveEntry> AvailableDrives { get; private set; }

        DriveEntry _selectedDrive;
        public DriveEntry SelectedDrive
        {
            get { return _selectedDrive; }
            set
            {
                if (Set(ref _selectedDrive, value))
                {
                    if (value != null) _customFolder = null;
                    Raise("TargetDisplayPath");
                }
            }
        }

        public string TargetDisplayPath
        {
            get
            {
                if (!string.IsNullOrEmpty(_customFolder)) return _customFolder;
                return _selectedDrive != null ? _selectedDrive.Letter + @"\" : "";
            }
        }

        DiskNode _rootNode;
        public DiskNode RootNode
        {
            get { return _rootNode; }
            private set
            {
                if (Set(ref _rootNode, value))
                {
                    Raise("HasRoot");
                    Raise("CanGoUp");
                }
            }
        }

        DiskNode _currentFolder;
        public DiskNode CurrentFolder
        {
            get { return _currentFolder; }
            set
            {
                if (Set(ref _currentFolder, value))
                {
                    RebuildChildrenRows();
                    Raise("BreadcrumbPath");
                    Raise("FolderSummaryText");
                    Raise("CanGoUp");
                    Raise("FolderTabHeader");
                }
            }
        }

        DiskNode _selectedNode;
        public DiskNode SelectedNode
        {
            get { return _selectedNode; }
            set { Set(ref _selectedNode, value); }
        }

        ObservableCollection<DiskNode> _childrenRows = new ObservableCollection<DiskNode>();
        public ObservableCollection<DiskNode> ChildrenRows
        {
            get { return _childrenRows; }
            private set
            {
                if (Set(ref _childrenRows, value))
                {
                    Raise("HasChildren");
                    Raise("FolderTabHeader");
                }
            }
        }

        ObservableCollection<DiskNode> _searchResults = new ObservableCollection<DiskNode>();
        public ObservableCollection<DiskNode> SearchResults
        {
            get { return _searchResults; }
            private set
            {
                if (Set(ref _searchResults, value))
                {
                    Raise("HasSearchResults");
                    Raise("SearchTabHeader");
                }
            }
        }

        ObservableCollection<ExtensionSummary> _extensionRows = new ObservableCollection<ExtensionSummary>();
        public ObservableCollection<ExtensionSummary> ExtensionRows
        {
            get { return _extensionRows; }
            private set
            {
                if (Set(ref _extensionRows, value))
                {
                    Raise("HasExtensions");
                    Raise("TypesTabHeader");
                }
            }
        }

        string _searchQuery = "*.iso";
        public string SearchQuery { get { return _searchQuery; } set { Set(ref _searchQuery, value); } }

        string _minSizeMbText = "10";
        public string MinSizeMbText { get { return _minSizeMbText; } set { Set(ref _minSizeMbText, value); } }

        string _searchSummary = "Run a scan, then enter a wildcard (e.g. *.iso, *.vhdx, backup*) and click Search.";
        public string SearchSummary { get { return _searchSummary; } private set { Set(ref _searchSummary, value); } }

        string _scanModeText = "";
        public string ScanModeText
        {
            get { return _scanModeText; }
            private set
            {
                if (Set(ref _scanModeText, value ?? ""))
                {
                    Raise("HasScanMode");
                    Raise("IsMftMode");
                }
            }
        }

        public bool HasScanMode { get { return !string.IsNullOrEmpty(_scanModeText); } }
        public bool IsMftMode { get { return !string.IsNullOrEmpty(_scanModeText) && _scanModeText.StartsWith("NTFS MFT", StringComparison.OrdinalIgnoreCase); } }

        string _scanStatsText = "";
        public string ScanStatsText { get { return _scanStatsText; } private set { Set(ref _scanStatsText, value ?? ""); } }

        public bool HasRoot { get { return RootNode != null; } }
        public bool CanGoUp { get { return CurrentFolder != null && CurrentFolder.Parent != null; } }
        public bool HasChildren { get { return ChildrenRows != null && ChildrenRows.Count > 0; } }
        public bool HasSearchResults { get { return SearchResults != null && SearchResults.Count > 0; } }
        public bool HasExtensions { get { return ExtensionRows != null && ExtensionRows.Count > 0; } }

        public string BreadcrumbPath { get { return CurrentFolder != null ? CurrentFolder.FullPath : "No scan loaded — pick a drive or folder and click Scan."; } }

        public string FolderSummaryText
        {
            get
            {
                if (CurrentFolder == null) return "";
                return "Allocated: " + CurrentFolder.AllocatedText +
                       "  •  Logical: " + CurrentFolder.SizeText +
                       "  •  " + CurrentFolder.FileCount.ToString("N0") + " files, " +
                       CurrentFolder.FolderCount.ToString("N0") + " subfolders";
            }
        }

        public string FolderTabHeader { get { return "Folder Tree (" + (ChildrenRows != null ? ChildrenRows.Count : 0) + ")"; } }
        public string SearchTabHeader { get { return "File Search (" + (SearchResults != null ? SearchResults.Count : 0) + ")"; } }
        public string TypesTabHeader { get { return "File Types (" + (ExtensionRows != null ? ExtensionRows.Count : 0) + ")"; } }

        public Action TreemapRefreshHook { get; set; }

        public RelayCommand PickFolderCommand { get; private set; }
        public RelayCommand ScanCommand { get; private set; }
        public RelayCommand StopCommand { get; private set; }
        public RelayCommand ExportCsvCommand { get; private set; }
        public RelayCommand ReleaseRamCommand { get; private set; }
        public RelayCommand GoRootCommand { get; private set; }
        public RelayCommand GoUpCommand { get; private set; }
        public RelayCommand SearchCommand { get; private set; }

        public DiskAnalyzerViewModel(MainViewModel main) : base(main)
        {
            AvailableDrives = new ObservableCollection<DriveEntry>(CleanPC.Pro.Drives.Fixed());
            _selectedDrive = AvailableDrives.FirstOrDefault(d => string.Equals(d.Letter, AppInfo.SystemDrive, StringComparison.OrdinalIgnoreCase))
                ?? AvailableDrives.FirstOrDefault();

            PickFolderCommand = new RelayCommand(PickFolder, () => IsIdle);
            ScanCommand = new RelayCommand(() => { var t = ScanCurrentTargetAsync(); }, () => IsIdle && !string.IsNullOrEmpty(TargetDisplayPath));
            StopCommand = new RelayCommand(() => { Cancel(); Status = "Stopping disk scan..."; }, () => IsBusy);
            ExportCsvCommand = new RelayCommand(() => { var t = ExportCsvAsync(); }, () => IsIdle && RootNode != null);
            ReleaseRamCommand = new RelayCommand(ReleaseRam, () => IsIdle && (RootNode != null || VolumeIndexCache.CachedCount > 0));
            GoRootCommand = new RelayCommand(() => { if (RootNode != null) CurrentFolder = RootNode; }, () => RootNode != null && CurrentFolder != RootNode);
            GoUpCommand = new RelayCommand(() => { if (CurrentFolder != null && CurrentFolder.Parent != null) CurrentFolder = CurrentFolder.Parent; }, () => CanGoUp);
            SearchCommand = new RelayCommand(() => { var t = RunSearchAsync(); }, () => IsIdle && RootNode != null);
        }

        void PickFolder()
        {
            string picked = Dialogs.PickFolder("Choose a folder to analyze");
            if (string.IsNullOrEmpty(picked)) return;
            _customFolder = picked;
            Raise("TargetDisplayPath");
            var t = ScanPathAsync(picked);
        }

        public Task ScanCurrentTargetAsync()
        {
            string path = TargetDisplayPath;
            if (string.IsNullOrEmpty(path)) return Task.FromResult(0);
            return ScanPathAsync(path);
        }

        void ReleaseRam()
        {
            _lastResult = null;
            RootNode = null;
            CurrentFolder = null;
            ChildrenRows = new ObservableCollection<DiskNode>();
            SearchResults = new ObservableCollection<DiskNode>();
            ExtensionRows = new ObservableCollection<ExtensionSummary>();
            ScanModeText = "";
            ScanStatsText = "";
            SearchSummary = "RAM released. Click Scan to build a fresh index anytime.";
            VolumeIndexCache.ReleaseAll();
            Status = "Released cached volume index and icon cache from RAM.";
        }

        public Task ScanPathAsync(string path)
        {
            return RunAsync("Analyzing " + path + " ...", async (ct, prog) =>
            {
                VolumeIndexCache.UnpinAll();
                var res = await Task.Run(() => DiskAnalyzer.ScanDriveOrFolder(path, prog, ct), ct);
                if (res != null && res.Index != null && res.Index.DriveLetter != '\0')
                    VolumeIndexCache.PinDrive(res.Index.DriveLetter);
                _lastResult = res;
                RootNode = res.Root;
                CurrentFolder = res.Root;
                ExtensionRows = new ObservableCollection<ExtensionSummary>(res.Extensions ?? new List<ExtensionSummary>());
                SearchResults = new ObservableCollection<DiskNode>();
                SearchSummary = "Enter a wildcard (e.g. *.iso, *.vhdx, *.log) and minimum size in MB, then click Search.";
                ScanModeText = res.ScanMode ?? "Fast Win32 Scan";
                UpdateStatsText(res);
                Status = "Analyzed " + path + " via " + ScanModeText + " in " + (res.ElapsedMs / 1000.0).ToString("0.0") + "s (" +
                         res.TotalFiles.ToString("N0") + " files).";
            });
        }

        void UpdateStatsText(DiskScanResult res)
        {
            if (res == null) { ScanStatsText = ""; return; }
            string sec = (res.ElapsedMs / 1000.0).ToString(res.ElapsedMs < 10000 ? "0.00" : "0.0") + "s";
            string ram = res.Index != null ? "  •  " + Fmt.Size(res.Index.EstimateMemoryBytes()) + " RAM" : "";
            string extra = res.HardlinkDedupedCount > 0
                ? "  •  " + res.HardlinkDedupedCount.ToString("N0") + " hardlink(s) deduped"
                : "";
            ScanStatsText = res.TotalFiles.ToString("N0") + " files  •  " +
                            res.TotalFolders.ToString("N0") + " folders  •  " + sec + ram + extra;
        }

        void RebuildChildrenRows()
        {
            if (_currentFolder == null || _currentFolder.Children == null || _currentFolder.Children.Count == 0)
            {
                ChildrenRows = new ObservableCollection<DiskNode>();
                return;
            }
            if (_currentFolder.Children.Count <= MaxGridChildren)
                ChildrenRows = new ObservableCollection<DiskNode>(_currentFolder.Children);
            else
                ChildrenRows = new ObservableCollection<DiskNode>(_currentFolder.Children.Take(MaxGridChildren));
        }

        public void ActivateNode(DiskNode node)
        {
            if (node == null) return;
            if (node.IsDir)
                CurrentFolder = node;
            else
                OpenNode(node);
        }

        public void ZoomInto(DiskNode node)
        {
            if (node != null && node.IsDir) CurrentFolder = node;
        }

        public void OpenNode(DiskNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.FullPath)) return;
            Dialogs.Reveal(node.FullPath);
        }

        public void CopyPath(DiskNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.FullPath)) return;
            try
            {
                Clipboard.SetText(node.FullPath);
                Status = "Copied path: " + node.FullPath;
            }
            catch (Exception e)
            {
                Status = "Could not copy path: " + e.Message;
            }
        }

        public bool CanRecycleNode(DiskNode node)
        {
            if (node == null || node.IsDir || string.IsNullOrEmpty(node.FullPath)) return false;
            string why;
            return CleanGuard.CheckUserFile(node.FullPath, out why);
        }

        public void RecycleNode(DiskNode node)
        {
            if (node == null || node.IsDir) return;
            string why;
            if (!CleanGuard.CheckUserFile(node.FullPath, out why))
            {
                Dialogs.Info("Action blocked", "Cannot recycle this file:\n\n" + node.FullPath + "\n\nReason: " + why);
                return;
            }
            if (!Dialogs.Confirm("Send file to Recycle Bin?",
                "Move this file to the Recycle Bin (restorable)?\n\n" + node.FullPath +
                "\n\nAllocated: " + node.AllocatedText + "   Logical: " + node.SizeText,
                "Send to Recycle Bin", "Cancel"))
                return;

            string err = CleanOps.RecycleUserFile(node.FullPath);
            if (err != null)
            {
                Dialogs.Info("Could not recycle file", err);
                Status = "Recycle failed: " + err;
                return;
            }

            DiskAnalyzer.RemoveNodeFromTree(RootNode, node);
            ChildrenRows.Remove(node);
            SearchResults.Remove(node);
            if (_lastResult != null && _lastResult.TotalFiles > 0)
            {
                _lastResult.TotalFiles--;
                UpdateStatsText(_lastResult);
            }
            Raise("FolderSummaryText");
            Raise("FolderTabHeader");
            Raise("SearchTabHeader");
            var hook = TreemapRefreshHook;
            if (hook != null) hook();
            if (Main != null) Main.RefreshDrives();
            Status = "Sent to Recycle Bin: " + node.Name + " (" + node.AllocatedText + ")";
        }

        public Task RunSearchAsync()
        {
            var root = RootNode;
            if (root == null) return Task.FromResult(0);

            string query = (SearchQuery ?? "").Trim();
            double minMb = 0;
            if (!string.IsNullOrWhiteSpace(MinSizeMbText))
            {
                if (!double.TryParse(MinSizeMbText.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out minMb) &&
                    !double.TryParse(MinSizeMbText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out minMb))
                {
                    Dialogs.Info("Invalid minimum size", "Enter a numeric value in MB (for example 0, 10, or 250).");
                    return Task.FromResult(0);
                }
                if (minMb < 0) minMb = 0;
            }
            long minBytes = (long)(minMb * 1024.0 * 1024.0);

            return RunAsync("Searching files...", async (ct, prog) =>
            {
                var found = await Task.Run(() => DiskAnalyzer.SearchFiles(root, query, minBytes, null, 2000), ct);
                SearchResults = new ObservableCollection<DiskNode>(found);
                long sumAlloc = found.Sum(x => x.AllocatedBytes);
                SearchSummary = found.Count == 0
                    ? "No matching files found."
                    : string.Format("{0:N0} match(es) shown (total allocated: {1}).", found.Count, Fmt.Size(sumAlloc));
                Status = SearchSummary;
            });
        }

        public Task ExportCsvAsync()
        {
            var target = CurrentFolder ?? RootNode;
            if (target == null) return Task.FromResult(0);

            var dlg = new SaveFileDialog
            {
                Title = "Export Disk Analyzer CSV",
                Filter = "CSV file (*.csv)|*.csv",
                DefaultExt = ".csv",
                FileName = "CleanPC-Disk-Analysis-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv"
            };
            if (dlg.ShowDialog() != true) return Task.FromResult(0);
            string outPath = dlg.FileName;

            return RunAsync("Exporting CSV report...", async (ct, prog) =>
            {
                await Task.Run(() => DiskAnalyzer.ExportCsv(outPath, target, 100000), ct);
                Status = "Exported CSV to " + outPath;
                Dialogs.Info("Export complete", "Saved disk analysis CSV (up to 100,000 rows from " + target.FullPath + "):\n\n" + outPath);
            });
        }
    }
}
