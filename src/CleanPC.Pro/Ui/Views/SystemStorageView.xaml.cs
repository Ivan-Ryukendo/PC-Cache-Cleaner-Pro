using System.Windows;
using System.Windows.Controls;

namespace CleanPC.Pro.Ui.Views
{
    public partial class SystemStorageView : UserControl
    {
        bool _autoRefreshed;

        public SystemStorageView()
        {
            InitializeComponent();
        }

        void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as SystemStorageViewModel;
            if (vm == null) return;
            vm.ReloadDrives();
            if (!_autoRefreshed && vm.IsIdle)
            {
                _autoRefreshed = true;
                vm.RefreshOverviewCommand.Execute(null);
            }
        }
    }
}
