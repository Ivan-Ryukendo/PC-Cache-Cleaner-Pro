using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui.Views
{
    public partial class GrowthView : UserControl
    {
        public GrowthView()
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

        void FolderGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as GrowingFolderRow;
            if (row != null && !string.IsNullOrEmpty(row.Path)) Dialogs.Reveal(row.Path);
        }

        void FileGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as FileRow;
            if (row != null && !string.IsNullOrEmpty(row.Path)) Dialogs.Reveal(row.Path);
        }

        void AppGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as RecentAppRow;
            if (row != null && !string.IsNullOrEmpty(row.InstallLocation)) Dialogs.Reveal(row.InstallLocation);
        }
    }
}
