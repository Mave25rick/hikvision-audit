using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class NvrUserDetailWindow : Window
{
    public NvrUserDetailViewModel ViewModel => (NvrUserDetailViewModel)DataContext;

    public NvrUserDetailWindow(NvrUserDetailViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += () => Close();
    }
}
