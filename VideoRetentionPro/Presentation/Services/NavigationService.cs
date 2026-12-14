using System;
using System.Collections.Generic;

namespace VideoRetentionPro.Presentation.Services;

/// <summary>
/// Implementación de navegación basada en un diccionario de claves de vista.
/// El shell principal (MainWindow) registra las claves al inicializarse.
/// </summary>
public class NavigationService : INavigationService
{
    private readonly Dictionary<string, Action> _navigators = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, string> _viewModelKeys = new();

    /// <summary>
    /// Registra una clave de vista asociada a una acción de navegación
    /// (por ejemplo, seleccionar una pestaña del TabControl).
    /// </summary>
    public void Register(string viewKey, Action navigateAction)
    {
        _navigators[viewKey] = navigateAction;
    }

    /// <summary>
    /// Asocia un tipo de ViewModel con una clave de vista para permitir
    /// navegación tipada desde otros ViewModels.
    /// </summary>
    public void RegisterViewModel<TViewModel>(string viewKey) where TViewModel : class
    {
        _viewModelKeys[typeof(TViewModel)] = viewKey;
    }

    public void NavigateTo<TViewModel>() where TViewModel : class
    {
        var type = typeof(TViewModel);
        if (_viewModelKeys.TryGetValue(type, out var key))
        {
            NavigateTo(key);
        }
    }

    public void NavigateTo(string viewKey)
    {
        if (_navigators.TryGetValue(viewKey, out var action))
        {
            action();
        }
    }
}
