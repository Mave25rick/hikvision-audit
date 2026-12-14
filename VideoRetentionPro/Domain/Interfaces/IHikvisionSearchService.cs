using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Interfaz para la ejecución de búsquedas de bajo nivel en NVRs Hikvision.
/// Esta interfaz ayuda a romper dependencias circulares permitiendo que las
/// estrategias se ejecuten sin depender del servicio de API completo.
/// </summary>
public interface IHikvisionSearchService
{
    /// <summary>
    /// Ejecuta una petición de búsqueda de grabaciones.
    /// </summary>
    Task<(bool success, DateTime? firstClip)> ExecuteSearchAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        bool includeMetadata,
        bool useAlternativeTrackFormat,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ejecuta una búsqueda probando automáticamente las variantes de formato que
    /// entiende el NVR (metadata / formato de track), pero recordando por NVR cuál
    /// funcionó. Tras confirmar el "dialecto" del equipo, emite una sola petición por
    /// rango en lugar de sondear las 4 combinaciones, reduciendo drásticamente el número
    /// de llamadas HTTP (crítico en búsqueda binaria y mensual).
    /// </summary>
    Task<(bool success, DateTime? firstClip)> ExecuteSmartSearchAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifica rápidamente si existen grabaciones en una ventana de tiempo específica.
    /// Retorna si hay grabaciones y la fecha del clip representativo encontrado.
    /// </summary>
    Task<(bool hasRecordings, DateTime? clipDate)> HasRecordingsInRangeAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Encuentra la grabación más reciente (último clip) para un canal,
    /// permitiendo determinar si la cámara está activa hoy o cuándo se detuvo.
    /// </summary>
    Task<DateTime?> FindLatestRecordingAsync(
        HttpClient client,
        int trackId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra la hora actual reportada por el grabador para alinear todas las consultas
    /// de búsqueda del host con su reloj interno real.
    /// </summary>
    void RegisterDeviceClock(HttpClient client, DateTime deviceWallClockUtc) { }

    /// <summary>
    /// Devuelve la hora actual de referencia del grabador (o DateTime.UtcNow si no se registró reloj del equipo).
    /// </summary>
    DateTime GetReferenceNow(HttpClient client) => DateTime.UtcNow;

    /// <summary>
    /// Localiza el inicio real del ciclo continuo de sobrescritura caminando hacia atrás desde
    /// el último clip conocido, descartando clamping de firmware y clips antiguos aislados
    /// separados por un vacío continuo mayor o igual a <paramref name="minOrphanGapDays"/> días.
    /// </summary>
    Task<(DateTime? cycleStart, bool skippedOrphan)> FindActiveCycleStartAsync(
        HttpClient client,
        int trackId,
        DateTime latestClip,
        DateTime? candidateFirstClip,
        int maxMonthsBack,
        int minOrphanGapDays = 14,
        CancellationToken cancellationToken = default,
        Action<string>? progressCallback = null)
        => Task.FromResult((candidateFirstClip, false));
}
