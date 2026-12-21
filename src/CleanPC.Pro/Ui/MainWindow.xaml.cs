using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CleanPC.Pro.Ui.Views;

namespace CleanPC.Pro.Ui
{
    public partial class MainWindow : Window
    {
        readonly MainViewModel _vm;
        readonly Dictionary<string, UserControl> _viewCache = new Dictionary<string, UserControl>(StringComparer.OrdinalIgnoreCase);

        public MainWindow(CliArgs args)
        {
            InitializeComponent();
            Title = AppInfo.Name + " " + AppInfo.InformationalVersion;
            UiIcon.Apply(this);
            _vm = new MainViewModel();
            DataContext = _vm;
            _vm.NavChanged = ShowPage;
            PreviewKeyDown += OnShortcut;
            if (args != null && !string.IsNullOrEmpty(args.Tab)) _vm.Navigate(args.Tab);
            ShowPage(_vm.SelectedNav);
            Loaded += (s, e) =>
            {
                _vm.Start();
                if (args != null && args.AutoScan) AutoScan();
                if (args != null && !string.IsNullOrEmpty(args.DemoLockDir)) _vm.Cleanup.DemoClean(args.DemoLockDir);
            };
            Closing += OnClosing;
        }

        UserControl CreateView(NavItem item)
        {
            switch (item.Id)
            {
                case "overview":  return new OverviewView();
                case "cleanup":   return new CleanupView();
                case "growth":    return new GrowthView();
                case "space":     return new SpaceHistoryView();
                case "diskhealth":return new DiskHealthView();
                case "analyzer":  return new DiskAnalyzerView();
                case "sysstorage":return new SystemStorageView();
                case "owners":    return new OwnersView();
                case "startup":   return new StartupView();
                case "apps":      return new AppsLeftoversView();
                case "monitor":   return new InstallMonitorView();
                case "registry":  return new RegistryView();
                case "security":  return new SecurityView();
                case "report":    return new ReportView();
                case "profiles":  return new ProfilesView();
                case "large":     return new LargeFilesView();
                case "dups":      return new DuplicatesView();
                case "dev":       return new DevProjectsView();
                case "relocator": return new RelocatorView();
                case "settings":  return new SettingsView();
                default:          return new CleanupView();
            }
        }

        void ShowPage(NavItem item)
        {
            if (item == null) return;
            UserControl view;
            if (!_viewCache.TryGetValue(item.Id, out view))
            {
                view = CreateView(item);
                view.DataContext = item.ViewModel;
                _viewCache[item.Id] = view;
            }
            PageHost.Content = view;
        }

        void OnShortcut(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.B && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                _vm.ToggleSidebarCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (_vm.SidebarCollapsed) _vm.SidebarCollapsed = false;
                NavFilterBox.Focus();
                NavFilterBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F6)
            {
                if (SidebarList.IsKeyboardFocusWithin) PageHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                else if (PageHost.IsKeyboardFocusWithin && DriveBar.IsVisible) DriveBar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                else SidebarList.Focus();
                e.Handled = true;
            }
        }

        void AutoScan()
        {
            _vm.Large.ScanCommand.Execute(null); _vm.Startup.RefreshCommand.Execute(null); _vm.Security.RunCommand.Execute(null);
            _vm.Profiles.ScanCommand.Execute(null); _vm.Dev.ScanCommand.Execute(null);
        }

        /// <summary>Used by the post-clean popup: bring the window forward on the Cleanup page (where the Locked files panel is).</summary>
        public void ShowCleanupTab()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            _vm.Navigate("cleanup");
            Activate();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (_vm.Cleanup.IsCleaning)
            {
                e.Cancel = true;
                _vm.Cleanup.Cancel();
                _vm.Status = "Cleaning is running - it will stop after the current item; close the window again afterwards.";
                return;
            }
            _vm.StopCommand.Execute(null);
        }
    }
}
