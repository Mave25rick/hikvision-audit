using System;
using System.ComponentModel;
using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class DatabaseConfigWindow : Window
{
    private readonly DatabaseConfigViewModel _viewModel;
    private bool _updatingPassword;

    public DatabaseConfigWindow(DatabaseConfigViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        SqlPasswordBox.Password = viewModel.Password ?? string.Empty;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CloseAction = OnRequestClose;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingPassword) return;
        _updatingPassword = true;
        try
        {
            _viewModel.Password = SqlPasswordBox.Password;
        }
        finally
        {
            _updatingPassword = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_updatingPassword || e.PropertyName != nameof(DatabaseConfigViewModel.Password))
            return;

        _updatingPassword = true;
        try
        {
            if (SqlPasswordBox.Password != (_viewModel.Password ?? string.Empty))
            {
                SqlPasswordBox.Password = _viewModel.Password ?? string.Empty;
            }
        }
        finally
        {
            _updatingPassword = false;
        }
    }

    private void OnRequestClose()
    {
        DialogResult = _viewModel.DialogResult;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CloseAction = null;
        base.OnClosed(e);
    }
}
