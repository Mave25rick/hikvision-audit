using System;
using System.Windows;

namespace VideoRetentionPro.Presentation.Services;

/// <summary>
/// Servicio para mostrar diálogos modales y mensajes desde los ViewModels
/// sin acoplarlos a clases concretas de ventana.
/// </summary>
public interface IDialogService
{
    /// <summary>Muestra un mensaje informativo.</summary>
    void ShowMessage(string message, string title);

    /// <summary>Muestra un mensaje de error.</summary>
    void ShowError(string message, string title);

    /// <summary>Pide confirmación al usuario. Retorna true si acepta.</summary>
    bool Confirm(string message, string title);

    /// <summary>
    /// Abre una ventana de diálogo modal del tipo indicado, resuelta vía DI.
    /// Retorna true si el diálogo cerró con resultado positivo.
    /// </summary>
    bool? ShowDialog<TWindow>() where TWindow : Window;

    /// <summary>
    /// Abre una ventana de diálogo modal del tipo indicado pasando un ViewModel
    /// como DataContext. Retorna true si el diálogo cerró con resultado positivo.
    /// </summary>
    bool? ShowDialog<TWindow>(object viewModel) where TWindow : Window;
}
