using VideoRetentionPro.Infrastructure.Hikvision.Retry;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Infrastructure.Hikvision.Search;

/// <summary>
/// Servicio especializado en la ejecución de peticiones de búsqueda de grabaciones.
/// Incluye serialización por grabador para evitar errores HTTP 500 en DVRs, alineación con
/// el reloj interno del equipo, bisección hacia la derecha para LastClip y detección del
/// ciclo activo real de sobrescritura (anti-clamping y anti-clips huérfanos bloqueados).
/// </summary>
public class HikvisionSearchService : IHikvisionSearchService
{
    private readonly AppSettings _appSettings;
    private readonly HikvisionXmlParser _xmlParser;
    private readonly ILogger<HikvisionSearchService> _logger;

    private static readonly (bool meta, bool alt)[] DefaultVariants =
    {
        (false, false),
        (false, true),
        (true, false),
        (true, true)
    };

    /// <summary>
    /// "Dialecto" confirmado por NVR (clave: BaseAddress).
    /// </summary>
    private readonly ConcurrentDictionary<string, (bool meta, bool alt)> _confirmedVariant = new();

    /// <summary>
    /// Semáforo por grabador (clave: BaseAddress) para serializar consultas a ISAPI/ContentMgmt/search.
    /// El motor de índice de disco de los DVRs Hikvision devuelve HTTP 500 InternalServerError si recibe
    /// búsquedas concurrentes desde varios canales del mismo equipo al mismo tiempo.
    /// </summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _hostSearchLocks = new();

    /// <summary>
    /// Desfase entre el reloj interno del grabador y DateTime.UtcNow del servidor.
    /// </summary>
    private readonly ConcurrentDictionary<string, TimeSpan> _deviceClockOffsets = new();

    public HikvisionSearchService(
        AppSettings appSettings,
        HikvisionXmlParser xmlParser,
        ILogger<HikvisionSearchService> logger)
    {
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _xmlParser = xmlParser ?? throw new ArgumentNullException(nameof(xmlParser));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public void RegisterDeviceClock(HttpClient client, DateTime deviceWallClockUtc)
    {
        var key = GetHostKey(client);
        if (string.IsNullOrEmpty(key)) return;

        var normalized = DateTime.SpecifyKind(deviceWallClockUtc, DateTimeKind.Utc);
        _deviceClockOffsets[key] = normalized - DateTime.UtcNow;
    }

    /// <inheritdoc />
    public DateTime GetReferenceNow(HttpClient client)
    {
        var key = GetHostKey(client);
        if (!string.IsNullOrEmpty(key) && _deviceClockOffsets.TryGetValue(key, out var offset))
        {
            return DateTime.SpecifyKind(DateTime.UtcNow + offset, DateTimeKind.Utc);
        }

        // Si no se registró reloj del dispositivo, usar DateTime.UtcNow por compatibilidad estándar
        return DateTime.UtcNow;
    }

    /// <inheritdoc />
    public async Task<(bool success, DateTime? firstClip)> ExecuteSearchAsync(
        HttpClient client,
        int trackId,
        DateTime startUtc,
        DateTime endUtc,
        bool includeMetadata,
        bool useAlternativeTrackFormat,
        CancellationToken cancellationToken = default)
    {
        if (endUtc <= startUtc)
            return (true, null);

        var searchXml = _xmlParser.BuildSearchRequestXml(trackId, startUtc, endUtc, includeMetadata, useAlternativeTrackFormat);
        var hostLock = GetHostLock(client);

        await hostLock.WaitAsync(cancellationToken);
        try
        {
            using var response = await SendRequestWithRetryAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, "ISAPI/ContentMgmt/search")
                {
                    Content = new StringContent(searchXml, System.Text.Encoding.UTF8, "application/xml")
                };
                return client.SendAsync(request, cancellationToken);
            }, cancellationToken);

