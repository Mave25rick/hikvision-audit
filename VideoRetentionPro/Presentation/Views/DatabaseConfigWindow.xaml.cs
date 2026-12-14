using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class DatabaseConfigWindow : Window
{
    public DatabaseConfigWindow(DatabaseConfigViewModel viewModel)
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
