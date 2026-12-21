using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace CleanPC.Pro.Ui
{
    public class BenchSizeOption
    {
        public string Label { get; set; }
        public long Bytes { get; set; }
        public override string ToString() { return Label ?? ""; }
    }

    /// <summary>Storage Health & Speed tab: read-only SMART diagnostics and user-triggered disk benchmark.</summary>
    public class DiskHealthViewModel : TabViewModel
    {
        public bool IsNotAdmin { get { return !AppInfo.IsAdmin; } }
        public string NonAdminMessage
        {
            get
            {
                return "Running as standard user — NVMe Health Log (0x02), WMI reliability counters, and ATA SMART attributes require Administrator privileges. Basic drive inventory is still shown.";
            }
        }

        ObservableCollection<PhysicalDiskInfo> _disks = new ObservableCollection<PhysicalDiskInfo>();
        public ObservableCollection<PhysicalDiskInfo> Disks
        {
            get { return _disks; }
            private set
            {
                if (Set(ref _disks, value))
                {
                    Raise("HasDisks");
                    Raise("HealthTabHeader");
                }
            }
        }

        PhysicalDiskInfo _selectedDisk;
        public PhysicalDiskInfo SelectedDisk
        {
            get { return _selectedDisk; }
            set
            {
                if (Set(ref _selectedDisk, value))
                {
                    RebuildSelectedAttributes();
                }
            }
        }

        ObservableCollection<SmartAttribute> _selectedAttributes = new ObservableCollection<SmartAttribute>();
        public ObservableCollection<SmartAttribute> SelectedAttributes
        {
            get { return _selectedAttributes; }
            private set
            {
                if (Set(ref _selectedAttributes, value))
                {
                    Raise("HasSelectedAttributes");
                }
            }
        }

        string _healthSummary = "Click Refresh to inspect physical drive health and SMART telemetry.";
        public string HealthSummary { get { return _healthSummary; } private set { Set(ref _healthSummary, value); } }

        string _emptyDisksHint = "No scan run yet. Click Refresh to detect physical disks and SMART status.";
        public string EmptyDisksHint { get { return _emptyDisksHint; } private set { Set(ref _emptyDisksHint, value); } }

        public bool HasDisks { get { return Disks != null && Disks.Count > 0; } }
        public bool HasSelectedDisk { get { return SelectedDisk != null; } }
        public bool HasSelectedAttributes { get { return SelectedAttributes != null && SelectedAttributes.Count > 0; } }
        public string HealthTabHeader { get { return "Drive Health & SMART (" + (Disks != null ? Disks.Count : 0) + ")"; } }

        public string SelectedDiskHeader
        {
            get
            {
                if (SelectedDisk == null) return "SMART Attributes";
                return "SMART / Health Attributes — Disk " + SelectedDisk.DeviceIndex + ": " + SelectedDisk.Model +
                       " (" + SelectedAttributes.Count + " entries)";
            }
        }

        public string SelectedDiskDetails
        {
            get
            {
                if (SelectedDisk == null) return "Select a physical drive above to view its SMART / NVMe attributes.";
                return "Source: " + SelectedDisk.SmartSource +
                       "   |   Serial: " + (string.IsNullOrWhiteSpace(SelectedDisk.SerialNumber) ? "—" : SelectedDisk.SerialNumber) +
                       "   |   Firmware: " + (string.IsNullOrWhiteSpace(SelectedDisk.FirmwareVersion) ? "—" : SelectedDisk.FirmwareVersion);
            }
        }

        // Benchmark state
        ObservableCollection<DriveEntry> _benchDrives = new ObservableCollection<DriveEntry>();
        public ObservableCollection<DriveEntry> BenchDrives
        {
            get { return _benchDrives; }
            private set { Set(ref _benchDrives, value); }
        }

        DriveEntry _selectedBenchDrive;
        public DriveEntry SelectedBenchDrive
        {
            get { return _selectedBenchDrive; }
            set { Set(ref _selectedBenchDrive, value); }
        }

        public List<BenchSizeOption> SizeOptions { get; private set; }
        BenchSizeOption _selectedSize;
        public BenchSizeOption SelectedSize
        {
            get { return _selectedSize; }
            set { Set(ref _selectedSize, value); }
        }

        public List<int> PassOptions { get; private set; }
        int _selectedPasses = 1;
        public int SelectedPasses
        {
            get { return _selectedPasses; }
            set { Set(ref _selectedPasses, value); }
        }

        ObservableCollection<BenchRow> _benchResults = new ObservableCollection<BenchRow>();
        public ObservableCollection<BenchRow> BenchResults
        {
            get { return _benchResults; }
            private set
            {
                if (Set(ref _benchResults, value))
                {
                    Raise("HasBenchResults");
                }
            }
        }

        public bool HasBenchResults { get { return BenchResults != null && BenchResults.Count > 0; } }

        string _benchSummary = "Pick a fixed drive, test size, and pass count, then click Run Benchmark.";
        public string BenchSummary { get { return _benchSummary; } private set { Set(ref _benchSummary, value); } }

        string _lastBenchLabel = "";

        public RelayCommand RefreshCommand { get; private set; }
        public RelayCommand ExportHtmlCommand { get; private set; }
        public RelayCommand CopyReportCommand { get; private set; }
        public RelayCommand RunBenchmarkCommand { get; private set; }
        public RelayCommand StopBenchmarkCommand { get; private set; }
        public RelayCommand CopyBenchCommand { get; private set; }

        public DiskHealthViewModel(MainViewModel main) : base(main)
        {
            SizeOptions = new List<BenchSizeOption>
            {
                new BenchSizeOption { Label = "64 MB", Bytes = 64L << 20 },
                new BenchSizeOption { Label = "256 MB", Bytes = 256L << 20 },
                new BenchSizeOption { Label = "512 MB", Bytes = 512L << 20 },
                new BenchSizeOption { Label = "1 GB", Bytes = 1L << 30 }
            };
            _selectedSize = SizeOptions[1];
            PassOptions = new List<int> { 1, 3 };
            _selectedPasses = 1;

            ReloadBenchDrives();

            RefreshCommand = new RelayCommand(() => { var t = RefreshAsync(); }, () => IsIdle);
            ExportHtmlCommand = new RelayCommand(ExportHtml, () => Disks.Count > 0);
            CopyReportCommand = new RelayCommand(CopyReport, () => Disks.Count > 0);
            RunBenchmarkCommand = new RelayCommand(() => { var t = RunBenchmarkAsync(); }, () => IsIdle && SelectedBenchDrive != null);
            StopBenchmarkCommand = new RelayCommand(() => { Cancel(); Status = "Stopping benchmark..."; BenchSummary = "Stopping benchmark and cleaning up temp file..."; }, () => IsBusy);
            CopyBenchCommand = new RelayCommand(CopyBenchResults, () => BenchResults.Count > 0);
        }

        public void ReloadBenchDrives()
        {
            string prev = _selectedBenchDrive != null ? _selectedBenchDrive.Letter : AppInfo.SystemDrive;
            var fixedList = CleanPC.Pro.Drives.Fixed();
            BenchDrives = new ObservableCollection<DriveEntry>(fixedList);
            SelectedBenchDrive = fixedList.FirstOrDefault(d => string.Equals(d.Letter, prev, StringComparison.OrdinalIgnoreCase))
                ?? fixedList.FirstOrDefault();
        }

        public Task RefreshAsync()
        {
            int? prevIndex = SelectedDisk != null ? (int?)SelectedDisk.DeviceIndex : null;
            return RunAsync("Scanning physical drives and SMART health...", async (ct, prog) =>
            {
                var found = await Task.Run(() => DiskHealthScanner.ScanAll(ct), ct);
                Disks = new ObservableCollection<PhysicalDiskInfo>(found);

                PhysicalDiskInfo pick = null;
                if (prevIndex.HasValue) pick = found.FirstOrDefault(d => d.DeviceIndex == prevIndex.Value);
                if (pick == null) pick = found.FirstOrDefault();
                SelectedDisk = pick;

                int healthy = found.Count(d => d.HealthStatus == "Healthy");
                int warn = found.Count(d => d.HealthStatus == "Warning");
                int bad = found.Count(d => d.HealthStatus == "Unhealthy");
                HealthSummary = found.Count == 0
                    ? "No physical drives were detected."
                    : string.Format("{0} drive(s) scanned — {1} Healthy, {2} Warning, {3} Unhealthy.", found.Count, healthy, warn, bad);
                EmptyDisksHint = "No physical drives found.";
                Status = HealthSummary;
            });
        }

        void RebuildSelectedAttributes()
        {
            if (SelectedDisk != null && SelectedDisk.Attributes != null)
                SelectedAttributes = new ObservableCollection<SmartAttribute>(SelectedDisk.Attributes);
            else
                SelectedAttributes = new ObservableCollection<SmartAttribute>();

            Raise("HasSelectedDisk");
            Raise("SelectedDiskHeader");
            Raise("SelectedDiskDetails");
        }

        void ExportHtml()
        {
            if (Disks.Count == 0) return;
            var dlg = new SaveFileDialog
            {
                Title = "Export Drive Health Report",
                Filter = "HTML report (*.html)|*.html",
                DefaultExt = ".html",
                FileName = "CleanPC-Disk-Health-" + DateTime.Now.ToString("yyyyMMdd") + ".html"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                DiskHealthScanner.ExportHealthHtml(dlg.FileName, Disks.ToList());
                Status = "Exported drive health report to " + dlg.FileName;
                Dialogs.Info("Export complete", "Saved drive health HTML report:\n\n" + dlg.FileName);
            }
            catch (Exception e)
            {
                Log.Error("DiskHealth ExportHtml", e);
                Dialogs.Info("Export failed", e.Message);
            }
        }

        void CopyReport()
        {
            if (Disks.Count == 0) return;
            try
            {
                Clipboard.SetText(DiskHealthScanner.FormatHealthText(Disks.ToList()));
                Status = "Copied drive health report to clipboard.";
            }
            catch (Exception e)
            {
                Log.Error("DiskHealth CopyReport", e);
                Status = "Clipboard copy failed: " + e.Message;
            }
        }

        public Task RunBenchmarkAsync()
        {
            var drv = SelectedBenchDrive;
            var sz = SelectedSize;
            int passes = SelectedPasses;
            if (drv == null || sz == null) return Task.FromResult(0);

            string why;
            if (!DiskBenchGuard.CheckDrive(drv.Letter, sz.Bytes, out why))
            {
                Dialogs.Info("Cannot run benchmark", why);
                return Task.FromResult(0);
            }

            string driveLabel = drv.Text;
            BenchSummary = "Running unbuffered benchmark on " + drv.Letter + " (" + sz.Label + ", " + passes + " pass" + (passes > 1 ? "es" : "") + ")...";
            return RunAsync("Benchmarking " + drv.Letter + "...", async (ct, prog) =>
            {
                var progressBridge = new Progress<string>(m =>
                {
                    BenchSummary = m;
                    if (prog != null) prog.Report(m);
                });

                try
                {
                    var rows = await Task.Run(() => DiskBenchmark.RunOnDrive(drv.Letter, sz.Bytes, passes, progressBridge, ct), ct);
                    BenchResults = new ObservableCollection<BenchRow>(rows);
                    _lastBenchLabel = drv.Letter + " (" + sz.Label + ", " + passes + " pass" + (passes > 1 ? "es" : "") + ")";
                    BenchSummary = "Completed on " + drv.Letter + " (" + sz.Label + ", " + passes + " pass" + (passes > 1 ? "es" : "") + "). Temporary file deleted.";
                    Status = BenchSummary;
                }
                catch (OperationCanceledException)
                {
                    BenchSummary = "Benchmark stopped. Temporary file deleted.";
                    throw;
                }
                catch (Exception e)
                {
                    BenchSummary = "Benchmark failed: " + e.Message;
                    throw;
                }
                finally
                {
                    if (Main != null) Main.RefreshDrives();
                    ReloadBenchDrives();
                }
            });
        }

        void CopyBenchResults()
        {
            if (BenchResults.Count == 0 || SelectedSize == null) return;
            try
            {
                string txt = DiskBenchmark.FormatSummaryText(_lastBenchLabel, SelectedSize.Bytes, SelectedPasses, BenchResults.ToList());
                Clipboard.SetText(txt);
                Status = "Copied benchmark results to clipboard.";
            }
            catch (Exception e)
            {
                Log.Error("DiskBenchmark CopyResults", e);
                Status = "Clipboard copy failed: " + e.Message;
            }
        }
    }
}
