using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class StoreGroupManagementWindow : Window
{
    public StoreGroupManagementWindow(StoreGroupManagementViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseAction = () => this.Close();
    }
}
