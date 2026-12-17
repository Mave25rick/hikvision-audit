using System.Windows.Controls;
using System.Windows.Input;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class StoreManagementView : UserControl
{
    public StoreManagementView()
    {
        InitializeComponent();
    }

    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid ||
            ItemsControl.ContainerFromElement(grid, e.OriginalSource as System.Windows.DependencyObject) is not DataGridRow ||
            e.OriginalSource is System.Windows.Controls.Primitives.ToggleButton)
        {
            return;
        }

        if (DataContext is StoreManagementViewModel vm && vm.SelectedStore != null)
        {
            if (vm.EditStoreCommand.CanExecute(null))
            {
                vm.EditStoreCommand.Execute(null);
            }
        }
    }
}
