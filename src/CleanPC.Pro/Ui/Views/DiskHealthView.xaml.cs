using System.Windows;
using System.Windows.Controls;

namespace CleanPC.Pro.Ui.Views
{
    public partial class DiskHealthView : UserControl
    {
        bool _autoScanned;

        public DiskHealthView()
        {
            InitializeComponent();
        }

        void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as DiskHealthViewModel;
            if (vm == null) return;
            vm.ReloadBenchDrives();
            if (!_autoScanned && vm.Disks.Count == 0 && vm.IsIdle)
            {
                _autoScanned = true;
                vm.RefreshCommand.Execute(null);
            }
        }
    }
}
