using System;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace VideoRetentionPro.Presentation.Services;

/// <summary>
/// Implementación del servicio de diálogos usando MessageBox de WPF
/// y resolución de ventanas vía DI.
/// </summary>
public class DialogService : IDialogService
{
    private readonly IServiceProvider? _serviceProvider;

    public DialogService(IServiceProvider? serviceProvider = null)
    {
        _serviceProvider = serviceProvider;
    }

    public void ShowMessage(string message, string title)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        if (owner != null && owner.IsVisible)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    public void ShowError(string message, string title)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        if (owner != null && owner.IsVisible)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public bool Confirm(string message, string title)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        var result = (owner != null && owner.IsVisible)
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);

        return result == MessageBoxResult.Yes;
    }

    public bool? ShowDialog<TWindow>() where TWindow : Window
    {
        if (_serviceProvider == null) throw new InvalidOperationException("ServiceProvider no disponible");
        var window = _serviceProvider.GetRequiredService<TWindow>();
        window.Owner = System.Windows.Application.Current?.MainWindow;
        return window.ShowDialog();
    }

    public bool? ShowDialog<TWindow>(object viewModel) where TWindow : Window
    {
        if (_serviceProvider == null) throw new InvalidOperationException("ServiceProvider no disponible");
        var window = _serviceProvider.GetRequiredService<TWindow>();
        window.DataContext = viewModel;
        window.Owner = System.Windows.Application.Current?.MainWindow;
        return window.ShowDialog();
    }
}
