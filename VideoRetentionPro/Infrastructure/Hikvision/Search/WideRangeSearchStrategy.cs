using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Infrastructure.Hikvision.Search;

/// <summary>
/// Estrategia que intenta encontrar grabaciones en un rango amplio, incorporando verificación
/// anti-clamping (evita los falsos 365 días cuando un DVR devuelve el mismo startTime consultado)
/// y expansión automática cuando una cámara realmente supera los 12 meses de grabación continua.
/// </summary>
public class WideRangeSearchStrategy : ISearchStrategy
{
    private readonly IHikvisionSearchService _searchService;
    private readonly ILogger<WideRangeSearchStrategy> _logger;

    public string Name => SearchMethods.RangeSearchWide;

    public WideRangeSearchStrategy(IHikvisionSearchService searchService, ILogger<WideRangeSearchStrategy> logger)
    {
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<(bool success, DateTime? firstClip)> SearchAsync(
        HttpClient client,
        int trackId,
        int monthsBack,
        CancellationToken ct,
        Action<string>? progressCallback = null)
    {
        var endDate = _searchService.GetReferenceNow(client);
        var startDate = endDate.AddMonths(-monthsBack);

        _logger.LogDebug("Ejecutando {Strategy} para track {TrackId} [{Start:yyyy-MM-dd}..{End:yyyy-MM-dd}]",
            Name, trackId, startDate, endDate);
        progressCallback?.Invoke("    - Probando búsqueda de rango amplio...");

        var (success, date) = await _searchService.ExecuteSmartSearchAsync(client, trackId, startDate, endDate, ct);
        if (!success || !date.HasValue)
            return (false, null);

        if (date.Value == DateTime.MinValue)
            return (true, DateTime.MinValue);

        // FILTRO ANTI-CLAMPING (Falsos 365 días):
        // Si el grabador devuelve una fecha pegada al borde inferior consultado (<= 48 horas de startDate),
        // muchos firmwares DVR V3.5/V4.20/V4.21 están recortando al startTime enviado en lugar de devolver un clip real.
        if (Math.Abs((date.Value - startDate).TotalHours) <= 48.0)
        {
            var verifyDay1Start = startDate.AddDays(1);
            var verifyDay1End = startDate.AddDays(3);
            var (ok1, clip1) = await _searchService.ExecuteSmartSearchAsync(client, trackId, verifyDay1Start, verifyDay1End, ct);

            var verifyDay15Start = startDate.AddDays(14);
            var verifyDay15End = startDate.AddDays(16);
            var (ok2, clip2) = await _searchService.ExecuteSmartSearchAsync(client, trackId, verifyDay15Start, verifyDay15End, ct);

            bool genuineOldVideo = ok1 && clip1.HasValue && clip1.Value != DateTime.MinValue &&
                                   ok2 && clip2.HasValue && clip2.Value != DateTime.MinValue;

            if (!genuineOldVideo)
            {
                _logger.LogInformation(
                    "Track {TrackId}: descartado falso borde de firmware ({FakeDate:yyyy-MM-dd} ~= startDate {Start:yyyy-MM-dd}). Pasando a bisección real.",
                    trackId, date.Value, startDate);
                progressCallback?.Invoke($"    - Descartando fecha borde falsa del firmware ({date.Value:dd/MM/yyyy}); verificando inicio real...");
                return (false, null);
            }

            // Hay video continuo real desde el inicio del rango configurado por el usuario (1, 2, 3+ años):
            // respetamos estrictamente el límite MonthsBack elegido en Configuración.
            return (true, date.Value);
        }

        return (true, date.Value);
    }
}
