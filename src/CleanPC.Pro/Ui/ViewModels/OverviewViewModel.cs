using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace CleanPC.Pro.Ui
{
    /// <summary>Read-only drive capacity card rendered on the Storage Overview dashboard.</summary>
    public class DriveCard
    {
        public string Letter { get; set; }
        public string Label { get; set; }
        public string Title { get; set; }
        public long SizeBytes { get; set; }
        public long FreeBytes { get; set; }
        public long UsedBytes { get; set; }
        public double UsedPercent { get; set; }
        public double FreePercent { get; set; }
        public string FreeOfTotalText { get; set; }
        public string UsedPercentText { get; set; }
        public string UsedDetailText { get; set; }
        public string RiskText { get; set; }
        public string StatusLabel { get; set; }
        public bool IsSystemDrive { get; set; }
    }

    /// <summary>Read-only physical disk SMART health &amp; temperature summary card for the Storage Overview dashboard.</summary>
    public class DiskHealthSummaryCard
    {
        public int DeviceIndex { get; set; }
        public string Model { get; set; }
        public string DriveLetters { get; set; }
        public string MediaBusText { get; set; }
        public string HealthStatus { get; set; }
        public int? HealthPercent { get; set; }
        public string HealthPercentText { get; set; }
        public int? TemperatureC { get; set; }
        public string TemperatureText { get; set; }
        public string TemperatureRiskText { get; set; }
        public string RiskText { get; set; }
        public double HealthBarValue { get; set; }
        public string SmartSource { get; set; }
        public string PowerOnHoursText { get; set; }
        public string TotalHostWritesText { get; set; }
    }

    /// <summary>Storage Overview dashboard aggregating live read-only status from drives, cleanup, disk health, alerts, and history.</summary>
    public class OverviewViewModel : TabViewModel
    {
        const long BytesPerGB = 1L << 30;
        const long CriticalFreeBytes = 5L * BytesPerGB;
        const long LowFreeBytes = 10L * BytesPerGB;
        const long LargeJunkBytes = 5L * BytesPerGB;

        readonly HashSet<DriveEntry> _hookedDrives = new HashSet<DriveEntry>();
        readonly HashSet<Target> _hookedTargets = new HashSet<Target>();
        DispatcherTimer _debounceTimer;
        bool _pendingReloadHistory;
        bool _wasCleanupBusy;
        bool _historyLoaded;
        long _totalFreedAllTime;
        int _cleanRunsCount;

        ObservableCollection<DriveCard> _driveCards = new ObservableCollection<DriveCard>();
        public ObservableCollection<DriveCard> DriveCards
        {
            get { return _driveCards; }
            private set { if (Set(ref _driveCards, value)) Raise("HasDriveCards"); }
        }
        public bool HasDriveCards { get { return _driveCards != null && _driveCards.Count > 0; } }

        ObservableCollection<DiskHealthSummaryCard> _diskHealthCards = new ObservableCollection<DiskHealthSummaryCard>();
        public ObservableCollection<DiskHealthSummaryCard> DiskHealthCards
        {
            get { return _diskHealthCards; }
            private set { if (Set(ref _diskHealthCards, value)) Raise("HasDiskHealthCards"); }
        }
        public bool HasDiskHealthCards { get { return _diskHealthCards != null && _diskHealthCards.Count > 0; } }

        int _healthScore = 100;
        public int HealthScore { get { return _healthScore; } private set { Set(ref _healthScore, value); } }

        string _healthScoreLabel = "Healthy";
        public string HealthScoreLabel { get { return _healthScoreLabel; } private set { Set(ref _healthScoreLabel, value); } }

        string _riskText = "Safe";
        public string RiskText { get { return _riskText; } private set { Set(ref _riskText, value); } }

        string _statusSummary = "Checking drives and cleanup status...";
        public string StatusSummary { get { return _statusSummary; } private set { Set(ref _statusSummary, value); } }

        string _reclaimableSafeText = "Not scanned yet";
        public string ReclaimableSafeText { get { return _reclaimableSafeText; } private set { Set(ref _reclaimableSafeText, value); } }

        string _reclaimableSafeSizeText = "—";
        public string ReclaimableSafeSizeText { get { return _reclaimableSafeSizeText; } private set { Set(ref _reclaimableSafeSizeText, value); } }

        string _reclaimableSafeDetailText = "Run a cleanup scan to measure safe caches.";
        public string ReclaimableSafeDetailText { get { return _reclaimableSafeDetailText; } private set { Set(ref _reclaimableSafeDetailText, value); } }

        string _totalFreedAllTimeText = "0 B";
        public string TotalFreedAllTimeText { get { return _totalFreedAllTimeText; } private set { Set(ref _totalFreedAllTimeText, value); } }

        string _totalFreedDetailText = "No cleanups recorded yet.";
        public string TotalFreedDetailText { get { return _totalFreedDetailText; } private set { Set(ref _totalFreedDetailText, value); } }

        string _driveCountText = "0";
        public string DriveCountText { get { return _driveCountText; } private set { Set(ref _driveCountText, value); } }

        string _totalFreeSummaryText = "—";
        public string TotalFreeSummaryText { get { return _totalFreeSummaryText; } private set { Set(ref _totalFreeSummaryText, value); } }

        string _diskHealthSectionSummary = "No physical disk scan run yet.";
        public string DiskHealthSectionSummary { get { return _diskHealthSectionSummary; } private set { Set(ref _diskHealthSectionSummary, value); } }

        string _alertBannerText = "";
        public string AlertBannerText
        {
            get { return _alertBannerText; }
            private set { if (Set(ref _alertBannerText, value ?? "")) Raise("HasAlertBanner"); }
        }
        public bool HasAlertBanner { get { return _alertBannerText.Length > 0; } }

        string _quickSafeCleanTooltip = "Open Cleanup and run a Safe cache scan or clean Safe items after confirmation.";
        public string QuickSafeCleanTooltip { get { return _quickSafeCleanTooltip; } private set { Set(ref _quickSafeCleanTooltip, value); } }

        bool _isDiskHealthBusy;
        public bool IsDiskHealthBusy { get { return _isDiskHealthBusy; } private set { Set(ref _isDiskHealthBusy, value); } }

        bool _isCleanupBusy;
        public bool IsCleanupBusy { get { return _isCleanupBusy; } private set { Set(ref _isCleanupBusy, value); } }

        public RelayCommand RefreshCommand { get; private set; }
        public RelayCommand QuickSafeCleanCommand { get; private set; }
        public RelayCommand ScanDiskHealthCommand { get; private set; }
        public RelayCommand OpenCleanupCommand { get; private set; }
        public RelayCommand OpenAnalyzerCommand { get; private set; }
        public RelayCommand OpenGrowthCommand { get; private set; }
        public RelayCommand OpenDiskHealthCommand { get; private set; }
        public RelayCommand OpenSystemStorageCommand { get; private set; }
        public RelayCommand OpenAppsCommand { get; private set; }
        public RelayCommand OpenRelocatorCommand { get; private set; }

        public OverviewViewModel(MainViewModel main) : base(main)
        {
            RefreshCommand = new RelayCommand(ExecuteRefresh);
            QuickSafeCleanCommand = new RelayCommand(ExecuteQuickSafeClean);
            ScanDiskHealthCommand = new RelayCommand(
                () => { if (Main != null && Main.DiskHealth != null && Main.DiskHealth.IsIdle) Main.DiskHealth.RefreshCommand.Execute(null); },
                () => Main != null && Main.DiskHealth != null && Main.DiskHealth.IsIdle);
            OpenCleanupCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("cleanup"); });
            OpenAnalyzerCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("analyzer"); });
            OpenGrowthCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("growth"); });
            OpenDiskHealthCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("diskhealth"); });
            OpenSystemStorageCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("sysstorage"); });
            OpenAppsCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("apps"); });
            OpenRelocatorCommand = new RelayCommand(() => { if (Main != null) Main.Navigate("relocator"); });

            HookSources();
            RefreshSnapshot();
        }

        void HookSources()
        {
            if (Main == null) return;
            Main.PropertyChanged += OnMainPropertyChanged;

            if (Main.Drives != null)
            {
                Main.Drives.CollectionChanged += OnDrivesCollectionChanged;
                HookDriveEntries();
            }

            if (Main.Cleanup != null)
            {
                _wasCleanupBusy = Main.Cleanup.IsBusy;
                Main.Cleanup.PropertyChanged += OnCleanupPropertyChanged;
                if (Main.Cleanup.Targets != null)
                {
                    Main.Cleanup.Targets.CollectionChanged += OnTargetsCollectionChanged;
                    HookTargetEntries();
                }
            }

            if (Main.DiskHealth != null)
            {
                Main.DiskHealth.PropertyChanged += OnDiskHealthPropertyChanged;
            }
        }

        void HookDriveEntries()
        {
            if (Main == null || Main.Drives == null) return;
            foreach (var d in Main.Drives)
            {
                if (d != null && _hookedDrives.Add(d))
                    d.PropertyChanged += OnDriveEntryPropertyChanged;
            }
        }

        void HookTargetEntries()
        {
            if (Main == null || Main.Cleanup == null || Main.Cleanup.Targets == null) return;
            foreach (var t in Main.Cleanup.Targets)
            {
                if (t != null && _hookedTargets.Add(t))
                    t.PropertyChanged += OnTargetPropertyChanged;
            }
        }

        void OnMainPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "LowSpaceBanner" || e.PropertyName == "SpaceDropBanner")
                QueueSnapshot(false);
        }

        void OnDrivesCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            HookDriveEntries();
            QueueSnapshot(false);
        }

        void OnDriveEntryPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Text")
                QueueSnapshot(false);
        }

        void OnCleanupPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsBusy")
            {
                bool busy = Main != null && Main.Cleanup != null && Main.Cleanup.IsBusy;
                bool finished = _wasCleanupBusy && !busy;
                _wasCleanupBusy = busy;
                QueueSnapshot(finished);
            }
            else if (e.PropertyName == "TotalText")
            {
                QueueSnapshot(false);
            }
        }

        void OnTargetsCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
                _hookedTargets.Clear();
            HookTargetEntries();
            QueueSnapshot(false);
        }

        void OnTargetPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Size")
                QueueSnapshot(false);
        }

        void OnDiskHealthPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Disks" || e.PropertyName == "HealthSummary" || e.PropertyName == "IsBusy")
                QueueSnapshot(false);
        }

        void QueueSnapshot(bool reloadHistory)
        {
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(() => QueueSnapshot(reloadHistory)));
                return;
            }
            if (reloadHistory) _pendingReloadHistory = true;
            if (_debounceTimer == null)
            {
                _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _debounceTimer.Tick += (s, e) =>
                {
                    _debounceTimer.Stop();
                    bool reload = _pendingReloadHistory;
                    _pendingReloadHistory = false;
                    UpdateSnapshot(reload);
                };
            }
            if (!_debounceTimer.IsEnabled) _debounceTimer.Start();
        }

        /// <summary>Lightweight UI refresh called when the view is loaded or needs fresh history/metrics.</summary>
        public void RefreshSnapshot()
        {
            QueueSnapshot(true);
        }

        void ExecuteRefresh()
        {
            if (Main == null) return;
            Main.RefreshDrives();
            UpdateSnapshot(true);
            if (Main.DiskHealth != null && Main.DiskHealth.Disks.Count == 0 && Main.DiskHealth.IsIdle)
                Main.DiskHealth.RefreshCommand.Execute(null);
            Status = "Overview refreshed.";
        }

        void ExecuteQuickSafeClean()
        {
            if (Main == null || Main.Cleanup == null) return;
            Main.Navigate("cleanup");

            if (Main.Cleanup.IsBusy) return;

            if (Main.Cleanup.Targets.Count == 0)
            {
                var scanTask = Main.Cleanup.ScanAsync();
                return;
            }

            var safeTargets = Main.Cleanup.Targets.Where(t => t != null && t.Risk == Risk.Safe && t.Size > 0).ToList();
            if (safeTargets.Count == 0)
            {
                Dialogs.Info("Nothing safe to clean", "No Safe cleanup targets have pending data right now. Click Scan on the Cleanup page to re-check or review Optional items.");
                return;
            }

            long safeBytes = safeTargets.Sum(t => t.Size);
            string msg = string.Format(
                "Clean {0} Safe item(s) totaling about {1}?\n\nOnly Safe, regenerable caches will be cleaned (Optional and RISKY items stay unticked).\n\nContinue?",
                safeTargets.Count,
                Fmt.Size(safeBytes));

            if (!Dialogs.Confirm("Quick Safe Clean", msg, "Clean " + Fmt.Size(safeBytes), "Cancel"))
                return;

            foreach (var t in Main.Cleanup.Targets)
                t.IsChecked = t.Risk == Risk.Safe && t.Size > 0;
            Main.Cleanup.UpdateTotals();

            if (Main.Cleanup.CleanCommand.CanExecute(null))
                Main.Cleanup.CleanCommand.Execute(null);
        }

        void ReloadHistory()
        {
            try
            {
                var records = CleanHistory.All();
                _totalFreedAllTime = records.Where(r => r != null && r.Freed > 0).Sum(r => r.Freed);
                _cleanRunsCount = records.Count;
                _historyLoaded = true;
            }
            catch (Exception e)
            {
                Log.Error("OverviewViewModel history", e);
            }
        }

        void UpdateSnapshot(bool reloadHistory)
        {
            if (Main == null) return;
            if (reloadHistory || !_historyLoaded) ReloadHistory();

            IsCleanupBusy = Main.Cleanup != null && Main.Cleanup.IsBusy;
            IsDiskHealthBusy = Main.DiskHealth != null && Main.DiskHealth.IsBusy;

            int score = 100;
            bool anyLowSpace = false;
            bool anyCriticalSpace = false;
            bool anyDiskIssue = false;
            bool anyHighTemp = false;
            var notes = new List<string>();

            // 1. Fixed drives
            var driveCards = new ObservableCollection<DriveCard>();
            long totalFree = 0;
            long totalSize = 0;
            string sysDrive = AppInfo.SystemDrive ?? "C:";

            if (Main.Drives != null)
            {
                foreach (var d in Main.Drives)
                {
                    if (d == null) continue;
                    long size = d.Size > 0 ? d.Size : 0;
                    long free = d.Free >= 0 ? d.Free : 0;
                    if (free > size && size > 0) free = size;
                    long used = size > free ? size - free : 0;
                    double usedPct = size > 0 ? Math.Max(0.0, Math.Min(100.0, used * 100.0 / size)) : 0.0;
                    double freePct = size > 0 ? Math.Max(0.0, Math.Min(100.0, free * 100.0 / size)) : 0.0;

                    totalFree += free;
                    totalSize += size;

                    string risk = "Safe";
                    string label = "Healthy";
                    if (d.Free >= 0 && d.Free < CriticalFreeBytes)
                    {
                        score -= 25;
                        anyLowSpace = true;
                        anyCriticalSpace = true;
                        risk = "RISKY";
                        label = "Critical";
                        notes.Add(d.Letter + " has only " + Fmt.Size(d.Free) + " free");
                    }
                    else if (d.Free >= 0 && d.Free < LowFreeBytes)
                    {
                        score -= 12;
                        anyLowSpace = true;
                        risk = "Optional";
                        label = "Low Space";
                        notes.Add(d.Letter + " is low (" + Fmt.Size(d.Free) + " free)");
                    }
                    else if (size > 0 && freePct < 10.0)
                    {
                        risk = "Optional";
                        label = "Low %";
                    }

                    string title = string.IsNullOrWhiteSpace(d.Label) ? d.Letter : d.Letter + "  " + d.Label;
                    bool isSys = string.Equals(d.Letter, sysDrive, StringComparison.OrdinalIgnoreCase);

                    driveCards.Add(new DriveCard
                    {
                        Letter = d.Letter ?? "",
                        Label = d.Label ?? "",
                        Title = title,
                        SizeBytes = size,
                        FreeBytes = free,
                        UsedBytes = used,
                        UsedPercent = usedPct,
                        FreePercent = freePct,
                        FreeOfTotalText = size > 0 ? Fmt.Size(free) + " free of " + Fmt.Size(size) : "Capacity unavailable",
                        UsedPercentText = size > 0 ? string.Format("{0:0}% used", usedPct) : "—",
                        UsedDetailText = size > 0 ? Fmt.Size(used) + " used" : "",
                        RiskText = risk,
                        StatusLabel = label,
                        IsSystemDrive = isSys
                    });
                }
            }

            DriveCards = driveCards;
            DriveCountText = driveCards.Count.ToString();
            TotalFreeSummaryText = totalSize > 0
                ? Fmt.Size(totalFree) + " free of " + Fmt.Size(totalSize)
                : "No fixed drives detected";

            // 2. Physical disk SMART health & temperature
            var diskCards = new ObservableCollection<DiskHealthSummaryCard>();
            if (Main.DiskHealth != null && Main.DiskHealth.Disks != null)
            {
                foreach (var disk in Main.DiskHealth.Disks)
                {
                    if (disk == null) continue;
                    bool badHealth = (disk.HealthPercent.HasValue && disk.HealthPercent.Value < 70)
                        || string.Equals(disk.HealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase);
                    bool warnHealth = !badHealth && ((disk.HealthPercent.HasValue && disk.HealthPercent.Value < 85)
                        || string.Equals(disk.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase));

                    string diskTag = !string.IsNullOrWhiteSpace(disk.DriveLetters) && disk.DriveLetters != "—"
                        ? disk.DriveLetters
                        : (string.IsNullOrWhiteSpace(disk.Model) ? "Disk " + disk.DeviceIndex : disk.Model);

                    if (badHealth)
                    {
                        score -= 30;
                        anyDiskIssue = true;
                        notes.Add(diskTag + " health " + (disk.HealthPercent.HasValue ? disk.HealthPercent.Value + "%" : disk.HealthStatus));
                    }
                    else if (warnHealth)
                    {
                        score -= 15;
                        anyDiskIssue = true;
                        notes.Add(diskTag + " health " + (disk.HealthPercent.HasValue ? disk.HealthPercent.Value + "%" : disk.HealthStatus));
                    }

                    string tempRisk = "Info";
                    if (disk.TemperatureC.HasValue)
                    {
                        int tc = disk.TemperatureC.Value;
                        if (tc >= 65)
                        {
                            score -= 20;
                            anyHighTemp = true;
                            tempRisk = "RISKY";
                            notes.Add(diskTag + " hot (" + tc + " °C)");
                        }
                        else if (tc >= 55)
                        {
                            score -= 10;
                            anyHighTemp = true;
                            tempRisk = "Optional";
                            notes.Add(diskTag + " warm (" + tc + " °C)");
                        }
                        else
                        {
                            tempRisk = "Safe";
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(disk.TemperatureRiskText))
                    {
                        tempRisk = disk.TemperatureRiskText;
                    }

                    string cardRisk = "Info";
                    if (badHealth || (disk.TemperatureC.HasValue && disk.TemperatureC.Value >= 65))
                        cardRisk = "RISKY";
                    else if (warnHealth || (disk.TemperatureC.HasValue && disk.TemperatureC.Value >= 55))
                        cardRisk = "Optional";
                    else if (string.Equals(disk.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase) || disk.HealthPercent.HasValue)
                        cardRisk = "Safe";

                    double barVal = 0.0;
                    if (disk.HealthPercent.HasValue)
                        barVal = Math.Max(0.0, Math.Min(100.0, disk.HealthPercent.Value));
                    else if (string.Equals(disk.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase))
                        barVal = 100.0;
                    else if (string.Equals(disk.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase))
                        barVal = 50.0;
                    else if (string.Equals(disk.HealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase))
                        barVal = 15.0;

                    diskCards.Add(new DiskHealthSummaryCard
                    {
                        DeviceIndex = disk.DeviceIndex,
                        Model = string.IsNullOrWhiteSpace(disk.Model) ? "Physical Disk " + disk.DeviceIndex : disk.Model,
                        DriveLetters = string.IsNullOrWhiteSpace(disk.DriveLetters) ? "—" : disk.DriveLetters,
                        MediaBusText = string.IsNullOrWhiteSpace(disk.MediaBusText) ? "Unknown" : disk.MediaBusText,
                        HealthStatus = string.IsNullOrWhiteSpace(disk.HealthStatus) ? "Unknown" : disk.HealthStatus,
                        HealthPercent = disk.HealthPercent,
                        HealthPercentText = string.IsNullOrWhiteSpace(disk.HealthPercentText) ? "Unknown" : disk.HealthPercentText,
                        TemperatureC = disk.TemperatureC,
                        TemperatureText = disk.TemperatureC.HasValue ? disk.TemperatureC.Value + " °C" : "—",
                        TemperatureRiskText = tempRisk,
                        RiskText = cardRisk,
                        HealthBarValue = barVal,
                        SmartSource = string.IsNullOrWhiteSpace(disk.SmartSource) ? "Basic Inventory" : disk.SmartSource,
                        PowerOnHoursText = string.IsNullOrWhiteSpace(disk.PowerOnHoursText) ? "—" : disk.PowerOnHoursText,
                        TotalHostWritesText = string.IsNullOrWhiteSpace(disk.TotalHostWritesText) ? "—" : disk.TotalHostWritesText
                    });
                }
            }

            DiskHealthCards = diskCards;
            if (IsDiskHealthBusy)
                DiskHealthSectionSummary = "Scanning physical drives and SMART telemetry...";
            else if (diskCards.Count == 0)
                DiskHealthSectionSummary = "Not scanned yet — run a read-only SMART check to see drive wear and temperature.";
            else
                DiskHealthSectionSummary = string.Format(
                    "{0} physical drive(s): {1} healthy, {2} warning/hot, {3} critical.",
                    diskCards.Count,
                    diskCards.Count(c => c.RiskText == "Safe"),
                    diskCards.Count(c => c.RiskText == "Optional"),
                    diskCards.Count(c => c.RiskText == "RISKY"));

            // 3. Reclaimable Safe-preset junk
            int totalTargets = Main.Cleanup != null && Main.Cleanup.Targets != null ? Main.Cleanup.Targets.Count : 0;
            var safeTargets = Main.Cleanup != null && Main.Cleanup.Targets != null
                ? Main.Cleanup.Targets.Where(t => t != null && t.Risk == Risk.Safe && t.Size > 0).ToList()
                : new List<Target>();
            long safeBytes = safeTargets.Sum(t => t.Size);
            int safeCount = safeTargets.Count;

            if (IsCleanupBusy && totalTargets == 0)
            {
                ReclaimableSafeText = "Scanning...";
                ReclaimableSafeSizeText = "...";
                ReclaimableSafeDetailText = "Measuring regenerable caches now.";
                QuickSafeCleanTooltip = "A cleanup scan is currently running — click to view progress.";
            }
            else if (totalTargets == 0)
            {
                ReclaimableSafeText = "Not scanned yet";
                ReclaimableSafeSizeText = "—";
                ReclaimableSafeDetailText = "Click Quick Safe Clean to scan caches.";
                QuickSafeCleanTooltip = "Opens Cleanup and starts a cache scan.";
            }
            else if (safeBytes <= 0)
            {
                ReclaimableSafeText = "0 B (nothing safe waiting)";
                ReclaimableSafeSizeText = "0 B";
                ReclaimableSafeDetailText = "No Safe cache items currently waiting.";
                QuickSafeCleanTooltip = "Opens Cleanup — no Safe items currently have pending data.";
            }
            else
            {
                ReclaimableSafeText = Fmt.Size(safeBytes) + " (" + safeCount + (safeCount == 1 ? " safe item)" : " safe items)");
                ReclaimableSafeSizeText = Fmt.Size(safeBytes);
                ReclaimableSafeDetailText = safeCount + (safeCount == 1 ? " Safe cache item ready" : " Safe cache items ready");
                QuickSafeCleanTooltip = "Confirm and clean " + safeCount + " Safe cache item(s) totaling about " + Fmt.Size(safeBytes) + ".";
                if (safeBytes > LargeJunkBytes)
                {
                    score -= 10;
                    notes.Add(Fmt.Size(safeBytes) + " of Safe cache can be reclaimed");
                }
            }

            // 4. All-time freed history
            TotalFreedAllTimeText = Fmt.Size(_totalFreedAllTime);
            TotalFreedDetailText = _cleanRunsCount == 0
                ? "No cleanups recorded yet."
                : _cleanRunsCount + (_cleanRunsCount == 1 ? " cleanup run recorded" : " cleanup runs recorded");

            // 5. Alert banner (low space + space drop)
            var alerts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Main.LowSpaceBanner)) alerts.Add(Main.LowSpaceBanner.Trim());
            if (!string.IsNullOrWhiteSpace(Main.SpaceDropBanner)) alerts.Add(Main.SpaceDropBanner.Trim());
            AlertBannerText = string.Join("  ", alerts);

            // 6. Clamp score & derive status label / badge risk
            if (score < 0) score = 0;
            if (score > 100) score = 100;
            HealthScore = score;

            if (anyCriticalSpace || score < 60)
                RiskText = "RISKY";
            else if (score < 85 || anyLowSpace || anyDiskIssue || anyHighTemp)
                RiskText = "Optional";
            else
                RiskText = "Safe";

            if (anyLowSpace)
                HealthScoreLabel = "Low Space";
            else if (score < 85 || anyDiskIssue || anyHighTemp)
                HealthScoreLabel = "Needs Attention";
            else
                HealthScoreLabel = "Healthy";

            if (notes.Count > 0)
            {
                StatusSummary = string.Join("  •  ", notes) + ".";
            }
            else if (diskCards.Count == 0)
            {
                StatusSummary = driveCards.Count + " fixed drive(s) checked with healthy free space. Run a Disk Health scan to include SSD/HDD wear and temperature.";
            }
            else
            {
                StatusSummary = "All " + driveCards.Count + " fixed drive(s) and " + diskCards.Count + " physical disk(s) look healthy with normal temperatures and free space.";
            }
        }
    }
}
