using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Infrastructure.Hikvision.Search;

/// <summary>
/// Estrategia de búsqueda binaria que optimiza el número de peticiones HTTP (~9 peticiones para 365 días),
/// alineada con el reloj del grabador y protegida contra clamping en el extremo izquierdo del subrango.
/// </summary>
public class BinarySearchStrategy : ISearchStrategy
{
    private readonly IHikvisionSearchService _searchService;
    private readonly ILogger<BinarySearchStrategy> _logger;

    public string Name => SearchMethods.BinarySearch;

    public BinarySearchStrategy(IHikvisionSearchService searchService, ILogger<BinarySearchStrategy> logger)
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
        _logger.LogDebug("Ejecutando {Strategy} para track {TrackId}", Name, trackId);
        progressCallback?.Invoke($"    - Probando búsqueda binaria ({monthsBack} meses)...");

        var endDate = _searchService.GetReferenceNow(client);
        var startDate = endDate.AddMonths(-monthsBack);

        var (probeOk, hasRecordings, overallFirstClip) = await TryRangeSearchAsync(client, trackId, startDate, endDate, ct);
        if (!probeOk)
        {
            return (false, null);
        }

        if (!hasRecordings || overallFirstClip == null)
        {
            _logger.LogDebug("No se encontraron grabaciones en el rango general.");
            return (true, null);
        }

        if (overallFirstClip == DateTime.MinValue)
        {
            return (true, DateTime.MinValue);
        }

        DateTime low = startDate;
        DateTime high = endDate;
        DateTime? bestFirstClip = null;
        const double toleranceDays = 1.0;

        while ((high - low).TotalDays > toleranceDays)
        {
            ct.ThrowIfCancellationRequested();

            double totalSpan = (high - low).TotalDays;
            DateTime mid = low.AddDays(totalSpan / 2.0);

            _logger.LogDebug("Búsqueda binaria rango: [{Low:yyyy-MM-dd} a {Mid:yyyy-MM-dd}]. Span: {Span:F1}d", low, mid, totalSpan);
            progressCallback?.Invoke($"    - Dividiendo rango... Prueba: {low:yyyy-MM-dd} a {mid:yyyy-MM-dd}");

            var (ok, hasRecs, firstClip) = await TryRangeSearchAsync(client, trackId, low, mid, ct);
            if (!ok)
            {
                // Error HTTP transitorio: no descartar la mitad izquierda como vacía; abortar estrategia para fallback seguro
                return bestFirstClip.HasValue ? (true, bestFirstClip) : (false, null);
            }

            if (hasRecs && firstClip != null)
            {
                if (firstClip == DateTime.MinValue)
                    return (true, DateTime.MinValue);

                // Si el firmware recorta la respuesta al borde inferior solicitado, validar con un subrango interno
                if (totalSpan > 4.0 && Math.Abs((firstClip.Value - low).TotalHours) <= 24.0)
                {
                    var (innerOk, hasInner, innerClip) = await TryRangeSearchAsync(client, trackId, low.AddDays(1), mid, ct);
                    if (!innerOk)
                    {
                        return bestFirstClip.HasValue ? (true, bestFirstClip) : (false, null);
                    }

                    if (!hasInner || innerClip == null)
                    {
                        low = mid;
                        if (bestFirstClip.HasValue && bestFirstClip.Value < low)
                            bestFirstClip = null;
                        continue;
                    }
                    firstClip = innerClip;
                }

                high = mid;
                bestFirstClip = firstClip;
            }
            else
            {
                low = mid;
                if (bestFirstClip.HasValue && bestFirstClip.Value < low)
                    bestFirstClip = null;
            }
        }

        if (!bestFirstClip.HasValue)
        {
            var (tailOk, tailHas, tailClip) = await TryRangeSearchAsync(client, trackId, low, high, ct);
            if (!tailOk || !tailHas || tailClip == null)
                return (false, null);
            return (true, tailClip);
        }

        return (true, bestFirstClip.Value);
    }

    private async Task<(bool requestOk, bool hasRecordings, DateTime? firstClip)> TryRangeSearchAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        var (success, date) = await _searchService.ExecuteSmartSearchAsync(client, trackId, start, end, ct);
        return (success, success && date != null, date);
    }
}
