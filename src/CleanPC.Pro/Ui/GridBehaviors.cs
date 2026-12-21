using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace CleanPC.Pro.Ui
{
    /// <summary>Attached behaviors for DataGrid views so they need no code-behind in MainWindow.</summary>
    public static class GridBehaviors
    {
        public static readonly DependencyProperty ToggleOnSpaceProperty = DependencyProperty.RegisterAttached(
            "ToggleOnSpace", typeof(bool), typeof(GridBehaviors), new PropertyMetadata(false, OnToggleOnSpaceChanged));

        public static bool GetToggleOnSpace(DependencyObject obj) { return (bool)obj.GetValue(ToggleOnSpaceProperty); }
        public static void SetToggleOnSpace(DependencyObject obj, bool value) { obj.SetValue(ToggleOnSpaceProperty, value); }

        public static readonly DependencyProperty DoubleClickTargetProperty = DependencyProperty.RegisterAttached(
            "DoubleClickTarget", typeof(bool), typeof(GridBehaviors), new PropertyMetadata(false, OnDoubleClickTargetChanged));

        public static bool GetDoubleClickTarget(DependencyObject obj) { return (bool)obj.GetValue(DoubleClickTargetProperty); }
        public static void SetDoubleClickTarget(DependencyObject obj, bool value) { obj.SetValue(DoubleClickTargetProperty, value); }

        public static readonly DependencyProperty DoubleClickCommandProperty = DependencyProperty.RegisterAttached(
            "DoubleClickCommand", typeof(ICommand), typeof(GridBehaviors), new PropertyMetadata(null));

        public static ICommand GetDoubleClickCommand(DependencyObject obj) { return (ICommand)obj.GetValue(DoubleClickCommandProperty); }
        public static void SetDoubleClickCommand(DependencyObject obj, ICommand value) { obj.SetValue(DoubleClickCommandProperty, value); }

        public static readonly DependencyProperty SyncSelectedItemsProperty = DependencyProperty.RegisterAttached(
            "SyncSelectedItems", typeof(bool), typeof(GridBehaviors), new PropertyMetadata(false, OnSyncSelectedItemsChanged));

        public static bool GetSyncSelectedItems(DependencyObject obj) { return (bool)obj.GetValue(SyncSelectedItemsProperty); }
        public static void SetSyncSelectedItems(DependencyObject obj, bool value) { obj.SetValue(SyncSelectedItemsProperty, value); }

        static void OnToggleOnSpaceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var g = d as DataGrid;
            if (g == null) return;
            g.PreviewKeyDown -= OnGridKeyDown;
            if ((bool)e.NewValue) g.PreviewKeyDown += OnGridKeyDown;
        }

        static void OnDoubleClickTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var g = d as DataGrid;
            if (g == null) return;
            g.MouseDoubleClick -= OnGridDoubleClick;
            g.PreviewKeyDown -= OnGridKeyDown;
            if ((bool)e.NewValue)
            {
                g.MouseDoubleClick += OnGridDoubleClick;
                g.PreviewKeyDown += OnGridKeyDown;
            }
            else if (GetToggleOnSpace(g))
            {
                g.PreviewKeyDown += OnGridKeyDown;
            }
        }

        static void OnSyncSelectedItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var g = d as DataGrid;
            if (g == null) return;
            g.SelectionChanged -= OnSelectionChanged;
            if ((bool)e.NewValue) g.SelectionChanged += OnSelectionChanged;
        }

        static void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            var g = sender as DataGrid;
            if (g == null || e.OriginalSource is TextBox) return;

            if (GetToggleOnSpace(g) && e.Key == Key.Space && !(e.OriginalSource is CheckBox))
            {
                var sel = g.SelectedItems.OfType<ITickable>().ToList();
                if (sel.Count == 0) return;
                bool v = !sel[0].IsChecked;
                foreach (var s in sel) s.IsChecked = v;
                e.Handled = true;
            }
            else if (GetDoubleClickTarget(g) && e.Key == Key.Enter && !(e.OriginalSource is ButtonBase))
            {
                var t = g.SelectedItem as Target;
                if (t != null)
                {
                    InvokeTargetAction(g, t);
                    e.Handled = true;
                }
            }
        }

        static void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var g = sender as DataGrid;
            if (g == null || IsInside<ButtonBase>(e.OriginalSource) || IsInside<DataGridColumnHeader>(e.OriginalSource)) return;
            var t = g.SelectedItem as Target;
            if (t != null) InvokeTargetAction(g, t);
        }

        static void InvokeTargetAction(DataGrid g, Target t)
        {
            var cmd = GetDoubleClickCommand(g);
            if (cmd != null)
            {
                if (cmd.CanExecute(t)) cmd.Execute(t);
                return;
            }
            var cvm = g.DataContext as CleanupViewModel;
            if (cvm != null) cvm.ShowDetails(t);
        }

        static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var g = sender as DataGrid;
            if (g == null) return;
            var svm = g.DataContext as StartupViewModel;
            if (svm == null) return;
            svm.SelectedItems = g.SelectedItems.Cast<object>().ToList();
            svm.Selected = g.SelectedItem as StartupEntry;
        }

        static bool IsInside<T>(object src) where T : DependencyObject
        {
            var d = src as DependencyObject;
            while (d != null)
            {
                if (d is T) return true;
                if (d is DataGridRow || d is DataGrid) return false;
                d = (d is Visual || d is Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }
    }
}
