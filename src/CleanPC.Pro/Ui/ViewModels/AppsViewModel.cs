using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui
{
    /// <summary>Apps &amp; Leftovers view model: Win32 programs, UWP/MSIX Appx packages, orphan scanner, browser/WebView2 detector, Hunter Mode.</summary>
    public class AppsViewModel : TabViewModel
    {
        HunterWindow _hunter;

        public ObservableCollection<InstalledApp> Apps { get; private set; } = new ObservableCollection<InstalledApp>();
        public ObservableCollection<AppxPackageItem> AppxPackages { get; private set; } = new ObservableCollection<AppxPackageItem>();
        public ObservableCollection<LeftoverItem> Leftovers { get; private set; } = new ObservableCollection<LeftoverItem>();
        public ObservableCollection<PortableAppItem> PortableApps { get; private set; } = new ObservableCollection<PortableAppItem>();
        public ObservableCollection<UpdatablePackage> AppUpdates { get; private set; } = new ObservableCollection<UpdatablePackage>();
        string _updatesSummary = "Checks outdated apps via Windows winget and Scoop (optional, strictly user-clicked).";
        public string UpdatesSummary { get { return _updatesSummary; } private set { Set(ref _updatesSummary, value); } }
        public string UpdatesTabHeader { get { return "App Updates (" + AppUpdates.Count + ")"; } }
        public bool HasAppUpdates { get { return AppUpdates.Count > 0; } }
        public RelayCommand CheckAppUpdatesCommand { get; private set; }
        public RelayCommand UpdateSelectedPackagesCommand { get; private set; }
        public RelayCommand GoToCleanupUpdatersCommand { get; private set; }

        ICollectionView _appsView;
        public ICollectionView FilteredApps { get { return _appsView; } }

        ICollectionView _appxView;
        public ICollectionView FilteredAppx { get { return _appxView; } }

        ICollectionView _portablesView;
        public ICollectionView FilteredPortables { get { return _portablesView; } }

        string _portableSearch = "";
        public string PortableSearch
        {
            get { return _portableSearch; }
            set { if (Set(ref _portableSearch, value ?? "")) { if (_portablesView != null) _portablesView.Refresh(); Raise("PortableTabHeader"); } }
        }

        PortableAppItem _selectedPortable;
        public PortableAppItem SelectedPortable
        {
            get { return _selectedPortable; }
            set { if (Set(ref _selectedPortable, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        public bool HasPortables { get { return PortableApps.Count > 0; } }
        public string PortableTabHeader { get { return "Portable Apps (" + PortableApps.Count + ")"; } }
        public string PortableDirsSummary
        {
            get
            {
                var dirs = CleanPC.Pro.Settings.Current.PortableSearchDirs;
                return dirs == null || dirs.Count == 0
                    ? "Searching: Windows launch history + Desktop/Start Menu/Taskbar shortcuts"
                    : "Custom folders (" + dirs.Count + "): " + string.Join("; ", dirs);
            }
        }

        string _appSearch = "";
        public string AppSearch
        {
            get { return _appSearch; }
            set { if (Set(ref _appSearch, value ?? "")) { if (_appsView != null) _appsView.Refresh(); Raise("AppsTabHeader"); } }
        }

        string _appxSearch = "";
        public string AppxSearch
        {
            get { return _appxSearch; }
            set { if (Set(ref _appxSearch, value ?? "")) { if (_appxView != null) _appxView.Refresh(); Raise("AppxTabHeader"); } }
        }

        InstalledApp _selectedApp;
        public InstalledApp SelectedApp
        {
            get { return _selectedApp; }
            set { if (Set(ref _selectedApp, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        AppxPackageItem _selectedAppx;
        public AppxPackageItem SelectedAppx
        {
            get { return _selectedAppx; }
            set { if (Set(ref _selectedAppx, value)) { Raise("SelectedAppxCanModify"); Raise("SelectedAppxProtectionNote"); CommandManager.InvalidateRequerySuggested(); } }
        }

        public bool SelectedAppxCanModify { get { return SelectedAppx != null && !SelectedAppx.IsProtectedSystem; } }
        public string SelectedAppxProtectionNote
        {
            get
            {
                if (SelectedAppx == null) return "";
                return SelectedAppx.IsProtectedSystem ? ("Protected: " + SelectedAppx.Name + " cannot be removed or reset.") : "";
            }
        }

        int _selectedSubTabIndex;
        public int SelectedSubTabIndex
        {
            get { return _selectedSubTabIndex; }
            set { Set(ref _selectedSubTabIndex, value); }
        }

        public int[] IdleDayChoices { get; private set; } = { 30, 60, 90, 180 };
        int _minIdleDays = 30;
        public int MinIdleDays
        {
            get { return _minIdleDays; }
            set { Set(ref _minIdleDays, value); }
        }

        public LeftoverScanMode[] ScanModes { get; private set; } = { LeftoverScanMode.Safe, LeftoverScanMode.Moderate, LeftoverScanMode.Advanced };
        LeftoverScanMode _selectedScanMode = LeftoverScanMode.Moderate;
        public LeftoverScanMode SelectedScanMode
        {
            get { return _selectedScanMode; }
            set { Set(ref _selectedScanMode, value); }
        }

        bool _createRestorePointBeforeUninstall;
        public bool CreateRestorePointBeforeUninstall
        {
            get { return _createRestorePointBeforeUninstall; }
            set { Set(ref _createRestorePointBeforeUninstall, value); }
        }

        string _edgeStatusText = "Click 'Detect Browsers & WebView2' (or Scan) to check Edge/WebView2 runtime protection and browser leftovers.";
        public string EdgeStatusText { get { return _edgeStatusText; } private set { Set(ref _edgeStatusText, value); } }

        bool _edgeProtected;
        public bool EdgeProtected { get { return _edgeProtected; } private set { Set(ref _edgeProtected, value); } }

        string _summary = "Click Scan / Refresh to catalog installed desktop programs, Windows apps (UWP/MSIX), and browser/WebView2 status.";
        public string Summary { get { return _summary; } private set { Set(ref _summary, value); } }

        public bool HasApps { get { return Apps.Count > 0; } }
        public bool HasAppx { get { return AppxPackages.Count > 0; } }
        public bool HasLeftovers { get { return Leftovers.Count > 0; } }

        public string AppsTabHeader { get { return "Installed Programs (" + Apps.Count + ")"; } }
        public string AppxTabHeader { get { return "Windows Apps / UWP (" + AppxPackages.Count + ")"; } }
        public string LeftoversTabHeader { get { return "Orphaned Leftovers & Browsers (" + Leftovers.Count + ")"; } }

        public RelayCommand ScanAllCommand { get; private set; }
        public RelayCommand HunterCommand { get; private set; }
        public RelayCommand ExportHtmlCommand { get; private set; }
        public RelayCommand ExportCsvCommand { get; private set; }

        public RelayCommand UninstallSelectedCommand { get; private set; }
        public RelayCommand BatchUninstallCommand { get; private set; }
        public RelayCommand ForcedUninstallCommand { get; private set; }
        public RelayCommand CloseAppProcessesCommand { get; private set; }
        public RelayCommand OpenAppFolderCommand { get; private set; }

        public RelayCommand RemoveAppxCommand { get; private set; }
        public RelayCommand ResetAppxCommand { get; private set; }
        public RelayCommand OpenAppxFolderCommand { get; private set; }

        public RelayCommand ScanOrphansCommand { get; private set; }
        public RelayCommand DetectBrowsersCommand { get; private set; }
        public RelayCommand RecycleSelectedLeftoversCommand { get; private set; }
        public RelayCommand OpenLeftoverCommand { get; private set; }
        public RelayCommand ShowActionCommand { get; private set; }

        public RelayCommand ScanPortablesCommand { get; private set; }
        public RelayCommand PickPortableCommand { get; private set; }
        public RelayCommand UninstallPortableCommand { get; private set; }
        public RelayCommand AddPortableSearchDirCommand { get; private set; }
        public RelayCommand ClearPortableSearchDirsCommand { get; private set; }
        public RelayCommand OpenPortableFolderCommand { get; private set; }

        public AppsViewModel(MainViewModel main) : base(main)
        {
            _appsView = CollectionViewSource.GetDefaultView(Apps);
            _appsView.Filter = FilterAppItem;
            _appxView = CollectionViewSource.GetDefaultView(AppxPackages);
            _appxView.Filter = FilterAppxItem;
            _portablesView = CollectionViewSource.GetDefaultView(PortableApps);
            _portablesView.Filter = FilterPortableItem;

            ScanAllCommand = new RelayCommand(() => { var t = ScanAllAsync(); }, () => IsIdle);
            HunterCommand = new RelayCommand(LaunchHunter);
            ExportHtmlCommand = new RelayCommand(ExportHtml, () => IsIdle && (Apps.Count > 0 || AppxPackages.Count > 0));
            ExportCsvCommand = new RelayCommand(ExportCsv, () => IsIdle && (Apps.Count > 0 || AppxPackages.Count > 0));

            UninstallSelectedCommand = new RelayCommand(p =>
            {
                var app = (p as InstalledApp) ?? SelectedApp;
                if (app != null) { var t = UninstallSingleAsync(app); }
            }, p => IsIdle && (((p as InstalledApp) ?? SelectedApp) != null) && !(((p as InstalledApp) ?? SelectedApp).IsSystemComponent));

            BatchUninstallCommand = new RelayCommand(() => { var t = BatchUninstallAsync(); }, () => IsIdle && Apps.Any(a => a.IsSelected && !a.IsSystemComponent));
            ForcedUninstallCommand = new RelayCommand(() => StartForcedUninstall(SelectedApp != null ? SelectedApp.Name : "", SelectedApp != null ? SelectedApp.InstallLocation : ""), () => IsIdle);
            CloseAppProcessesCommand = new RelayCommand(() => { var t = CloseSelectedAppProcessesAsync(); }, () => IsIdle && SelectedApp != null && SelectedApp.IsRunning);
            OpenAppFolderCommand = new RelayCommand(p =>
            {
                var app = p as InstalledApp;
                if (app != null && !string.IsNullOrEmpty(app.InstallLocation)) Dialogs.Reveal(app.InstallLocation);
            });

            RemoveAppxCommand = new RelayCommand(p =>
            {
                var pkg = (p as AppxPackageItem) ?? SelectedAppx;
                if (pkg != null) { var t = RemoveAppxAsync(pkg); }
            }, p => IsIdle && (((p as AppxPackageItem) ?? SelectedAppx) != null) && !(((p as AppxPackageItem) ?? SelectedAppx).IsProtectedSystem));

            ResetAppxCommand = new RelayCommand(p =>
            {
                var pkg = (p as AppxPackageItem) ?? SelectedAppx;
                if (pkg != null) { var t = ResetAppxAsync(pkg); }
            }, p => IsIdle && (((p as AppxPackageItem) ?? SelectedAppx) != null) && !(((p as AppxPackageItem) ?? SelectedAppx).IsProtectedSystem));

            OpenAppxFolderCommand = new RelayCommand(p =>
            {
                var pkg = p as AppxPackageItem;
                if (pkg != null && !string.IsNullOrEmpty(pkg.InstallLocation)) Dialogs.Reveal(pkg.InstallLocation);
            });

            ScanOrphansCommand = new RelayCommand(() => { var t = ScanOrphansAsync(); }, () => IsIdle);
            DetectBrowsersCommand = new RelayCommand(() => { var t = DetectBrowsersAsync(); }, () => IsIdle);
            RecycleSelectedLeftoversCommand = new RelayCommand(() => { var t = CleanCheckedLeftoversAsync(); }, () => IsIdle && Leftovers.Any(l => l.IsChecked && l.CanClean));
            OpenLeftoverCommand = new RelayCommand(OpenLeftoverItem);
            ShowActionCommand = new RelayCommand(p =>
            {
                var item = p as LeftoverItem;
                if (item != null && !string.IsNullOrEmpty(item.ActionCommand))
                    Dialogs.Info(item.Name + " — Official Removal", item.Reason + "\n\n" + item.ActionCommand);
            });

            ScanPortablesCommand = new RelayCommand(() => { var t = ScanPortablesAsync(); }, () => IsIdle);
            PickPortableCommand = new RelayCommand(PickPortableFolder, () => IsIdle);
            UninstallPortableCommand = new RelayCommand(p =>
            {
                var item = (p as PortableAppItem) ?? SelectedPortable;
                if (item != null) { var t = UninstallPortableAsync(item); }
            }, p => IsIdle && (((p as PortableAppItem) ?? SelectedPortable) != null));
            AddPortableSearchDirCommand = new RelayCommand(AddPortableSearchDir, () => IsIdle);
            ClearPortableSearchDirsCommand = new RelayCommand(() =>
            {
                var s = CleanPC.Pro.Settings.Current;
                s.PortableSearchDirs.Clear();
                s.Save();
                Raise("PortableDirsSummary");
                Status = "Cleared custom portable search folders.";
            }, () => IsIdle && CleanPC.Pro.Settings.Current.PortableSearchDirs != null && CleanPC.Pro.Settings.Current.PortableSearchDirs.Count > 0);
            OpenPortableFolderCommand = new RelayCommand(p =>
            {
                var item = p as PortableAppItem;
                if (item != null) Dialogs.Reveal(!string.IsNullOrEmpty(item.MainExePath) ? item.MainExePath : item.FolderPath);
            });

            CheckAppUpdatesCommand = new RelayCommand(() => { var t = CheckAppUpdatesAsync(); }, () => IsIdle);
            UpdateSelectedPackagesCommand = new RelayCommand(() => { var t = UpdateSelectedPackagesAsync(); }, () => IsIdle && AppUpdates.Any(u => u.IsChecked));
            GoToCleanupUpdatersCommand = new RelayCommand(() => { Main.Navigate("cleanup"); });
        }

        Task CheckAppUpdatesAsync()
        {
            return RunAsync("Checking outdated apps via winget / scoop...", async (ct, prog) =>
            {
                string summary = "";
                var list = await Task.Run(() => PackageUpdater.CheckUpdates(ct, out summary), ct);
                AppUpdates.Clear();
                foreach (var p in list)
                {
                    p.PropertyChanged += (s, e) => { if (e.PropertyName == "IsChecked") CommandManager.InvalidateRequerySuggested(); };
                    AppUpdates.Add(p);
                }
                UpdatesSummary = summary;
                Status = summary;
                Raise("UpdatesTabHeader");
                Raise("HasAppUpdates");
                CommandManager.InvalidateRequerySuggested();
            });
        }

        Task UpdateSelectedPackagesAsync()
        {
            var sel = AppUpdates.Where(u => u.IsChecked).ToList();
            if (sel.Count == 0) return Task.FromResult(0);
            if (!Dialogs.Confirm("Update Selected Apps",
                "Run winget / scoop updates for " + sel.Count + " selected app(s)?\n\n" +
                string.Join("\n", sel.Take(12).Select(p => "  • " + p.Name + " (" + p.CurrentVersion + " → " + p.AvailableVersion + ")")),
                "Update Selected", "Cancel")) return Task.FromResult(0);
            return RunAsync("Updating selected apps...", async (ct, prog) =>
            {
                int updated = 0;
                List<string> logLines = null;
                await Task.Run(() => PackageUpdater.UpdateSelected(sel, prog, ct, out updated, out logLines), ct);
                UpdatesSummary = "Updated " + updated + " of " + sel.Count + " selected package(s). Tip: clean leftover updater EXEs in Cleanup afterward.";
                Status = UpdatesSummary;
                if (logLines != null && logLines.Count > 0)
                    Dialogs.Info("App Updates Complete", UpdatesSummary + "\n\n" + string.Join("\n", logLines.Take(15)));
                await CheckAppUpdatesAsync();
            });
        }

        bool FilterPortableItem(object obj)
        {
            var p = obj as PortableAppItem;
            if (p == null) return false;
            string q = (PortableSearch ?? "").Trim().ToLowerInvariant();
            if (q.Length == 0) return true;
            return (p.Name ?? "").ToLowerInvariant().Contains(q) ||
                   (p.Publisher ?? "").ToLowerInvariant().Contains(q) ||
                   (p.FolderPath ?? "").ToLowerInvariant().Contains(q) ||
                   (p.MainExePath ?? "").ToLowerInvariant().Contains(q);
        }

        bool FilterAppItem(object obj)
        {
            var a = obj as InstalledApp;
            if (a == null) return false;
            string q = (AppSearch ?? "").Trim().ToLowerInvariant();
            if (q.Length == 0) return true;
            return (a.Name ?? "").ToLowerInvariant().Contains(q) ||
                   (a.Publisher ?? "").ToLowerInvariant().Contains(q) ||
                   (a.InstallLocation ?? "").ToLowerInvariant().Contains(q);
        }

        bool FilterAppxItem(object obj)
        {
            var p = obj as AppxPackageItem;
            if (p == null) return false;
            string q = (AppxSearch ?? "").Trim().ToLowerInvariant();
            if (q.Length == 0) return true;
            return (p.Name ?? "").ToLowerInvariant().Contains(q) ||
                   (p.PackageFullName ?? "").ToLowerInvariant().Contains(q) ||
                   (p.Publisher ?? "").ToLowerInvariant().Contains(q);
        }

        void NotifyCounts()
        {
            Raise("HasApps");
            Raise("HasAppx");
            Raise("HasLeftovers");
            Raise("AppsTabHeader");
            Raise("AppxTabHeader");
            Raise("LeftoversTabHeader");
            Raise("HasPortables");
            Raise("PortableTabHeader");
            Raise("PortableDirsSummary");
            CommandManager.InvalidateRequerySuggested();
        }

        public Task ScanAllAsync()
        {
            return RunAsync("Cataloging installed apps, Windows apps, and browser runtimes...", async (ct, prog) =>
            {
                prog.Report("Scanning desktop programs (HKLM64/HKLM32/HKCU)...");
                var apps = await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);

                prog.Report("Scanning Windows Apps (UWP/MSIX)...");
                var appx = await Task.Run(() => InstalledAppCatalog.ScanAppxPackages(ct), ct);

                prog.Report("Checking Edge/WebView2 protection & browser leftovers...");
                var eval = await Task.Run(() => BrowserLeftoverDetector.GetCurrentEdgeEvaluation(), ct);
                var browsers = await Task.Run(() => BrowserLeftoverDetector.DetectAll(), ct);

                Apps.Clear();
                foreach (var a in apps) Apps.Add(a);

                AppxPackages.Clear();
                foreach (var p in appx) AppxPackages.Add(p);

                // Keep previously found orphan folder rows if any, refresh browser/Edge rows
                var existingOrphans = Leftovers.Where(l => l.Kind != "BrowserData" && l.Kind != "Copilot").ToList();
                Leftovers.Clear();
                foreach (var b in browsers) Leftovers.Add(b);
                foreach (var o in existingOrphans) Leftovers.Add(o);

                EdgeProtected = eval.EdgeSharedRuntimeProtected;
                EdgeStatusText = eval.SharedRuntimeStatus;
                Summary = apps.Count + " desktop program(s), " + appx.Count + " Windows app(s), " + browsers.Count + " browser/runtime item(s) checked.";
                Status = Summary;
                NotifyCounts();
            });
        }

        async Task UninstallSingleAsync(InstalledApp app)
        {
            if (app == null) return;
            if (app.IsSystemComponent)
            {
                Dialogs.Info("Protected Component", "'" + app.Name + "' is protected and cannot be uninstalled from here.");
                return;
            }
            string warn = app.IsRunning ? "\n\nNOTE: This application appears to be RUNNING. Please close it before continuing." : "";
            if (!Dialogs.Confirm(
                "Uninstall Program",
                "Run the official uninstaller for:\n\n" + app.Name + (string.IsNullOrEmpty(app.Version) ? "" : " (" + app.Version + ")") + warn +
                "\n\nAfter it finishes, CleanPC Pro will scan for leftovers and let you review them before recycling.",
                "Run Uninstaller",
                "Cancel"))
                return;

            await RunAsync("Uninstalling " + app.Name + "...", async (ct, prog) =>
            {
                if (CreateRestorePointBeforeUninstall)
                {
                    prog.Report("Creating System Restore point before uninstall...");
                    string rpErr = await Task.Run(() => RestorePoint.Create("CleanPC Pro before uninstalling " + app.Name), ct);
                    if (rpErr != null) Status = "Restore point skipped: " + rpErr;
                }

                var running = await Task.Run(() => AppUninstaller.FindAppProcesses(app), ct);
                if (running.Any(h => h.CanClose))
                {
                    if (OfferCloseProcesses(running, "Close running process(es) for " + app.Name + " before uninstalling?"))
                        await Task.Delay(300, ct);
                }

                var anchor = AppUninstaller.CaptureAnchor(app);
                string uninstStatus = "";
                bool ok = await Task.Run(() => AppUninstaller.RunUninstall(app, out uninstStatus), ct);
                prog.Report("Refreshing installed catalog...");
                var remaining = await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                Apps.Clear();
                foreach (var r in remaining) Apps.Add(r);
                NotifyCounts();

                if (!ok)
                {
                    Status = app.Name + ": " + uninstStatus;
                    if (!Dialogs.Confirm("Uninstaller Did Not Complete", app.Name + "\n\nThe built-in uninstaller returned: " + uninstStatus + "\n\nScan for leftovers anyway (Forced Scan, " + SelectedScanMode + " mode)? Nothing will be deleted without your review.", "Scan for Leftovers", "Close"))
                        return;
                }

                prog.Report("Scanning for leftover files and registry keys (" + SelectedScanMode + " mode)...");
                var found = await Task.Run(() => OrphanLeftoverScanner.ScanAfterUninstall(new[] { anchor }, remaining, SelectedScanMode, ct), ct);
                Summary = app.Name + ": " + uninstStatus + " Found " + found.Count + " leftover item(s) to review.";
                Status = Summary;

                if (found.Count > 0)
                    ShowReviewLeftoversDialog(found, "Post-Uninstall Leftovers — " + app.Name + " (" + SelectedScanMode + ")");
                else
                    Dialogs.Info("Uninstall Complete", app.Name + " was processed and no leftover folders, shortcuts, or registry keys were detected.");
            });
        }

        async Task CloseSelectedAppProcessesAsync()
        {
            var app = SelectedApp;
            if (app == null) return;
            var holders = await Task.Run(() => AppUninstaller.FindAppProcesses(app));
            if (holders.Count == 0)
            {
                Dialogs.Info("No Matching Processes", "No running process matched '" + app.Name + "'. Refreshing list.");
                app.IsRunning = false;
                return;
            }
            OfferCloseProcesses(holders, "Close running processes for '" + app.Name + "'?");
            await ScanAllAsync();
        }

        bool OfferCloseProcesses(IList<LockHolder> holders, string intro)
        {
            var closable = holders.Where(h => string.IsNullOrEmpty(h.ProtectedReason)).ToList();
            if (closable.Count == 0)
            {
                var blocked = string.Join("\n", holders.Select(h => "  • " + h.Name + " (PID " + h.Pid + ") — protected: " + h.ProtectedReason));
                Dialogs.Info("Protected Processes", intro + "\n\nOnly protected process(es) matched and cannot be closed:\n" + blocked);
                return false;
            }
            string list = string.Join("\n", closable.Select(h => "  • " + h.Name + " (PID " + h.Pid + ")"));
            if (!Dialogs.Confirm("Close Running Programs", intro + "\n\n" + list + "\n\nPrograms are asked politely to close first (5 s wait). Unsaved work may be lost.", "Close Programs", "Skip"))
                return false;
            foreach (var h in closable)
            {
                var res = ProcessCloser.Graceful(h, 5000);
                if (res.Outcome == CloseOutcome.StillRunning || res.Outcome == CloseOutcome.NoWindow)
                {
                    if (Dialogs.Confirm("Force End Process?", h.Name + " (PID " + h.Pid + ")\n\n" + res.Message + "\n\nForce-end it now? Unsaved data will be lost.", "Force End", "Skip"))
                        ProcessCloser.Force(h, 5000);
                }
            }
            return true;
        }

        public void StartForcedUninstall(string prefillName, string prefillFolder)
        {
            var w = new Window
            {
                Title = "Forced Uninstall — Leftover Scan",
                Width = 540,
                SizeToContent = SizeToContent.Height,
                MinWidth = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize
            };
            if (Application.Current != null && Application.Current.MainWindow != null && Application.Current.MainWindow.IsVisible)
                w.Owner = Application.Current.MainWindow;
            UiIcon.Apply(w);
            w.SetResourceReference(Control.BackgroundProperty, "BgBrush");
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Dialogs.Text("Scan leftovers for a broken, portable, or already-uninstalled app. Scan depth: " + SelectedScanMode + ". Nothing is deleted automatically — every hit opens in the review dialog (Recycle Bin + .reg backup)."));

            root.Children.Add(new TextBlock { Text = "Program name:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 3) });
            var nameBox = new TextBox { Text = prefillName ?? "", Margin = new Thickness(0, 0, 0, 10) };
            root.Children.Add(nameBox);

            root.Children.Add(new TextBlock { Text = "Install folder (optional):", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
            var dirRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dirBox = new TextBox { Text = prefillFolder ?? "", Margin = new Thickness(0, 0, 8, 0) };
            var browseBtn = new Button { Content = "Browse...", Margin = new Thickness(0) };
            browseBtn.Click += (s, e) => { string p = Dialogs.PickFolder("Pick the app's install folder"); if (!string.IsNullOrEmpty(p)) dirBox.Text = p; };
            Grid.SetColumn(browseBtn, 1);
            dirRow.Children.Add(dirBox);
            dirRow.Children.Add(browseBtn);
            root.Children.Add(dirRow);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            bool ok = false;
            var scanBtn = new Button { Content = "Scan Leftovers", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            scanBtn.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
            scanBtn.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(nameBox.Text) && string.IsNullOrWhiteSpace(dirBox.Text))
                {
                    Dialogs.Info("Forced Uninstall", "Enter a program name or pick an install folder.");
                    return;
                }
                ok = true;
                w.DialogResult = true;
            };
            var cancelBtn = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) };
            btns.Children.Add(scanBtn);
            btns.Children.Add(cancelBtn);
            root.Children.Add(btns);
            w.Content = root;
            w.Loaded += (s, e) => nameBox.Focus();
            w.ShowDialog();

            if (!ok) return;
            string n = nameBox.Text.Trim();
            string d = dirBox.Text.Trim();
            var t = RunForcedUninstallScanAsync(n, d);
        }

        async Task RunForcedUninstallScanAsync(string appName, string folderPath)
        {
            await RunAsync("Forced scan for '" + (string.IsNullOrEmpty(appName) ? folderPath : appName) + "'...", async (ct, prog) =>
            {
                if (!string.IsNullOrEmpty(folderPath))
                {
                    var procs = await Task.Run(() => AppUninstaller.FindProcessesInFolder(folderPath), ct);
                    if (procs.Any(h => h.CanClose))
                        OfferCloseProcesses(procs, "Programs are running from '" + folderPath + "'. Close them before scanning/removing leftovers?");
                }

                var remaining = Apps.Count > 0 ? Apps.ToList() : await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                var anchor = !string.IsNullOrWhiteSpace(folderPath)
                    ? PortableAppScanner.EnrichAnchorFromFolder(appName, folderPath)
                    : AppUninstaller.BuildForcedAnchor(appName, folderPath);
                prog.Report("Scanning leftovers (" + SelectedScanMode + " mode)...");
                var found = await Task.Run(() => OrphanLeftoverScanner.ScanAfterUninstall(new[] { anchor }, remaining, SelectedScanMode, ct), ct);
                Summary = "Forced scan for '" + anchor.Name + "' (" + SelectedScanMode + "): found " + found.Count + " leftover item(s).";
                Status = Summary;
                if (found.Count > 0)
                    ShowReviewLeftoversDialog(found, "Forced Uninstall Leftovers — " + anchor.Name + " (" + SelectedScanMode + ")");
                else
                    Dialogs.Info("Forced Scan Complete", "No leftover folders, shortcuts, or registry keys matched '" + anchor.Name + "'.");
            });
        }

        async Task BatchUninstallAsync()
        {
            var queue = Apps.Where(a => a.IsSelected && !a.IsSystemComponent).ToList();
            if (queue.Count == 0) return;

            string listText = string.Join("\n", queue.Select(a => "  • " + a.Name + (a.IsRunning ? " [Running]" : "")));
            if (!Dialogs.Confirm(
                "Batch Uninstall (" + queue.Count + " apps)",
                "Run the official uninstaller sequentially for these programs?\n\n" + listText +
                "\n\nAfter ALL uninstallers finish, CleanPC Pro will run ONE combined leftover review dialog. Nothing is silently deleted.",
                "Start Batch Uninstall",
                "Cancel"))
                return;

            await RunAsync("Starting batch uninstall...", async (ct, prog) =>
            {
                if (CreateRestorePointBeforeUninstall)
                {
                    prog.Report("Creating System Restore point before batch uninstall...");
                    string rpErr = await Task.Run(() => RestorePoint.Create("CleanPC Pro before batch uninstall (" + queue.Count + " apps)"), ct);
                    if (rpErr != null) Status = "Restore point skipped: " + rpErr;
                }

                var anchors = queue.Select(AppUninstaller.CaptureAnchor).ToList();
                var reportLines = new List<string>();

                for (int i = 0; i < queue.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    var app = queue[i];
                    var running = await Task.Run(() => AppUninstaller.FindAppProcesses(app), ct);
                    if (running.Any(h => h.CanClose))
                        OfferCloseProcesses(running, "Close running process(es) for " + app.Name + " before uninstalling?");
                    prog.Report("Uninstalling (" + (i + 1) + "/" + queue.Count + "): " + app.Name + "...");
                    string st = "";
                    bool ok = await Task.Run(() => AppUninstaller.RunUninstall(app, out st), ct);
                    reportLines.Add((ok ? "OK: " : "Skipped/Error: ") + app.Name + " — " + st);
                }

                prog.Report("Refreshing installed catalog...");
                var remaining = await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                Apps.Clear();
                foreach (var r in remaining) Apps.Add(r);
                NotifyCounts();

                prog.Report("Scanning combined post-uninstall leftovers (" + SelectedScanMode + " mode)...");
                var found = await Task.Run(() => OrphanLeftoverScanner.ScanAfterUninstall(anchors, remaining, SelectedScanMode, ct), ct);
                Summary = "Batch finished (" + queue.Count + " app(s)). Found " + found.Count + " combined leftover item(s) to review.";
                Status = Summary;

                if (found.Count > 0)
                    ShowReviewLeftoversDialog(found, "Combined Post-Uninstall Leftovers (" + queue.Count + " apps)");
                else
                    Dialogs.Info("Batch Uninstall Complete", string.Join("\n", reportLines) + "\n\nNo leftover folders or registry keys detected.");
            });
        }

        async Task RemoveAppxAsync(AppxPackageItem pkg)
        {
            if (pkg == null) return;
            if (pkg.IsProtectedSystem)
            {
                Dialogs.Info("Protected Windows App", "'" + pkg.Name + "' is a protected system/framework package and cannot be removed.");
                return;
            }
            if (!Dialogs.Confirm(
                "Remove Windows App",
                "Remove this Windows App (UWP/MSIX) for the current user?\n\n" + pkg.Name + "\n" + pkg.PackageFullName,
                "Remove App",
                "Cancel"))
                return;

            await RunAsync("Removing " + pkg.Name + "...", async (ct, prog) =>
            {
                string err = "";
                bool ok = await Task.Run(() => AppUninstaller.RemoveAppx(pkg, out err), ct);
                if (ok)
                {
                    AppxPackages.Remove(pkg);
                    NotifyCounts();
                    Status = "Removed Windows app: " + pkg.Name;
                }
                else
                {
                    Status = "Failed to remove " + pkg.Name + ": " + err;
                    Dialogs.Info("Remove Failed", "Could not remove '" + pkg.Name + "':\n\n" + err);
                }
            });
        }

        async Task ResetAppxAsync(AppxPackageItem pkg)
        {
            if (pkg == null) return;
            if (pkg.IsProtectedSystem)
            {
                Dialogs.Info("Protected Windows App", "'" + pkg.Name + "' is a protected system/framework package and cannot be reset.");
                return;
            }
            if (!Dialogs.Confirm(
                "Reset Windows App",
                "Reset this Windows App to factory defaults (clears its local app data)?\n\n" + pkg.Name + "\n" + pkg.PackageFullName,
                "Reset App",
                "Cancel"))
                return;

            await RunAsync("Resetting " + pkg.Name + "...", async (ct, prog) =>
            {
                string err = "";
                bool ok = await Task.Run(() => AppUninstaller.ResetAppx(pkg, out err), ct);
                if (ok)
                {
                    Status = "Reset Windows app: " + pkg.Name;
                    Dialogs.Info("Reset Complete", "'" + pkg.Name + "' has been reset.");
                }
                else
                {
                    Status = "Failed to reset " + pkg.Name + ": " + err;
                    Dialogs.Info("Reset Failed", "Could not reset '" + pkg.Name + "':\n\n" + err);
                }
            });
        }

        public Task ScanOrphansAsync()
        {
            int idleDays = MinIdleDays;
            return RunAsync("Scanning orphaned AppData & ProgramData folders (" + idleDays + "+ days idle)...", async (ct, prog) =>
            {
                var appsSnap = Apps.ToList();
                var appxSnap = AppxPackages.ToList();

                if (appsSnap.Count == 0)
                {
                    prog.Report("Building installed app catalog for matching...");
                    appsSnap = await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                    Apps.Clear();
                    foreach (var a in appsSnap) Apps.Add(a);
                }
                if (appxSnap.Count == 0)
                {
                    prog.Report("Building Windows Apps catalog for matching...");
                    appxSnap = await Task.Run(() => InstalledAppCatalog.ScanAppxPackages(ct), ct);
                    AppxPackages.Clear();
                    foreach (var p in appxSnap) AppxPackages.Add(p);
                }

                prog.Report("Collecting known apps, processes, services, and Start Menu shortcuts...");
                var knownTokens = await Task.Run(() => InstalledAppCatalog.GetKnownInstalledTokens(appsSnap, appxSnap), ct);

                prog.Report("Scanning AppData\\Local, AppData\\Roaming, and ProgramData...");
                var orphans = await Task.Run(() => OrphanLeftoverScanner.ScanOrphanedAppData(knownTokens, idleDays, ct), ct);

                prog.Report("Checking Edge/WebView2 and browser leftovers...");
                var eval = await Task.Run(() => BrowserLeftoverDetector.GetCurrentEdgeEvaluation(), ct);
                var browsers = await Task.Run(() => BrowserLeftoverDetector.DetectAll(), ct);

                Leftovers.Clear();
                foreach (var b in browsers) Leftovers.Add(b);
                foreach (var o in orphans) Leftovers.Add(o);

                EdgeProtected = eval.EdgeSharedRuntimeProtected;
                EdgeStatusText = eval.SharedRuntimeStatus;
                SelectedSubTabIndex = 2;
                Summary = "Found " + orphans.Count + " orphaned folder(s) (" + idleDays + "+ days idle) and " + browsers.Count + " browser/runtime item(s). Nothing is auto-checked.";
                Status = Summary;
                NotifyCounts();
            });
        }

        public Task DetectBrowsersAsync()
        {
            return RunAsync("Checking Edge/WebView2 runtime protection and browser leftovers...", async (ct, prog) =>
            {
                var eval = await Task.Run(() => BrowserLeftoverDetector.GetCurrentEdgeEvaluation(), ct);
                var browsers = await Task.Run(() => BrowserLeftoverDetector.DetectAll(), ct);

                var existingOrphans = Leftovers.Where(l => l.Kind != "BrowserData" && l.Kind != "Copilot").ToList();
                Leftovers.Clear();
                foreach (var b in browsers) Leftovers.Add(b);
                foreach (var o in existingOrphans) Leftovers.Add(o);

                EdgeProtected = eval.EdgeSharedRuntimeProtected;
                EdgeStatusText = eval.SharedRuntimeStatus;
                SelectedSubTabIndex = 2;
                Summary = "Detected " + browsers.Count + " browser/WebView2 item(s).";
                Status = Summary;
                NotifyCounts();
            });
        }

        public Task ScanPortablesAsync()
        {
            return RunAsync("Discovering portable apps from launch history, shortcuts & custom folders...", async (ct, prog) =>
            {
                var appsSnap = Apps.Count > 0 ? Apps.ToList() : await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                if (Apps.Count == 0 && appsSnap.Count > 0)
                {
                    Apps.Clear();
                    foreach (var a in appsSnap) Apps.Add(a);
                }
                var customDirs = CleanPC.Pro.Settings.Current.PortableSearchDirs.ToList();
                var found = await Task.Run(() => PortableAppScanner.DiscoverPortableApps(appsSnap, customDirs, ct), ct);
                PortableApps.Clear();
                foreach (var p in found) PortableApps.Add(p);
                SelectedSubTabIndex = 3;
                Summary = "Found " + found.Count + " portable app candidate(s). Select one to inspect and uninstall its folder, shortcuts, and C: traces.";
                Status = Summary;
                NotifyCounts();
            });
        }

        void AddPortableSearchDir()
        {
            string dir = Dialogs.PickFolder("Choose a folder where you keep portable apps (e.g. D:\\PortableApps)");
            if (string.IsNullOrWhiteSpace(dir)) return;
            var s = CleanPC.Pro.Settings.Current;
            if (!s.PortableSearchDirs.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)))
            {
                s.PortableSearchDirs.Add(dir);
                s.Save();
            }
            Raise("PortableDirsSummary");
            CommandManager.InvalidateRequerySuggested();
            var t = ScanPortablesAsync();
        }

        void PickPortableFolder()
        {
            string dir = Dialogs.PickFolder("Pick a portable app folder to inspect (reads PE version info & scans C: traces)");
            if (string.IsNullOrWhiteSpace(dir)) return;
            var item = PortableAppScanner.InspectPortableFolder(dir, null, "Manual Pick");
            if (item == null)
            {
                Dialogs.Info("Portable App Inspector", "Could not find an executable inside:\n" + dir);
                return;
            }
            string info = "Detected portable app:\n\n" +
                          "Name: " + item.Name + "\n" +
                          "Version: " + (string.IsNullOrEmpty(item.Version) ? "(none)" : item.Version) + "\n" +
                          "Publisher: " + (string.IsNullOrEmpty(item.Publisher) ? "(none)" : item.Publisher) + "\n" +
                          "Executable: " + item.MainExePath + "\n" +
                          "Size: " + item.FolderSizeText + "\n" +
                          "Shortcuts found: " + item.ShortcutCount +
                          (item.IsStandaloneExe ? "\n\nNote: This .exe sits inside a shared folder; ONLY the .exe and its C: traces will be offered." : "") +
                          "\n\nScan C: for all traces (AppData, dot-folders, shortcuts, MuiCache, Registry, Firewall rules)?";
            if (!Dialogs.Confirm("Inspect Portable App", info, "Scan Traces", "Cancel")) return;
            var t = UninstallPortableAsync(item);
        }

        async Task UninstallPortableAsync(PortableAppItem item)
        {
            if (item == null) return;
            await RunAsync("Scanning portable traces for " + item.Name + "...", async (ct, prog) =>
            {
                if (!item.IsStandaloneExe && !string.IsNullOrWhiteSpace(item.FolderPath))
                {
                    var procs = await Task.Run(() => AppUninstaller.FindProcessesInFolder(item.FolderPath), ct);
                    if (procs.Any(h => h.CanClose))
                        OfferCloseProcesses(procs, "Close running process(es) inside '" + item.FolderPath + "' before uninstalling?");
                }

                var appsSnap = Apps.Count > 0 ? Apps.ToList() : await Task.Run(() => InstalledAppCatalog.ScanDesktopApps(ct), ct);
                var traces = await Task.Run(() => PortableAppScanner.ScanPortableTraces(item, appsSnap, SelectedScanMode, ct), ct);
                Summary = "Portable scan for '" + item.Name + "' (" + SelectedScanMode + "): found " + traces.Count + " item(s) to review.";
                Status = Summary;

                if (traces.Count > 0)
                {
                    ShowReviewLeftoversDialog(traces, "Uninstall Portable App — " + item.Name + (string.IsNullOrEmpty(item.Version) ? "" : " v" + item.Version));
                    if (!string.IsNullOrEmpty(item.MainExePath) && !System.IO.File.Exists(item.MainExePath))
                    {
                        PortableApps.Remove(item);
                        NotifyCounts();
                    }
                }
                else
                {
                    Dialogs.Info("Portable Scan Complete", "No removable folder, shortcut, or C: traces matched '" + item.Name + "'.");
                }
            });
        }

        async Task CleanCheckedLeftoversAsync()
        {
            var checkedItems = Leftovers.Where(l => l.IsChecked && l.CanClean && !string.Equals(l.RiskText, "Protected", StringComparison.OrdinalIgnoreCase)).ToList();
            if (checkedItems.Count == 0) return;

            int fsCount = checkedItems.Count(i => !string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase) && !string.Equals(i.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase));
            int regCount = checkedItems.Count(i => string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase) || string.Equals(i.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase));
            bool hasBrowserData = checkedItems.Any(i => string.Equals(i.Kind, "BrowserData", StringComparison.OrdinalIgnoreCase));

            var msg = "Clean " + checkedItems.Count + " checked leftover item(s)?\n\n";
            if (fsCount > 0) msg += "• " + fsCount + " folder/file item(s) -> moved to Recycle Bin ONLY.\n";
            if (regCount > 0) msg += "• " + regCount + " registry key(s) -> backed up to Backup Center first.\n";
            if (hasBrowserData) msg += "\nWARNING: Browser profile data is selected! Recycling it may remove Bookmarks, Logins, Cookies, or History.";

            if (!Dialogs.Confirm("Clean Selected Leftovers", msg, "Recycle / Clean Selected", "Cancel"))
                return;

            await RunAsync("Cleaning selected leftovers safely...", async (ct, prog) =>
            {
                int recycled = 0, deletedReg = 0;
                BackupEntry regBackup = null;
                List<string> errors = null;
                await Task.Run(() => AppUninstaller.CleanLeftovers(checkedItems, out recycled, out deletedReg, out regBackup, out errors), ct);

                var errList = errors ?? new List<string>();
                foreach (var item in checkedItems)
                {
                    bool failed = errList.Any(e =>
                        e.StartsWith(item.Path + ":", StringComparison.OrdinalIgnoreCase) ||
                        e.StartsWith("Registry backup failed", StringComparison.OrdinalIgnoreCase) && (string.Equals(item.Kind, "Registry", StringComparison.OrdinalIgnoreCase) || string.Equals(item.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase)));
                    if (!failed)
                        Leftovers.Remove(item);
                }
                NotifyCounts();

                string summary = "Recycled " + recycled + " folder/file item(s)" +
                    (deletedReg > 0 ? ", deleted " + deletedReg + " registry key(s) (backup ID: " + (regBackup != null ? regBackup.Id : "saved") + ")" : "") +
                    ".";
                if (errors != null && errors.Count > 0)
                    summary += " " + errors.Count + " item(s) skipped/blocked.";

                Status = summary;
                Summary = summary;
                if (errors != null && errors.Count > 0)
                    Dialogs.Info("Cleanup Result", summary + "\n\nDetails:\n" + string.Join("\n", errors.Take(12)));
            });
        }

        void OpenLeftoverItem(object param)
        {
            var item = param as LeftoverItem;
            if (item == null || string.IsNullOrEmpty(item.Path)) return;
            if (string.Equals(item.Kind, "Registry", StringComparison.OrdinalIgnoreCase))
            {
                try { Clipboard.SetText(item.Path); } catch { }
                Status = "Copied registry path to clipboard: " + item.Path;
            }
            else if (string.Equals(item.Kind, "Copilot", StringComparison.OrdinalIgnoreCase))
            {
                Dialogs.OpenUrl("ms-settings:appsfeatures");
            }
            else
            {
                Dialogs.Reveal(item.Path);
            }
        }

        void LaunchHunter()
        {
            if (_hunter != null)
            {
                try
                {
                    if (_hunter.IsLoaded)
                    {
                        _hunter.Activate();
                        return;
                    }
                }
                catch { }
            }

            _hunter = new HunterWindow(
                name =>
                {
                    Main.Navigate("apps");
                    SelectedSubTabIndex = 0;
                    AppSearch = name ?? "";
                    if (Apps.Count == 0 && IsIdle) { var t = ScanAllAsync(); }
                },
                name =>
                {
                    Main.Navigate("startup");
                },
                (name, folder) =>
                {
                    Main.Navigate("apps");
                    SelectedSubTabIndex = 0;
                    StartForcedUninstall(name, folder);
                });
            _hunter.Closed += (s, e) => _hunter = null;
            _hunter.Show();
        }

        void ExportHtml()
        {
            using (var dlg = new System.Windows.Forms.SaveFileDialog
            {
                Title = "Export Installed Programs Catalog (HTML)",
                Filter = "HTML file (*.html)|*.html",
                FileName = "Installed-Programs-" + DateTime.Now.ToString("yyyy-MM-dd") + ".html"
            })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                InstalledAppCatalog.ExportCatalogHtml(dlg.FileName, Apps.ToList(), AppxPackages.ToList());
                Status = "Exported HTML catalog: " + dlg.FileName;
                Dialogs.Reveal(dlg.FileName);
            }
        }

        void ExportCsv()
        {
            using (var dlg = new System.Windows.Forms.SaveFileDialog
            {
                Title = "Export Installed Programs Catalog (CSV)",
                Filter = "CSV file (*.csv)|*.csv",
                FileName = "Installed-Programs-" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv"
            })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                InstalledAppCatalog.ExportCatalogCsv(dlg.FileName, Apps.ToList(), AppxPackages.ToList());
                Status = "Exported CSV catalog: " + dlg.FileName;
                Dialogs.Reveal(dlg.FileName);
            }
        }

        void ShowReviewLeftoversDialog(IList<LeftoverItem> items, string title)
        {
            var w = new Window
            {
                Title = title,
                Width = 860,
                Height = 520,
                MinWidth = 520,
                MinHeight = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false
            };
            if (Application.Current != null && Application.Current.MainWindow != null && Application.Current.MainWindow.IsVisible)
                w.Owner = Application.Current.MainWindow;
            UiIcon.Apply(w);
            w.SetResourceReference(Control.BackgroundProperty, "BgBrush");
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");

            var g = new Grid { Margin = new Thickness(14) };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = Dialogs.Text(
                "Review leftover items below. Nothing is ticked automatically.\n" +
                "Folders/files move to the Recycle Bin ONLY. Registry keys are backed up to Backup Center first before deletion.");
            g.Children.Add(header);

            var lb = new DataGrid
            {
                ItemsSource = items,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                IsReadOnly = false,
                SelectionMode = DataGridSelectionMode.Single
            };

            var chkCol = new DataGridCheckBoxColumn
            {
                Header = "Clean",
                Binding = new Binding("IsChecked") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = 58
            };
            lb.Columns.Add(chkCol);
            lb.Columns.Add(new DataGridTextColumn { Header = "Kind", Binding = new Binding("Kind"), IsReadOnly = true, Width = 80 });
            lb.Columns.Add(new DataGridTextColumn { Header = "Confidence", Binding = new Binding("Confidence"), IsReadOnly = true, Width = 90 });
            lb.Columns.Add(new DataGridTextColumn { Header = "Size", Binding = new Binding("SizeText"), IsReadOnly = true, Width = 82 });
            lb.Columns.Add(new DataGridTextColumn { Header = "Path / Registry Key", Binding = new Binding("Path"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            lb.Columns.Add(new DataGridTextColumn { Header = "Reason", Binding = new Binding("Reason"), IsReadOnly = true, Width = 240 });

            Grid.SetRow(lb, 1);
            g.Children.Add(lb);

            bool proceed = false;
            var btnBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var selectHighBtn = new Button { Content = "Tick High Confidence", Margin = new Thickness(0, 0, 8, 0) };
            selectHighBtn.Click += (s, e) => { foreach (var i in items) if (i.CanClean && i.Confidence == "High") i.IsChecked = true; };
            var selectModBtn = new Button { Content = "Tick High + Moderate", Margin = new Thickness(0, 0, 8, 0) };
            selectModBtn.Click += (s, e) => { foreach (var i in items) if (i.CanClean && (i.Confidence == "High" || i.Confidence == "Medium")) i.IsChecked = true; };
            var clearBtn = new Button { Content = "Clear All" };
            clearBtn.Click += (s, e) => { foreach (var i in items) i.IsChecked = false; };
            leftBtns.Children.Add(selectHighBtn);
            leftBtns.Children.Add(selectModBtn);
            leftBtns.Children.Add(clearBtn);
            DockPanel.SetDock(leftBtns, Dock.Left);
            btnBar.Children.Add(leftBtns);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cleanBtn = new Button { Content = "Clean Checked Leftovers", Margin = new Thickness(0, 0, 8, 0) };
            cleanBtn.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
            cleanBtn.Click += (s, e) => { proceed = true; w.DialogResult = true; };
            var skipBtn = new Button { Content = "Skip All", IsCancel = true, Margin = new Thickness(0) };
            skipBtn.Click += (s, e) => { w.DialogResult = false; };
            rightBtns.Children.Add(cleanBtn);
            rightBtns.Children.Add(skipBtn);
            btnBar.Children.Add(rightBtns);

            Grid.SetRow(btnBar, 2);
            g.Children.Add(btnBar);

            w.Content = g;
            w.ShowDialog();

            if (!proceed) return;
            var chosen = items.Where(i => i.IsChecked && i.CanClean).ToList();
            if (chosen.Count == 0) return;

            int recycled, deletedReg;
            BackupEntry regBackup;
            List<string> errors;
            AppUninstaller.CleanLeftovers(chosen, out recycled, out deletedReg, out regBackup, out errors);

            // Locked-leftover recovery: detect holding processes on failed filesystem items and offer close + retry
            var failedFsItems = chosen
                .Where(i => !string.Equals(i.Kind, "Registry", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(i.Kind, "RegistryValue", StringComparison.OrdinalIgnoreCase) &&
                            errors != null && errors.Any(e => e.StartsWith(i.Path + ":", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (failedFsItems.Count > 0)
            {
                var holders = AppUninstaller.FindProcessesHoldingPaths(failedFsItems.Select(i => i.Path));
                if (holders.Any(h => string.IsNullOrEmpty(h.ProtectedReason)))
                {
                    if (OfferCloseProcesses(holders, "Some leftover files/folders are locked by running program(s). Close them and retry recycling?"))
                    {
                        var remainingErrs = new List<string>();
                        foreach (var fi in failedFsItems)
                        {
                            string retryErr;
                            bool retryOk = string.Equals(fi.Kind, "Shortcut", StringComparison.OrdinalIgnoreCase)
                                ? LeftoverGuard.RecycleShortcutSafe(fi.Path, out retryErr)
                                : LeftoverGuard.RecycleSafe(fi.Path, out retryErr);
                            if (retryOk)
                            {
                                recycled++;
                                errors.RemoveAll(e => e.StartsWith(fi.Path + ":", StringComparison.OrdinalIgnoreCase));
                            }
                            else
                            {
                                remainingErrs.Add(fi.Path + ": " + retryErr);
                            }
                        }
                    }
                }
            }

            string res = "Recycled " + recycled + " folder/file item(s)" +
                (deletedReg > 0 ? ", deleted " + deletedReg + " registry item(s) (backup ID: " + (regBackup != null ? regBackup.Id : "saved") + ")" : "") +
                ".";
            if (errors != null && errors.Count > 0)
                res += "\n\nSkipped/blocked (" + errors.Count + "):\n" + string.Join("\n", errors.Take(10));
            Dialogs.Info("Leftover Cleanup Complete", res);
        }
    }
}
