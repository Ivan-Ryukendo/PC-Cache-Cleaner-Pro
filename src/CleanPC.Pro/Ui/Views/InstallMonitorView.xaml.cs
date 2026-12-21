using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui.Views
{
    public partial class InstallMonitorView : UserControl
    {
        public InstallMonitorView()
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

        void ItemsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var item = grid.SelectedItem as InstallTraceItem;
            if (item != null && !string.Equals(item.Kind, "Registry", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(item.Path))
                Dialogs.Reveal(item.Path);
        }
    }
}
