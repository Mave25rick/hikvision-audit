using System;
using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class NvrUserDetailWindow : Window
{
    private readonly NvrUserDetailViewModel _viewModel;
    public NvrUserDetailViewModel ViewModel => _viewModel;

    public NvrUserDetailWindow(NvrUserDetailViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;
    }

    private void OnRequestClose() => Close();

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.RequestClose -= OnRequestClose;
        (_viewModel as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
