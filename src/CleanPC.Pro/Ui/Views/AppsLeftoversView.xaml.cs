using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui.Views
{
    public partial class AppsLeftoversView : UserControl
    {
        public AppsLeftoversView()
        {
            InitializeComponent();
        }

        static bool IsInside<T>(object src) where T : DependencyObject
        {
            var d = src as DependencyObject;
            while (d != null)
            {
                if (d is T) return true;
                if (d is DataGridRow || d is DataGrid) return false;
                d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                    ? VisualTreeHelper.GetParent(d)
                    : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        void AppsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as InstalledApp;
            if (row != null && !string.IsNullOrEmpty(row.InstallLocation)) Dialogs.Reveal(row.InstallLocation);
        }

        void AppxGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as AppxPackageItem;
            if (row != null && !string.IsNullOrEmpty(row.InstallLocation)) Dialogs.Reveal(row.InstallLocation);
        }

        void LeftoversGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as LeftoverItem;
            if (row == null || string.IsNullOrEmpty(row.Path)) return;
            if (row.Kind == "Registry")
            {
                try { Clipboard.SetText(row.Path); } catch { }
            }
            else if (row.Kind == "Copilot")
            {
                Dialogs.OpenUrl("ms-settings:appsfeatures");
            }
            else
            {
                Dialogs.Reveal(row.Path);
            }
        }

        void QueueCheck_Click(object sender, RoutedEventArgs e)
        {
            CommandManager.InvalidateRequerySuggested();
        }

        void LeftoverCheck_Click(object sender, RoutedEventArgs e)
        {
            CommandManager.InvalidateRequerySuggested();
        }

        void PortablesGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as PortableAppItem;
            if (row != null) Dialogs.Reveal(!string.IsNullOrEmpty(row.MainExePath) ? row.MainExePath : row.FolderPath);
        }
    }
}
