using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Infrastructure.Hikvision.Search;

/// <summary>
/// Estrategia de respaldo que busca grabaciones mes por mes desde el pasado hacia el presente,
/// alineada con el reloj del grabador y protegida contra clamping en el inicio del mes.
/// </summary>
public class MonthlySearchStrategy : ISearchStrategy
{
    private readonly IHikvisionSearchService _searchService;
    private readonly ILogger<MonthlySearchStrategy> _logger;

    public string Name => SearchMethods.MonthlySearchComplete;

    public MonthlySearchStrategy(IHikvisionSearchService searchService, ILogger<MonthlySearchStrategy> logger)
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
        var referenceNow = _searchService.GetReferenceNow(client);
        var startDate = referenceNow.AddMonths(-monthsBack);

        _logger.LogDebug("Ejecutando {Strategy} escalonada para track {TrackId}", Name, trackId);

        for (int monthOffset = 0; monthOffset < monthsBack; monthOffset++)
        {
            ct.ThrowIfCancellationRequested();

            var monthStart = startDate.AddMonths(monthOffset);
            var monthEnd = monthStart.AddMonths(1);
            if (monthEnd > referenceNow) monthEnd = referenceNow;

            _logger.LogDebug("Buscando en mes: {Month:yyyy-MM}", monthStart);
            progressCallback?.Invoke($"    - Escaneando mes: {monthStart:yyyy-MM}");

            var (success, date) = await _searchService.ExecuteSmartSearchAsync(client, trackId, monthStart, monthEnd, ct);
            if (success && date.HasValue)
            {
                if (date.Value == DateTime.MinValue)
                    return (true, DateTime.MinValue);

                // Anti-clamping mensual: si devolvió el primer instante exacto del primer mes consultado,
                // confirmar que realmente exista grabación dentro de ese mes.
                if (monthOffset == 0 && Math.Abs((date.Value - monthStart).TotalHours) <= 24.0)
                {
                    var (innerOk, innerClip) = await _searchService.ExecuteSmartSearchAsync(
                        client, trackId, monthStart.AddDays(1), monthEnd, ct);
                    if (innerOk && innerClip == null)
                        continue;
                    if (innerOk && innerClip.HasValue)
                        return (true, innerClip.Value);
                }

                return (true, date);
            }
        }

        return (false, null);
    }
}
