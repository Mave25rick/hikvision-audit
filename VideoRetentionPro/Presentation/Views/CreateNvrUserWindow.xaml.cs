using System;
using System.ComponentModel;
using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class CreateNvrUserWindow : Window
{
    private readonly CreateNvrUserViewModel _viewModel;
    private bool _updatingPassword;

    public CreateNvrUserWindow(CreateNvrUserViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        UserPasswordBox.Password = viewModel.Password ?? string.Empty;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.RequestClose += OnRequestClose;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingPassword) return;
        _updatingPassword = true;
        try
        {
            _viewModel.Password = UserPasswordBox.Password;
        }
        finally
        {
            _updatingPassword = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_updatingPassword || e.PropertyName != nameof(CreateNvrUserViewModel.Password))
            return;

        _updatingPassword = true;
        try
        {
            if (UserPasswordBox.Password != (_viewModel.Password ?? string.Empty))
            {
                UserPasswordBox.Password = _viewModel.Password ?? string.Empty;
            }
        }
        finally
        {
            _updatingPassword = false;
        }
    }

    private void OnRequestClose() => Close();

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.RequestClose -= OnRequestClose;
        (_viewModel as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
