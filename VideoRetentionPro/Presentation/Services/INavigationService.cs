namespace VideoRetentionPro.Presentation.Services;

/// <summary>
/// Servicio de navegación entre vistas del shell principal.
/// Desacopla los ViewModels de la mecánica de pestañas/páginas.
/// </summary>
public interface INavigationService
{
    /// <summary>Navega a la vista correspondiente al ViewModel indicado.</summary>
    void NavigateTo<TViewModel>() where TViewModel : class;

    /// <summary>Navega a la vista por nombre de clave.</summary>
    void NavigateTo(string viewKey);
}
