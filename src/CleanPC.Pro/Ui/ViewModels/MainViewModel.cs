using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace CleanPC.Pro.Ui
{
    /// <summary>Base for every tab/page: one cancellable background job at a time, progress text, error capture (never crashes the app).</summary>
    public abstract class TabViewModel : ObservableObject
    {
        protected readonly MainViewModel Main;
        CancellationTokenSource _cts;
        protected TabViewModel(MainViewModel main) { Main = main; }

        bool _busy; public bool IsBusy { get { return _busy; } private set { if (Set(ref _busy, value)) { Raise("IsIdle"); Main.NotifyBusy(); } } }
        public bool IsIdle { get { return !_busy; } }
        string _status = ""; public string Status { get { return _status; } set { if (Set(ref _status, value) && Main != null) Main.Status = value; } }

        public void Cancel() { var c = _cts; if (c != null) { try { c.Cancel(); } catch { } } }

        protected async Task RunAsync(string startMsg, Func<CancellationToken, IProgress<string>, Task> work)
        {
            if (_busy) return;
            IsBusy = true;
            _cts = new CancellationTokenSource();
            Status = startMsg; Main.Status = startMsg;
            var prog = new Progress<string>(m => { Status = m; Main.Status = m; });
            try { await work(_cts.Token, prog); }
            catch (OperationCanceledException) { Status = "Stopped."; Main.Status = "Stopped."; }
            catch (Exception e)
            {
                Log.Error(GetType().Name, e);
                Status = "Failed: " + e.Message; Main.Status = Status;
                Main.ShowError(GetType().Name.Replace("ViewModel", "") + ": " + e.Message);
            }
            finally { var c = _cts; _cts = null; IsBusy = false; if (c != null) c.Dispose(); }
        }
    }

    public class NavItem : ObservableObject
    {
        public string Id { get; set; }
        public int LegacyIndex { get; set; }
        public string Group { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string IconKey { get; set; }
        public bool ShowDriveBar { get; set; }
        public bool CanHide { get; set; }
        public TabViewModel ViewModel { get; set; }
        public Func<bool> IsBusyFn { get; set; }
        public Func<string> BadgeFn { get; set; }

        bool _isBusy;
        public bool IsBusy { get { return _isBusy; } set { Set(ref _isBusy, value); } }
        string _badge = "";
        public string Badge { get { return _badge; } set { if (Set(ref _badge, value ?? "")) { Raise("HasBadge"); Raise("TooltipText"); } } }
        public bool HasBadge { get { return _badge.Length > 0; } }
        public string TooltipText { get { return Title + (HasBadge ? " (" + Badge + ")" : "") + (string.IsNullOrEmpty(Description) ? "" : "\n" + Description); } }
        bool _isGroupFirst;
        public bool IsGroupFirst { get { return _isGroupFirst; } set { Set(ref _isGroupFirst, value); } }
        bool _isFirstOverall;
        public bool IsFirstOverall { get { return _isFirstOverall; } set { Set(ref _isFirstOverall, value); } }
        public void Refresh()
        {
            IsBusy = IsBusyFn != null && IsBusyFn();
            Badge = BadgeFn != null ? (BadgeFn() ?? "") : "";
        }
    }

    public class MainViewModel : ObservableObject
    {
        public ObservableCollection<DriveEntry> Drives { get; private set; }
        public OverviewViewModel Overview { get; private set; }
        public CleanupViewModel Cleanup { get; private set; }
        public GrowthViewModel Growth { get; private set; }
        public LargeFilesViewModel Large { get; private set; }
        public DuplicatesViewModel Dups { get; private set; }
        public DevProjectsViewModel Dev { get; private set; }
        public RelocatorViewModel Relocator { get; private set; }
        public StartupViewModel Startup { get; private set; }
        public AppsViewModel Apps { get; private set; }
        public InstallMonitorViewModel Monitor { get; private set; }
        public RegistryViewModel Registry { get; private set; }
        public SpaceViewModel Space { get; private set; }
        public DiskHealthViewModel DiskHealth { get; private set; }
        public DiskAnalyzerViewModel DiskAnalyzer { get; private set; }
        public SystemStorageViewModel SystemStorage { get; private set; }
        public SecurityViewModel Security { get; private set; }
        public ReportViewModel Report { get; private set; }
        public ProfilesViewModel Profiles { get; private set; }
        public SettingsViewModel Settings { get; private set; }
        public LockedViewModel Locks { get; private set; }
        public OwnersViewModel Owners { get; private set; }
        readonly List<TabViewModel> _tabs = new List<TabViewModel>();

        public List<NavItem> AllNavItems { get; private set; } = new List<NavItem>();
        public ObservableCollection<NavItem> VisibleNavItems { get; private set; } = new ObservableCollection<NavItem>();

        NavItem _selectedNav;
        public NavItem SelectedNav
        {
            get { return _selectedNav; }
            set
            {
                if (Set(ref _selectedNav, value))
                {
                    Raise("ShowDriveBar");
                    Raise("CurrentTitle");
                    if (NavChanged != null) NavChanged(value);
                    if (value != null && value.Id == "apps" && Apps != null && Apps.Apps.Count == 0 && Apps.IsIdle)
                        Apps.ScanAllCommand.Execute(null);
                    else if (value != null && value.Id == "startup" && Startup != null && Startup.Rows.Count == 0 && Startup.IsIdle)
                        Startup.RefreshCommand.Execute(null);
                    else if (value != null && value.Id == "diskhealth" && DiskHealth != null && DiskHealth.Disks.Count == 0 && DiskHealth.IsIdle)
                        DiskHealth.RefreshCommand.Execute(null);
                }
            }
        }
        public Action<NavItem> NavChanged { get; set; }
        public bool ShowDriveBar { get { return _selectedNav == null || _selectedNav.ShowDriveBar; } }
        public string CurrentTitle { get { return _selectedNav != null ? _selectedNav.Title : AppInfo.Name; } }

        string _navFilter = "";
        public string NavFilter { get { return _navFilter; } set { if (Set(ref _navFilter, value ?? "")) RebuildVisibleNav(); } }

        bool _sidebarCollapsed;
        public bool SidebarCollapsed
        {
            get { return _sidebarCollapsed; }
            set { if (Set(ref _sidebarCollapsed, value)) { Raise("SidebarWidth"); Raise("SidebarLabelVisibility"); Raise("ExpandVisibility"); } }
        }
        public GridLength SidebarWidth { get { return new GridLength(_sidebarCollapsed ? 64 : 232); } }
        public Visibility SidebarLabelVisibility { get { return _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility ExpandVisibility { get { return _sidebarCollapsed ? Visibility.Visible : Visibility.Collapsed; } }

        public string AppTitle { get { return AppInfo.Name; } }
        public string VersionText { get { return "v" + AppInfo.InformationalVersion; } }
        public bool IsAdmin { get { return AppInfo.IsAdmin; } }
        public string AdminText { get { return AppInfo.IsAdmin ? "Administrator" : "Not elevated - Windows\\Temp, Windows Update cache and shadow copies are skipped"; } }

        string _status = "Ready."; public string Status { get { return _status; } set { Set(ref _status, value); } }
        string _lowSpace = ""; public string LowSpaceBanner { get { return _lowSpace; } private set { if (Set(ref _lowSpace, value)) Raise("HasLowSpace"); } }
        public bool HasLowSpace { get { return _lowSpace.Length > 0; } }
        string _drop = ""; public string SpaceDropBanner { get { return _drop; } private set { if (Set(ref _drop, value)) Raise("HasSpaceDrop"); } }
        public bool HasSpaceDrop { get { return _drop.Length > 0; } }
        string _err = ""; public string ErrorBanner { get { return _err; } private set { if (Set(ref _err, value)) Raise("HasError"); } }
        public bool HasError { get { return _err.Length > 0; } }
        public bool AnyBusy { get { return _tabs.Any(t => t.IsBusy); } }
        public bool AllIdle { get { return !AnyBusy; } }

        public RelayCommand RescanCommand { get; private set; }
        public RelayCommand StopCommand { get; private set; }
        public RelayCommand DismissErrorCommand { get; private set; }
        public RelayCommand DismissDropCommand { get; private set; }
        public RelayCommand UpdatesCommand { get; private set; }
        public RelayCommand ToggleSidebarCommand { get; private set; }
        public RelayCommand SeeWhatGrewCommand { get; private set; }

        bool _all;
        public bool AllDrives
        {
            get { return _all; }
            set { if (Set(ref _all, value)) { _suppress = true; foreach (var d in Drives) d.IsSelected = value; _suppress = false; UpdateLowSpace(); } }
        }
        bool _suppress;

        public MainViewModel()
        {
            Drives = new ObservableCollection<DriveEntry>(Drives_Fixed());
            foreach (var d in Drives)
            {
                d.IsSelected = d.Letter == AppInfo.SystemDrive;
                d.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != "IsSelected" || _suppress) return;
                    _suppress = true; _all = Drives.All(x => x.IsSelected); Raise("AllDrives"); _suppress = false;
                    UpdateLowSpace();
                };
            }
            if (!Drives.Any(d => d.IsSelected) && Drives.Count > 0) Drives[0].IsSelected = true;

            Cleanup = new CleanupViewModel(this);
            Growth = new GrowthViewModel(this, path => { Navigate("relocator"); if (Relocator.Items.Count == 0 && Relocator.IsIdle) Relocator.ScanCommand.Execute(null); });
            Large = new LargeFilesViewModel(this);
            Dups = new DuplicatesViewModel(this);
            Dev = new DevProjectsViewModel(this);
            Relocator = new RelocatorViewModel(this);
            Startup = new StartupViewModel(this);
            Apps = new AppsViewModel(this);
            Monitor = new InstallMonitorViewModel(this);
            Registry = new RegistryViewModel(this);
            Space = new SpaceViewModel(this);
            DiskHealth = new DiskHealthViewModel(this);
            DiskAnalyzer = new DiskAnalyzerViewModel(this);
            SystemStorage = new SystemStorageViewModel(this);
            Security = new SecurityViewModel(this);
            Report = new ReportViewModel(this);
            Profiles = new ProfilesViewModel(this);
            Settings = new SettingsViewModel(this);
            Locks = new LockedViewModel(this);
            Owners = new OwnersViewModel(this);
            Overview = new OverviewViewModel(this);

            _tabs.AddRange(new TabViewModel[] { Overview, Cleanup, Growth, Large, Dups, Dev, Relocator, Startup, Apps, Monitor, Registry, Space, DiskHealth, DiskAnalyzer, SystemStorage, Security, Report, Profiles, Settings, Locks, Owners });
            InitNavigation();

            _sidebarCollapsed = CleanPC.Pro.Settings.Current.SidebarCollapsed;
            Settings.ModulesChanged = RebuildVisibleNav;
            Settings.SidebarCollapsedChanged = c => SidebarCollapsed = c;
            Report.PropertyChanged += (s, e) => { if (e.PropertyName == "Title") RefreshNavBadges(); };
            Profiles.PropertyChanged += (s, e) => { if (e.PropertyName == "Title") RefreshNavBadges(); };
            Locks.PropertyChanged += (s, e) => RefreshNavBadges();
            Cleanup.Targets.CollectionChanged += (s, e) => RefreshNavBadges();

            RescanCommand = new RelayCommand(() => { Navigate("cleanup"); var t = Cleanup.ScanAsync(); }, () => AllIdle);
            StopCommand = new RelayCommand(() => { foreach (var t in _tabs) t.Cancel(); Status = "Stopping..."; });
            DismissErrorCommand = new RelayCommand(() => ErrorBanner = "");
            DismissDropCommand = new RelayCommand(() => SpaceDropBanner = "");
            UpdatesCommand = new RelayCommand(() => { var w = new UpdateWindow { Owner = Application.Current.MainWindow }; w.ShowDialog(); });
            ToggleSidebarCommand = new RelayCommand(() => { SidebarCollapsed = !SidebarCollapsed; var s = CleanPC.Pro.Settings.Current; s.SidebarCollapsed = SidebarCollapsed; s.Save(); });
            SeeWhatGrewCommand = new RelayCommand(() => { Navigate("growth"); var t = Growth.RunQuickDropAnalysisAsync(); });
            RelayCommand.ShowErrorHook = e => ShowError(e.Message);
            UpdateLowSpace();
        }

        void InitNavigation()
        {
            AllNavItems = new List<NavItem>
            {
                new NavItem { Id = "overview",  LegacyIndex = 19, Group = "Clean & Monitor",   Title = "Storage Overview",     Description = "Health score, drive bars, SSD temps & quick safe clean", IconKey = "IconHome",       ShowDriveBar = false, CanHide = true,  ViewModel = Overview,  IsBusyFn = () => Overview.IsBusy },
                new NavItem { Id = "cleanup",   LegacyIndex = 0,  Group = "Clean & Monitor",   Title = "Cleanup",              Description = "Regenerable caches, updaters, dev bloat & locked files", IconKey = "IconClean",      ShowDriveBar = true,  CanHide = false, ViewModel = Cleanup,   IsBusyFn = () => Cleanup.IsBusy || Locks.IsBusy, BadgeFn = () => Locks.LockedCount > 0 ? Locks.LockedCount + "!" : (Cleanup.Targets.Count > 0 ? Cleanup.Targets.Count.ToString() : "") },
                new NavItem { Id = "growth",    LegacyIndex = 11, Group = "Clean & Monitor",   Title = "Space Growth",         Description = "What filled up your drive (24h/7d/30d & snapshot diffs)", IconKey = "IconGrowth",     ShowDriveBar = true,  CanHide = true,  ViewModel = Growth,    IsBusyFn = () => Growth.IsBusy },
                new NavItem { Id = "space",     LegacyIndex = 5,  Group = "Clean & Monitor",   Title = "Space History",        Description = "Free space chart across runs",                           IconKey = "IconHistory",    ShowDriveBar = false, CanHide = true,  ViewModel = Space,     IsBusyFn = () => Space.IsBusy },
                new NavItem { Id = "diskhealth",LegacyIndex = 16, Group = "Clean & Monitor",   Title = "Disk Health & Speed",  Description = "SSD/HDD SMART health, temperature, TBW & drive benchmark", IconKey = "IconDisk",     ShowDriveBar = false, CanHide = true,  ViewModel = DiskHealth,IsBusyFn = () => DiskHealth.IsBusy },
                new NavItem { Id = "analyzer",  LegacyIndex = 17, Group = "Clean & Monitor",   Title = "Disk Analyzer",        Description = "WizTree-style NTFS MFT scan, visual treemap & file search",IconKey = "IconTreemap",  ShowDriveBar = false, CanHide = true,  ViewModel = DiskAnalyzer,IsBusyFn = () => DiskAnalyzer.IsBusy },
                new NavItem { Id = "owners",    LegacyIndex = 9,  Group = "Clean & Monitor",   Title = "Who Is Using Space",   Description = "Running programs & likely AppData usage",                IconKey = "IconOwners",     ShowDriveBar = false, CanHide = true,  ViewModel = Owners,    IsBusyFn = () => Owners.IsBusy },

                new NavItem { Id = "startup",   LegacyIndex = 4,  Group = "Apps & Startup",    Title = "Startup Manager",      Description = "Reversible Run keys, startup folders & tasks",           IconKey = "IconStartup",    ShowDriveBar = false, CanHide = true,  ViewModel = Startup,   IsBusyFn = () => Startup.IsBusy },
                new NavItem { Id = "apps",      LegacyIndex = 13, Group = "Apps & Startup",    Title = "Apps & Leftovers",     Description = "Uninstaller, UWP/MSIX, browser checks & Hunter Mode",    IconKey = "IconApps",       ShowDriveBar = false, CanHide = true,  ViewModel = Apps,      IsBusyFn = () => Apps.IsBusy },
                new NavItem { Id = "monitor",   LegacyIndex = 14, Group = "Apps & Startup",    Title = "Install Monitor",      Description = "User-mode USN / snapshot install tracer & undo",         IconKey = "IconMonitor",    ShowDriveBar = false, CanHide = true,  ViewModel = Monitor,   IsBusyFn = () => Monitor.IsBusy },

                new NavItem { Id = "registry",  LegacyIndex = 15, Group = "System & Safety",   Title = "Registry & Tweaks",    Description = "4 safe registry rules, UX tweaks & .reg backup center",  IconKey = "IconRegistry",   ShowDriveBar = false, CanHide = true,  ViewModel = Registry,  IsBusyFn = () => Registry.IsBusy },
                new NavItem { Id = "sysstorage",LegacyIndex = 18, Group = "System & Safety",   Title = "System Storage",       Description = "Hibernation, shadows, CompactOS, VHDX, TRIM, drivers & empty dirs", IconKey = "IconSysStorage", ShowDriveBar = false, CanHide = true, ViewModel = SystemStorage, IsBusyFn = () => SystemStorage.IsBusy },
                new NavItem { Id = "security",  LegacyIndex = 6,  Group = "System & Safety",   Title = "Security Check",       Description = "Read-only heuristics, VirusTotal hash link & extensions",IconKey = "IconSecurity",   ShowDriveBar = false, CanHide = true,  ViewModel = Security,  IsBusyFn = () => Security.IsBusy },
                new NavItem { Id = "report",    LegacyIndex = 7,  Group = "System & Safety",   Title = "Report & Maintenance", Description = "Virtual disks, shadow copies, AI DBs, DISM & Cleanmgr",  IconKey = "IconReport",     ShowDriveBar = true,  CanHide = true,  ViewModel = Report,    IsBusyFn = () => Report.IsBusy, BadgeFn = () => Report.Items.Count > 0 ? Report.Items.Count.ToString() : "" },
                new NavItem { Id = "profiles",  LegacyIndex = 8,  Group = "System & Safety",   Title = "Other Profiles",       Description = "Opt-in removal of other Windows accounts",               IconKey = "IconProfiles",   ShowDriveBar = true,  CanHide = true,  ViewModel = Profiles,  IsBusyFn = () => Profiles.IsBusy, BadgeFn = () => Profiles.Rows.Count > 0 ? Profiles.Rows.Count.ToString() : "" },

                new NavItem { Id = "large",     LegacyIndex = 1,  Group = "Tools & Settings",  Title = "Large Files",          Description = "Top biggest files per drive (Recycle Bin only)",         IconKey = "IconLarge",      ShowDriveBar = true,  CanHide = true,  ViewModel = Large,     IsBusyFn = () => Large.IsBusy },
                new NavItem { Id = "dups",      LegacyIndex = 2,  Group = "Tools & Settings",  Title = "Duplicates",           Description = "SHA-256 duplicate finder (hardlink-aware, Recycle Bin)", IconKey = "IconDuplicates", ShowDriveBar = true,  CanHide = true,  ViewModel = Dups,      IsBusyFn = () => Dups.IsBusy },
                new NavItem { Id = "dev",       LegacyIndex = 3,  Group = "Tools & Settings",  Title = "Dev Projects",         Description = "Stale node_modules, target, .venv & build folders",      IconKey = "IconDev",        ShowDriveBar = true,  CanHide = true,  ViewModel = Dev,       IsBusyFn = () => Dev.IsBusy },
                new NavItem { Id = "relocator", LegacyIndex = 12, Group = "Tools & Settings",  Title = "Cache Relocator",      Description = "Move dev caches (pnpm, uv, bun, go, cargo) off C:",      IconKey = "IconRelocate",   ShowDriveBar = false, CanHide = true,  ViewModel = Relocator, IsBusyFn = () => Relocator.IsBusy },
                new NavItem { Id = "settings",  LegacyIndex = 10, Group = "Tools & Settings",  Title = "Settings & History",   Description = "Modules, scans, theme, font size, exclusions & updates", IconKey = "IconSettings",   ShowDriveBar = false, CanHide = false, ViewModel = Settings,  IsBusyFn = () => Settings.IsBusy },
            };
            Settings.RegisterModules(AllNavItems.Select(n => Tuple.Create(n.Id, n.Title, n.Description, n.CanHide)));
            RebuildVisibleNav();
            string startId = CleanPC.Pro.Settings.Current.StartOnOverview ? "overview" : "cleanup";
            SelectedNav = VisibleNavItems.FirstOrDefault(n => n.Id == startId) ?? VisibleNavItems.FirstOrDefault();
        }

        public void RebuildVisibleNav()
        {
            var hidden = new HashSet<string>(CleanPC.Pro.Settings.Current.HiddenModules, StringComparer.OrdinalIgnoreCase);
            string q = (NavFilter ?? "").Trim().ToLowerInvariant();
            string keepId = _selectedNav != null ? _selectedNav.Id : "cleanup";
            VisibleNavItems.Clear();
            string lastGroup = null;
            foreach (var item in AllNavItems)
            {
                if (item.CanHide && hidden.Contains(item.Id)) continue;
                if (q.Length > 0 && !item.Title.ToLowerInvariant().Contains(q) && !item.Description.ToLowerInvariant().Contains(q) && !item.Group.ToLowerInvariant().Contains(q)) continue;
                item.IsGroupFirst = item.Group != lastGroup;
                item.IsFirstOverall = (VisibleNavItems.Count == 0);
                lastGroup = item.Group;
                VisibleNavItems.Add(item);
            }
            var cur = VisibleNavItems.FirstOrDefault(x => x.Id == keepId) ?? VisibleNavItems.FirstOrDefault();
            if (cur != null && cur != _selectedNav) SelectedNav = cur;
        }

        public void Navigate(string idOrIndex)
        {
            if (string.IsNullOrWhiteSpace(idOrIndex)) return;
            NavItem target = null;
            int idx;
            if (int.TryParse(idOrIndex, out idx))
                target = AllNavItems.FirstOrDefault(n => n.LegacyIndex == idx);
            else
                target = AllNavItems.FirstOrDefault(n => string.Equals(n.Id, idOrIndex.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target == null) return;
            if (!VisibleNavItems.Contains(target))
            {
                NavFilter = "";
                if (!VisibleNavItems.Contains(target)) return;
            }
            SelectedNav = target;
        }

        public void RefreshNavBadges()
        {
            foreach (var n in AllNavItems) n.Refresh();
        }

        static IEnumerable<DriveEntry> Drives_Fixed() { return CleanPC.Pro.Drives.Fixed(); }
        public IList<string> SelectedDrives { get { return Drives.Where(d => d.IsSelected).Select(d => d.Letter).ToList(); } }

        public void NotifyBusy() { Raise("AnyBusy"); Raise("AllIdle"); RefreshNavBadges(); CommandManagerInvalidate(); }
        static void CommandManagerInvalidate() { System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
        public void ShowError(string msg) { ErrorBanner = msg; }

        public void RefreshDrives()
        {
            var fresh = CleanPC.Pro.Drives.Fixed();
            foreach (var d in Drives)
            {
                var f = fresh.FirstOrDefault(x => x.Letter == d.Letter);
                if (f == null) continue;
                d.Free = f.Free; d.Size = f.Size;
                d.RaiseText();
            }
            UpdateLowSpace();
        }

        public void UpdateLowSpace()
        {
            double warnBytes = CleanPC.Pro.Settings.Current.LowSpaceWarnGB * 1073741824.0;
            var low = Drives.Where(d => d.IsSelected && d.Free >= 0 && d.Free < warnBytes).ToList();
            LowSpaceBanner = low.Count == 0 ? "" : "Low free space: " + string.Join(", ", low.Select(d => d.Letter + " has only " + Fmt.Size(d.Free) + " free")) + ". Cleaning can help, or use Space Growth / Cache Relocator to move large caches off C:.";
        }

        /// <summary>Called once from the window: record free space, compare with the previous run, consume old-installer marker, first scan.</summary>
        public void Start()
        {
            try
            {
                var before = SpaceHistory.All();
                SpaceDropBanner = string.Join("  ", SpaceHistory.Warnings(before, CleanPC.Pro.Settings.Current.WarnDropGB));
                SpaceHistory.Record("start");
                Space.Reload();
            }
            catch (Exception e) { Log.Error("start history", e); }
            try
            {
                string gone = Downloader.ConsumeMarker();
                if (gone != null) Status = "Deleted the old installer: " + gone;
            }
            catch (Exception e) { Log.Error("start marker", e); }
            var drives = SelectedDrives.ToList();
            bool autoSnap = CleanPC.Pro.Settings.Current.AutoDailySnapshot;
            int retain = CleanPC.Pro.Settings.Current.SnapshotRetention;
            if (autoSnap && drives.Count > 0)
            {
                // Warm the shared VolumeIndex ONCE, then run Cleanup + AutoDailySnapshot against it with zero double crawl.
                Task.Run(() =>
                {
                    try { foreach (var dv in drives) VolumeIndexCache.GetOrBuild(dv + "\\", false, null, CancellationToken.None); }
                    catch (Exception e) { Log.Error("startup index warm", e); }
                    try { FolderSnapshotStore.MaybeCaptureAutoDaily(drives, retain, CancellationToken.None); }
                    catch (Exception e) { Log.Error("auto snapshot", e); }
                });
            }
            var t = Cleanup.ScanAsync();
        }
    }
}
