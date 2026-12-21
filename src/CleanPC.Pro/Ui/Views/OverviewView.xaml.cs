using System.Windows;
using System.Windows.Controls;

namespace CleanPC.Pro.Ui.Views
{
    public partial class OverviewView : UserControl
    {
        public OverviewView()
        {
            InitializeComponent();
        }

        void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as OverviewViewModel;
            if (vm != null)
                vm.RefreshSnapshot();
        }
    }
}
