using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class StoreEditWindow : Window
{
    public StoreEditWindow(StoreEditViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseAction = () =>
        {
            this.DialogResult = viewModel.DialogResult;
            this.Close();
        };
    }
}
