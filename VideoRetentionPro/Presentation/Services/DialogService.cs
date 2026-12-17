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

    private static Window? ResolveSafeOwner(Window? targetWindow = null)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return null;

        foreach (Window w in app.Windows)
        {
            if (w.IsActive && w.IsVisible && w.IsLoaded && !ReferenceEquals(w, targetWindow))
            {
                return w;
            }
        }

        var main = app.MainWindow;
        if (main != null && main.IsVisible && main.IsLoaded && !ReferenceEquals(main, targetWindow))
        {
            return main;
        }

        return null;
    }

    public void ShowMessage(string message, string title)
    {
        var owner = ResolveSafeOwner();
        if (owner != null)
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
        var owner = ResolveSafeOwner();
        if (owner != null)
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
        var owner = ResolveSafeOwner();
        var result = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);

        return result == MessageBoxResult.Yes;
    }

    public bool? ShowDialog<TWindow>() where TWindow : Window
    {
        if (_serviceProvider == null) throw new InvalidOperationException("ServiceProvider no disponible");
        var window = _serviceProvider.GetRequiredService<TWindow>();
        var owner = ResolveSafeOwner(window);
        if (owner != null)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return window.ShowDialog();
    }

    public bool? ShowDialog<TWindow>(object viewModel) where TWindow : Window
    {
        if (_serviceProvider == null) throw new InvalidOperationException("ServiceProvider no disponible");
        var window = _serviceProvider.GetRequiredService<TWindow>();
        window.DataContext = viewModel;
        var owner = ResolveSafeOwner(window);
        if (owner != null)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return window.ShowDialog();
    }
}
