using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Application.Analysis;

/// <summary>
/// Resultado del análisis de integridad y continuidad de un canal de video.
/// </summary>
public class RecordingIntegrityResult
{
    public DateTime? LastClip { get; set; }
    public double ContinuityPercentage { get; set; } = 100.0;
    public int RecordedDays { get; set; }
    public int SampledDays { get; set; }
    public string ContinuityStatus { get; set; } = Domain.Enums.ContinuityStatus.Unknown;
    public List<string> DetectedGaps { get; set; } = new();
    public int EffectiveRetentionDays { get; set; }
    public string RecommendedChannelStatus { get; set; } = Domain.Enums.ChannelStatus.OK;
}

/// <summary>
/// Servicio para evaluar la continuidad en el 100% del rango declarado, detección de lagunas,
/// presencia de video reciente y ajuste honesto de días efectivos de grabación.
/// </summary>
public class RecordingIntegrityService
{
    private readonly IHikvisionSearchService _searchService;
    private readonly AppSettings _appSettings;
    private readonly ILogger<RecordingIntegrityService> _logger;

    public RecordingIntegrityService(
        IHikvisionSearchService searchService,
        AppSettings appSettings,
        ILogger<RecordingIntegrityService> logger)
    {
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Evalúa la integridad de grabaciones de un canal según el modo configurado.
    /// </summary>
    public async Task<RecordingIntegrityResult> EvaluateChannelIntegrityAsync(
        HttpClient client,
        int trackId,
        DateTime firstClip,
        string mode,
        CancellationToken ct,
        Action<string>? progressCallback = null,
        DateTime? referenceNow = null,
        bool isSignalCurrentlyOffline = false)
    {
        var result = new RecordingIntegrityResult();
        var now = referenceNow ?? DateTime.UtcNow;

        // 1. Obtener la grabación más reciente (LastClip)
        var lastClip = await _searchService.FindLatestRecordingAsync(client, trackId, ct);
        result.LastClip = lastClip ?? firstClip;

        // 2. Determinar si la cámara dejó de grabar o perdió señal en vivo
        var effectiveLast = result.LastClip.Value;
        var inactiveSpan = now - effectiveLast;
        bool isStopped = inactiveSpan.TotalHours > 72 || (isSignalCurrentlyOffline && inactiveSpan.TotalHours > 4);

        // Días de ventana calendario base: si está detenida, se mide entre primer y último clip real
        int baseRetentionDays = isStopped
            ? Math.Max(1, (int)Math.Floor((effectiveLast - firstClip).TotalDays))
            : Math.Max(0, (int)Math.Floor((now - firstClip).TotalDays));

        result.EffectiveRetentionDays = baseRetentionDays;

        // Si el período de retención no es válido por rango temporal
        if (!RetentionValidation.IsValidRetentionPeriod(baseRetentionDays))
        {
            result.RecommendedChannelStatus = ChannelStatus.SuspiciousDate;
            result.ContinuityStatus = ContinuityStatus.Unknown;
            return result;
        }

        // 3. Ejecutar según modo de análisis
        if (mode == IntegrityAnalysisMode.Fast)
        {
            result.SampledDays = 1;
            result.RecordedDays = baseRetentionDays;
            result.ContinuityPercentage = isStopped ? 50.0 : 100.0;
            result.ContinuityStatus = isStopped
                ? $"Detenida ({effectiveLast:dd/MM})"
                : (isSignalCurrentlyOffline ? "Sin señal actual" : ContinuityStatus.Continuous);
            result.RecommendedChannelStatus = (isStopped || isSignalCurrentlyOffline)
                ? ChannelStatus.RecordingStopped
                : ChannelStatus.OK;
            if (isSignalCurrentlyOffline && !isStopped)
            {
                result.DetectedGaps.Add("Sin señal de video actual (cámara caída recientemente)");
            }
            return result;
        }

        if (mode == IntegrityAnalysisMode.DeepAudit)
        {
            await RunDeepAuditAsync(client, trackId, firstClip, effectiveLast, now, isStopped, isSignalCurrentlyOffline, result, ct, progressCallback);
            return result;
        }

        // Por defecto: Modo SmartContinuity (Muestreo Proporcional en el 100% del rango)
        await RunSmartContinuityAuditAsync(
            client, trackId, firstClip, effectiveLast, now, isStopped, isSignalCurrentlyOffline, baseRetentionDays, result, ct, progressCallback);
        return result;
    }

    /// <summary>
    /// Modo B: Muestreo estratégico que cubre los últimos 7 días + distribución proporcional
    /// hasta el primer clip declarado (sin truncarse en el día -120).
    /// </summary>
    private async Task RunSmartContinuityAuditAsync(
        HttpClient client,
        int trackId,
        DateTime firstClip,
        DateTime lastClip,
        DateTime referenceNow,
        bool isStopped,
        bool isSignalCurrentlyOffline,
        int baseRetentionDays,
        RecordingIntegrityResult result,
        CancellationToken ct,
        Action<string>? progressCallback)
    {
        var checkpoints = GenerateSmartCheckpoints(firstClip, lastClip, referenceNow, isStopped);
        int totalSampled = checkpoints.Count;
        int positiveCount = 0;
        var gaps = new List<string>();

        foreach (var (dayStart, dayEnd, label) in checkpoints)
        {
            ct.ThrowIfCancellationRequested();

            var (hasRec, _) = await _searchService.HasRecordingsInRangeAsync(client, trackId, dayStart, dayEnd, ct);
            if (hasRec)
            {
                positiveCount++;
            }
            else
            {
                gaps.Add($"Sin grabación ({label})");
                progressCallback?.Invoke($"      [Aviso] Laguna detectada: {label}");
            }
        }

        result.SampledDays = totalSampled;

        if (totalSampled > 0)
        {
            double ratio = (double)positiveCount / totalSampled;
            result.ContinuityPercentage = Math.Round(ratio * 100.0, 1);
            result.RecordedDays = baseRetentionDays > 0
                ? Math.Max(positiveCount > 0 ? 1 : 0, (int)Math.Round(ratio * baseRetentionDays))
                : 0;
        }
        else
        {
            result.ContinuityPercentage = 100.0;
            result.RecordedDays = baseRetentionDays;
        }

        // Si existen apagones prolongados dentro del ciclo (continuidad < 85%), reportar como Días de Retención
        // los días efectivos con video (RecordedDays) en lugar de inflarlos con días calendario apagados.
        if (result.ContinuityPercentage < 85.0 && baseRetentionDays > result.RecordedDays)
        {
            result.EffectiveRetentionDays = result.RecordedDays;
            gaps.Insert(0, $"Ajuste por lagunas: {result.RecordedDays}d efectivos de {baseRetentionDays}d calendario");
        }

        if (isSignalCurrentlyOffline)
        {
            gaps.Insert(0, $"Cámara sin señal actual (últ. clip: {lastClip:dd/MM/yyyy HH:mm})");
        }

        result.DetectedGaps = gaps;

        // Asignar estados de acuerdo a los hallazgos
        if (isStopped || isSignalCurrentlyOffline)
        {
            result.RecommendedChannelStatus = ChannelStatus.RecordingStopped;
            result.ContinuityStatus = isStopped
                ? $"Detenida el {lastClip:dd/MM/yyyy}"
                : $"Sin señal hoy (últ. clip {lastClip:dd/MM HH:mm})";
        }
        else if (result.ContinuityPercentage >= 95.0)
        {
            result.RecommendedChannelStatus = ChannelStatus.OK;
            result.ContinuityStatus = ContinuityStatus.Continuous;
        }
        else if (result.ContinuityPercentage >= 75.0)
        {
            result.RecommendedChannelStatus = ChannelStatus.GapsDetected;
            result.ContinuityStatus = ContinuityStatus.GapsDetected;
        }
        else
        {
            result.RecommendedChannelStatus = ChannelStatus.SuspiciousDate;
            result.ContinuityStatus = ContinuityStatus.CriticalGaps;
        }
    }

    /// <summary>
    /// Modo C: Auditoría exhaustiva día por día para certificación de retención exacta.
    /// </summary>
    private async Task RunDeepAuditAsync(
        HttpClient client,
        int trackId,
        DateTime firstClip,
        DateTime lastClip,
        DateTime referenceNow,
        bool isStopped,
        bool isSignalCurrentlyOffline,
        RecordingIntegrityResult result,
        CancellationToken ct,
        Action<string>? progressCallback)
    {
        var startDay = firstClip.Date;
        var endDay = isStopped ? lastClip.Date : referenceNow.Date;
        int fullCalendarDays = Math.Max(1, (int)(endDay - startDay).TotalDays + 1);

        int maxDays = Math.Max(30, _appSettings.MaxDeepAuditDays);
        var totalDays = Math.Min(fullCalendarDays, maxDays);

        if (fullCalendarDays > maxDays)
        {
            startDay = endDay.AddDays(-maxDays + 1);
        }

        int recordedCount = 0;
        var gaps = new List<string>();
        DateTime? gapStart = null;

        for (int i = 0; i < totalDays; i++)
        {
            ct.ThrowIfCancellationRequested();
            var currentDay = startDay.AddDays(i);
            var dayStart = DateTime.SpecifyKind(currentDay, DateTimeKind.Utc);
            var dayEnd = dayStart.AddDays(1).AddSeconds(-1);

            var (hasRec, _) = await _searchService.HasRecordingsInRangeAsync(client, trackId, dayStart, dayEnd, ct);
            if (hasRec)
            {
                recordedCount++;
                if (gapStart.HasValue)
                {
                    var prevDay = currentDay.AddDays(-1);
                    gaps.Add(gapStart.Value == prevDay
                        ? $"Laguna: {gapStart.Value:dd/MM/yyyy}"
                        : $"Laguna: {gapStart.Value:dd/MM} al {prevDay:dd/MM/yyyy}");
                    gapStart = null;
                }
            }
            else
            {
                gapStart ??= currentDay;
            }
        }

        if (gapStart.HasValue)
        {
            var lastEvaluated = startDay.AddDays(totalDays - 1);
            gaps.Add(gapStart.Value == lastEvaluated
                ? $"Laguna: {gapStart.Value:dd/MM/yyyy}"
                : $"Laguna: {gapStart.Value:dd/MM} al {lastEvaluated:dd/MM/yyyy}");
        }

        if (isSignalCurrentlyOffline)
        {
            gaps.Insert(0, $"Cámara sin señal actual (últ. clip: {lastClip:dd/MM/yyyy HH:mm})");
        }

        double continuityPct = totalDays > 0 ? Math.Round((double)recordedCount / totalDays * 100.0, 1) : 100.0;
        result.SampledDays = totalDays;
        result.ContinuityPercentage = continuityPct;
        result.DetectedGaps = gaps;

        if (fullCalendarDays > totalDays)
        {
            int extrapolatedRecorded = (int)Math.Round(fullCalendarDays * (continuityPct / 100.0));
            result.RecordedDays = extrapolatedRecorded;
            result.EffectiveRetentionDays = continuityPct >= 85.0 ? fullCalendarDays : extrapolatedRecorded;
        }
        else
        {
            result.RecordedDays = recordedCount;
            result.EffectiveRetentionDays = recordedCount;
        }

        if (isStopped || isSignalCurrentlyOffline)
        {
            result.RecommendedChannelStatus = ChannelStatus.RecordingStopped;
            result.ContinuityStatus = isStopped
                ? $"Detenida ({lastClip:dd/MM/yyyy})"
                : $"Sin señal hoy ({lastClip:dd/MM HH:mm})";
        }
        else if (result.ContinuityPercentage >= 95.0)
        {
            result.RecommendedChannelStatus = ChannelStatus.OK;
            result.ContinuityStatus = ContinuityStatus.Continuous;
        }
        else if (result.ContinuityPercentage >= 75.0)
        {
            result.RecommendedChannelStatus = ChannelStatus.GapsDetected;
            result.ContinuityStatus = $"{result.ContinuityPercentage:F0}% ({gaps.Count} lagunas)";
        }
        else
        {
            result.RecommendedChannelStatus = ChannelStatus.SuspiciousDate;
            result.ContinuityStatus = ContinuityStatus.CriticalGaps;
        }
    }

    /// <summary>
    /// Genera los puntos de muestreo para verificar continuidad a lo largo del intervalo completo
    /// [firstClip.Date .. referenceEnd], combinando los últimos 7 días individuales con hasta 12 puntos proporcionales.
    /// </summary>
    public static List<(DateTime start, DateTime end, string label)> GenerateSmartCheckpoints(
        DateTime firstClip,
        DateTime lastClip,
        DateTime referenceNow,
        bool isStopped)
    {
        var checkpoints = new List<(DateTime start, DateTime end, string label)>();
        var usedDates = new HashSet<DateTime>();
        var referenceEnd = isStopped ? lastClip.Date : referenceNow.Date;
        var firstDay = firstClip.Date;

        void TryAddDay(DateTime day)
        {
            if (day < firstDay || day > referenceEnd) return;
            if (!usedDates.Add(day)) return;

            int offset = (int)(referenceEnd - day).TotalDays;
            var start = DateTime.SpecifyKind(day, DateTimeKind.Utc);
            var end = start.AddDays(1).AddSeconds(-1);
            checkpoints.Add((start, end, $"Día -{offset} ({day:dd/MM/yyyy})"));
        }

        // 1. Muestrear los últimos 7 días individualmente
        for (int d = 1; d <= 7; d++)
        {
            var day = referenceEnd.AddDays(-d);
            if (day < firstDay) break;
            TryAddDay(day);
        }

        // 2. Distribuir hasta 12 puntos proporcionales entre [firstDay .. referenceEnd - 8 días]
        //    cubriendo todo el rango histórico (sea de 20, 120 o 500 días), incluyendo siempre cerca del inicio.
        var historicalEnd = referenceEnd.AddDays(-8);
        double historicalSpanDays = (historicalEnd - firstDay).TotalDays;

        if (historicalSpanDays >= 0)
        {
            int targetPoints = (int)Math.Min(12, Math.Floor(historicalSpanDays) + 1);
            if (targetPoints <= 1)
            {
                TryAddDay(firstDay);
            }
            else
            {
                for (int i = 0; i < targetPoints; i++)
                {
                    double fraction = (double)i / (targetPoints - 1); // 0.0 = historicalEnd, 1.0 = firstDay
                    int daysBackFromHistEnd = (int)Math.Round(fraction * historicalSpanDays);
                    TryAddDay(historicalEnd.AddDays(-daysBackFromHistEnd));
                }
            }
        }

        return checkpoints;
    }
}
