using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class NvrUserListWindow : Window
{
    public NvrUserListWindow(NvrUserListViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
