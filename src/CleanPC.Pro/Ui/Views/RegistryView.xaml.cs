using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui.Views
{
    public partial class RegistryView : UserControl
    {
        public RegistryView()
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

        void TweakCheckBox_Click(object sender, RoutedEventArgs e)
        {
            var cb = sender as CheckBox;
            var tw = cb != null ? cb.DataContext as UxTweak : null;
            var vm = DataContext as RegistryViewModel;
            if (cb == null || tw == null || vm == null) return;
            if (vm.ToggleTweakCommand.CanExecute(tw))
                vm.ToggleTweakCommand.Execute(tw);
            var be = cb.GetBindingExpression(ToggleButton.IsCheckedProperty);
            if (be != null) be.UpdateTarget();
        }

        void BackupsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var row = grid.SelectedItem as BackupEntry;
            if (row != null && !string.IsNullOrEmpty(row.RegPath) && File.Exists(row.RegPath))
                Dialogs.Reveal(row.RegPath);
        }
    }
}