            if (response?.IsSuccessStatusCode != true)
                return (false, null);

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            return _xmlParser.ParseSearchResponse(responseContent);
        }
        finally
        {
            hostLock.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Semántica tri-valuada:
    /// - (true, DateTime) => Se encontró grabación en el rango.
    /// - (true, null)     => El grabador respondió válidamente que NO hay grabaciones en el rango.
    /// - (false, null)    => Fallo de transporte/HTTP 500/parseo (NO debe asumirse como ausencia de video).
    /// </remarks>
    public async Task<(bool success, DateTime? firstClip)> ExecuteSmartSearchAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        if (end <= start)
            return (true, null);

        var key = GetHostKey(client);

        if (!string.IsNullOrEmpty(key) && _confirmedVariant.TryGetValue(key, out var known))
        {
            var (ok, date) = await ExecuteSearchAsync(client, trackId, start, end, known.meta, known.alt, cancellationToken);
            if (ok)
                return (true, date);

            // Reintentar una vez el dialecto confirmado tras una breve pausa ante errores transitorios del grabador
            await Task.Delay(350, cancellationToken);
            var (retryOk, retryDate) = await ExecuteSearchAsync(client, trackId, start, end, known.meta, known.alt, cancellationToken);
            return retryOk ? (true, retryDate) : (false, null);
        }

        // Probar variantes conocidas de metadatos hasta identificar el dialecto aceptado por el grabador
        bool anySuccessResponse = false;
        foreach (var (meta, alt) in DefaultVariants)
        {
            var (ok, date) = await ExecuteSearchAsync(client, trackId, start, end, meta, alt, cancellationToken);
            if (ok)
            {
                anySuccessResponse = true;
                if (date != null)
                {
                    if (!string.IsNullOrEmpty(key))
                        _confirmedVariant[key] = (meta, alt);
                    return (true, date);
                }
            }
        }

        return anySuccessResponse ? (true, null) : (false, null);
    }

    /// <inheritdoc />
    public async Task<(bool hasRecordings, DateTime? clipDate)> HasRecordingsInRangeAsync(
        HttpClient client,
        int trackId,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        var (success, date) = await ExecuteSmartSearchAsync(client, trackId, start, end, cancellationToken);
        return (success && date.HasValue && date.Value != DateTime.MinValue, date);
    }

    /// <inheritdoc />
    public async Task<DateTime?> FindLatestRecordingAsync(
        HttpClient client,
        int trackId,
        CancellationToken cancellationToken = default)
    {
        var now = GetReferenceNow(client);

        // 1. Sondeo rápido de las últimas 6 horas (cámara grabando hoy activamente)
        var (has6h, date6h) = await HasRecordingsInRangeAsync(client, trackId, now.AddHours(-6), now, cancellationToken);
        if (has6h && date6h.HasValue)
            return now; // Cámara activa en las últimas horas

        // 2. Sondeo de las últimas 24 horas
        var (has24h, date24h) = await HasRecordingsInRangeAsync(client, trackId, now.AddHours(-24), now.AddHours(-6), cancellationToken);
        if (has24h && date24h.HasValue)
        {
            return await BisectLatestClipInWindowAsync(client, trackId, date24h.Value, now.AddHours(-6), toleranceHours: 1.0, cancellationToken);
        }

        // 3. Ventanas disjuntas hacia atrás acotadas estrictamente al rango MonthsBack configurado por el usuario
        //    (1 año = 12m, 2 años = 24m, 3 años = 36m, hasta 120m), seguidas de bisección hacia el extremo DERECHO.
        var configuredFloor = now.AddMonths(-Math.Max(1, _appSettings.MonthsBack));
        var rawCutoffs = new List<DateTime>
        {
            now.AddHours(-24),
            now.AddHours(-72),
            now.AddDays(-7),
            now.AddDays(-30),
            now.AddDays(-90),
            now.AddDays(-180),
            now.AddDays(-365),
            now.AddDays(-540),
            now.AddDays(-730),
            now.AddDays(-1095),
            now.AddDays(-1460),
            now.AddDays(-1825),
            now.AddDays(-3650)
        };

        var historicalBrackets = new List<(DateTime start, DateTime end)>();
        DateTime prevEnd = now.AddHours(-24);
        for (int i = 1; i < rawCutoffs.Count && prevEnd > configuredFloor; i++)
        {
            var nextStart = rawCutoffs[i] < configuredFloor ? configuredFloor : rawCutoffs[i];
            if (prevEnd > nextStart)
            {
                historicalBrackets.Add((nextStart, prevEnd));
                prevEnd = nextStart;
            }
        }
        if (prevEnd > configuredFloor)
        {
            historicalBrackets.Add((configuredFloor, prevEnd));
        }

        foreach (var (bracketStart, bracketEnd) in historicalBrackets)
        {
            var (hasClip, firstInBracket) = await HasRecordingsInRangeAsync(client, trackId, bracketStart, bracketEnd, cancellationToken);
            if (hasClip && firstInBracket.HasValue)
            {
                var low = firstInBracket.Value > bracketStart && firstInBracket.Value < bracketEnd
                    ? firstInBracket.Value
                    : bracketStart;
                return await BisectLatestClipInWindowAsync(client, trackId, low, bracketEnd, toleranceHours: 2.0, cancellationToken);
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<(DateTime? cycleStart, bool skippedOrphan)> FindActiveCycleStartAsync(
        HttpClient client,
        int trackId,
        DateTime latestClip,
        DateTime? candidateFirstClip,
        int maxMonthsBack,
        int minOrphanGapDays = 14,
        CancellationToken cancellationToken = default,
        Action<string>? progressCallback = null)
    {
        int gapDays = Math.Max(7, minOrphanGapDays);

        // 1. Si ya tenemos un candidato válido (no descartado por clamping) y está cerca del último clip, es válido directo.
        if (candidateFirstClip.HasValue && candidateFirstClip.Value != DateTime.MinValue)
        {
            double spanDays = (latestClip - candidateFirstClip.Value).TotalDays;
            if (spanDays <= gapDays + 2)
            {
                return (candidateFirstClip.Value, false);
            }

            // Verificar en 1 sola petición si en los 'gapDays' inmediatamente posteriores al candidato hay continuidad.
            // Si hay grabación en [candidateFirstClip + 1d, candidateFirstClip + 1d + gapDays], NO es un clip aislado.
            var verifyStart = candidateFirstClip.Value.AddDays(1);
            var verifyEnd = verifyStart.AddDays(gapDays);
            if (verifyEnd > latestClip) verifyEnd = latestClip;

            var (ok, nextClip) = await ExecuteSmartSearchAsync(client, trackId, verifyStart, verifyEnd, cancellationToken);
            if (!ok)
            {
                // Si hubo error de transporte HTTP, no castigar el candidato válido conocido
                return (candidateFirstClip.Value, false);
            }

            if (nextClip.HasValue && nextClip.Value != DateTime.MinValue)
            {
                // El candidato tampoco está clavado exactamente al inicio de la consulta o ya pasó validación:
                // verificamos un punto intermedio adicional si el rango es muy largo (>150 días) por si hubiera un bloque viejo aislado de 2 días.
                if (spanDays > 150)
                {
                    var midCheckStart = candidateFirstClip.Value.AddDays(gapDays + 2);
                    var midCheckEnd = midCheckStart.AddDays(gapDays);
                    if (midCheckEnd < latestClip)
                    {
                        var (midOk, midClip) = await ExecuteSmartSearchAsync(client, trackId, midCheckStart, midCheckEnd, cancellationToken);
                        if (!midOk || (midClip.HasValue && midClip.Value != DateTime.MinValue))
                        {
                            return (candidateFirstClip.Value, false);
                        }
                    }
                    else
                    {
                        return (candidateFirstClip.Value, false);
                    }
                }
                else
                {
                    return (candidateFirstClip.Value, false);
                }
            }

            _logger.LogInformation(
                "Track {TrackId}: clip candidato {Candidate:yyyy-MM-dd} seguido de vacío >= {GapDays} días. Buscando inicio del ciclo activo real...",
                trackId, candidateFirstClip.Value, gapDays);
            progressCallback?.Invoke($"    - Clip antiguo aislado detectado ({candidateFirstClip.Value:dd/MM/yyyy}); localizando inicio del ciclo continuo...");
        }

        // 2. Caminar desde latestClip hacia atrás respetando estrictamente el piso MonthsBack configurado por el usuario
        //    (ej. 12 meses = 1 año, 24 meses = 2 años, 36 meses = 3 años, hasta 120 meses).
        var referenceNow = GetReferenceNow(client);
        var configuredFloor = referenceNow.AddMonths(-Math.Max(1, maxMonthsBack));
        bool hadCandidate = candidateFirstClip.HasValue && candidateFirstClip.Value != DateTime.MinValue;
        var hardFloor = hadCandidate && candidateFirstClip!.Value > configuredFloor
            ? candidateFirstClip.Value
            : configuredFloor;

        DateTime knownActiveStart = latestClip;
        DateTime searchCeiling = latestClip;
        int maxSpanDays = Math.Max(gapDays, (int)Math.Ceiling((latestClip - hardFloor).TotalDays));

        var backwardOffsetsDays = new List<int>();
        int[] baseSteps = { 14, 30, 60, 90, 130, 180, 240, 305, 365 };
        foreach (var s in baseSteps)
        {
            if (s < maxSpanDays) backwardOffsetsDays.Add(s);
        }
        for (int extra = 450; extra < maxSpanDays; extra += 120)
        {
            backwardOffsetsDays.Add(extra);
        }
        backwardOffsetsDays.Add(maxSpanDays);

        DateTime? emptyBoundaryEnd = null;

        foreach (var offset in backwardOffsetsDays)
        {
            var probeEnd = latestClip.AddDays(-offset + gapDays);
            if (probeEnd > searchCeiling) probeEnd = searchCeiling;

            var probeStart = latestClip.AddDays(-offset);
            if (probeStart < hardFloor) probeStart = hardFloor;

            if (probeEnd <= probeStart)
                break;

            var (ok, clip) = await ExecuteSmartSearchAsync(client, trackId, probeStart, probeEnd, cancellationToken);
            if (!ok)
            {
                // Ante fallo HTTP transitorio en sondeo hacia atrás, detener expansión sin inventar vacío
                break;
            }

            if (clip.HasValue && clip.Value != DateTime.MinValue)
            {
                // Evitar clamping: solo aceptar clip si cae razonablemente dentro de [probeStart - 1d, probeEnd + 1d]
                if (clip.Value >= probeStart.AddDays(-1) && clip.Value <= probeEnd.AddDays(1))
                {
                    knownActiveStart = clip.Value < knownActiveStart ? clip.Value : knownActiveStart;
                    searchCeiling = probeStart;
                }
                else
                {
                    // El firmware devolvió una fecha fuera o clavada de forma anómala
                    emptyBoundaryEnd = probeEnd;
                    break;
                }
            }
            else
            {
                // Ventana completa de ~gapDays días SIN grabaciones: el ciclo continuo empieza entre probeEnd y knownActiveStart
                emptyBoundaryEnd = probeEnd;
                break;
            }

            if (probeStart <= hardFloor)
                break;
        }

        // 3. Biseccionar con precisión de 1 día entre el fin del vacío (o hardFloor) y el punto activo más antiguo confirmado
        DateTime low = emptyBoundaryEnd ?? hardFloor;
        DateTime high = knownActiveStart;
        DateTime bestStart = knownActiveStart;

        if (high > low)
        {
            while ((high - low).TotalDays > 1.0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mid = low.AddDays((high - low).TotalDays / 2.0);

                var (ok, clip) = await ExecuteSmartSearchAsync(client, trackId, low, mid, cancellationToken);
                if (!ok)
                    break;

                if (clip.HasValue && clip.Value != DateTime.MinValue)
                {
                    // Verificar que este clip no sea por clamping en 'low' ni un clip aislado antes de otro vacío >= gapDays
                    bool clampedAtLow = Math.Abs((clip.Value - low).TotalHours) <= 24 && (mid - low).TotalDays > 3;
                    if (clampedAtLow)
                    {
                        var (dayOk, dayClip) = await ExecuteSmartSearchAsync(client, trackId, low.AddDays(1), low.AddDays(3), cancellationToken);
                        if (dayOk && dayClip == null)
                        {
                            // Era clamping en low: descartar low..low+3d
                            low = low.AddDays(3);
                            continue;
                        }
                    }

                    // Si la distancia hasta knownActiveStart supera gapDays, confirmar que no hay vacío de gapDays justo después
                    if ((bestStart - clip.Value).TotalDays > gapDays + 1)
                    {
                        var followEnd = clip.Value.AddDays(1 + gapDays);
                        if (followEnd > bestStart) followEnd = bestStart;
                        var (followOk, followClip) = await ExecuteSmartSearchAsync(client, trackId, clip.Value.AddDays(1), followEnd, cancellationToken);
                        if (followOk && followClip == null)
                        {
                            // Era un clip aislado antes de un vacío de >= gapDays días: saltar después del vacío
                            low = followEnd;
                            continue;
                        }
                    }

                    bestStart = clip.Value;
                    high = mid;
                }
                else
                {
                    low = mid;
                }
            }
        }

        bool skippedOrphan = hadCandidate &&
                             candidateFirstClip.HasValue &&
                             (bestStart - candidateFirstClip.Value).TotalDays >= gapDays;

        return (bestStart, skippedOrphan);
    }

    /// <summary>
    /// Bisección hacia el extremo derecho (más reciente) dentro de [low, high] para encontrar el último clip real.
    /// </summary>
    private async Task<DateTime> BisectLatestClipInWindowAsync(
        HttpClient client,
        int trackId,
        DateTime low,
        DateTime high,
        double toleranceHours,
        CancellationToken ct)
    {
        DateTime bestLatest = low;

        while ((high - low).TotalHours > toleranceHours)
        {
            ct.ThrowIfCancellationRequested();
            var mid = low.AddHours((high - low).TotalHours / 2.0);

            var (ok, clip) = await ExecuteSmartSearchAsync(client, trackId, mid, high, ct);
            if (!ok)
                break;

            if (clip.HasValue && clip.Value != DateTime.MinValue)
            {
                // BuildSearchRequestXml formatea a segundos enteros (yyyy-MM-ddTHH:mm:ssZ), por lo que
                // clip.Value puede ser hasta ~1s menor que 'mid' por truncamiento de milisegundos.
                if (clip.Value >= mid.AddMinutes(-2) && clip.Value <= high.AddMinutes(2))
                {
                    var confirmedPoint = clip.Value > mid ? clip.Value : mid;
                    if (confirmedPoint > bestLatest)
                        bestLatest = confirmedPoint;
                    low = confirmedPoint;
                }
                else
                {
                    // Si el firmware recortó fuera de rango, avanzar low de forma conservadora
                    if (mid > bestLatest)
                        bestLatest = mid;
                    low = mid;
                }
            }
            else
            {
                high = mid;
            }
        }

        return bestLatest;
    }

    private static string GetHostKey(HttpClient client) =>
        client.BaseAddress?.ToString() ?? string.Empty;

    private SemaphoreSlim GetHostLock(HttpClient client)
    {
        var key = GetHostKey(client);
        return _hostSearchLocks.GetOrAdd(string.IsNullOrEmpty(key) ? "__DEFAULT__" : key, _ => new SemaphoreSlim(1, 1));
    }

    private async Task<HttpResponseMessage?> SendRequestWithRetryAsync(
        Func<Task<HttpResponseMessage>> requestFactory,
        CancellationToken cancellationToken = default)
    {
        return await HttpRetryHelper.SendRequestWithRetryAsync(requestFactory, _appSettings.MaxRetries, _logger, cancellationToken);
    }
}
