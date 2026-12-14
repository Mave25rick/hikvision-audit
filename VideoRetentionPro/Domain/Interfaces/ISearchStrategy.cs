using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Interfaz para definir estrategias de búsqueda de grabaciones en NVR Hikvision.
/// Permite implementar diferentes algoritmos (rango amplio, mensual, con/sin metadata).
/// </summary>
public interface ISearchStrategy
{
    /// <summary>
    /// Nombre identificativo de la estrategia.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Ejecuta la estrategia de búsqueda.
    /// </summary>
    /// <param name="client">HttpClient autenticado</param>
    /// <param name="trackId">ID del track a buscar</param>
    /// <param name="monthsBack">Cuántos meses hacia atrás buscar</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>Tupla con éxito y fecha del primer clip encontrado</returns>
    Task<(bool success, DateTime? firstClip)> SearchAsync(HttpClient client, int trackId, int monthsBack, CancellationToken cancellationToken, Action<string>? progressCallback = null);
}
