using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui.Views
{
    public partial class DiskAnalyzerView : UserControl
    {
        DiskNode _ctxNode;
        DiskAnalyzerViewModel _boundVm;

        public DiskAnalyzerView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Treemap.NodeActivated += node =>
            {
                var vm = Vm;
                if (vm != null) vm.ActivateNode(node);
            };
            Treemap.OpenNodeRequested += node =>
            {
                var vm = Vm;
                if (vm != null) vm.OpenNode(node);
            };
            Treemap.RecycleNodeRequested += node =>
            {
                var vm = Vm;
                if (vm != null) vm.RecycleNode(node);
            };
        }

        DiskAnalyzerViewModel Vm { get { return DataContext as DiskAnalyzerViewModel; } }

        void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_boundVm != null && _boundVm.TreemapRefreshHook != null)
                _boundVm.TreemapRefreshHook = null;

            _boundVm = e.NewValue as DiskAnalyzerViewModel;
            if (_boundVm != null)
                _boundVm.TreemapRefreshHook = () => Treemap.RefreshVisuals();
        }

        static DataGridRow FindParentRow(DependencyObject source)
        {
            while (source != null)
            {
                var row = source as DataGridRow;
                if (row != null) return row;
                source = VisualTreeHelper.GetParent(source);
            }
            return null;
        }

        void NodeGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var row = FindParentRow(e.OriginalSource as DependencyObject);
            if (row == null) return;
            var node = row.Item as DiskNode;
            var vm = Vm;
            if (node != null && vm != null)
            {
                vm.ActivateNode(node);
                e.Handled = true;
            }
        }

        void NodeGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var grid = sender as DataGrid;
            var row = FindParentRow(e.OriginalSource as DependencyObject);
            if (row != null && grid != null && row.Item is DiskNode)
                grid.SelectedItem = row.Item;
            var node = (row != null ? row.Item as DiskNode : null) ?? (grid != null ? grid.SelectedItem as DiskNode : null);
            var vm = Vm;
            if (node == null || vm == null)
            {
                e.Handled = true;
                return;
            }
            _ctxNode = node;
            CtxZoom.IsEnabled = node.IsDir;
            CtxOpen.IsEnabled = !string.IsNullOrEmpty(node.FullPath);
            CtxCopy.IsEnabled = !string.IsNullOrEmpty(node.FullPath);
            CtxRecycle.IsEnabled = vm.CanRecycleNode(node);
        }

        void SearchGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var grid = sender as DataGrid;
            var row = FindParentRow(e.OriginalSource as DependencyObject);
            if (row != null && grid != null && row.Item is DiskNode)
                grid.SelectedItem = row.Item;
            var node = (row != null ? row.Item as DiskNode : null) ?? (grid != null ? grid.SelectedItem as DiskNode : null);
            var vm = Vm;
            if (node == null || vm == null)
            {
                e.Handled = true;
                return;
            }
            _ctxNode = node;
            SearchCtxOpen.IsEnabled = !string.IsNullOrEmpty(node.FullPath);
            SearchCtxCopy.IsEnabled = !string.IsNullOrEmpty(node.FullPath);
            SearchCtxRecycle.IsEnabled = vm.CanRecycleNode(node);
        }

        void CtxZoom_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null && _ctxNode != null && _ctxNode.IsDir) vm.ZoomInto(_ctxNode);
        }

        void CtxOpen_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null && _ctxNode != null) vm.OpenNode(_ctxNode);
        }

        void CtxCopy_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null && _ctxNode != null) vm.CopyPath(_ctxNode);
        }

        void CtxRecycle_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null && _ctxNode != null) vm.RecycleNode(_ctxNode);
        }
    }
}
