using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Application.Analysis;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using VideoRetentionPro.Domain.Exceptions;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;



namespace VideoRetentionPro.Application.Reports;

/// <summary>
/// Servicio para revisión y aprobación de análisis individuales.
/// Hereda de BaseDbService para acceso seguro a la base de datos en operaciones asíncronas.
/// </summary>
public class AnalysisReviewService : BaseDbService
{
    private readonly AppSettings _appSettings;
    private readonly IHikvisionApiService? _apiService;
    private readonly RecordingIntegrityService? _integrityService;
    private readonly ILogger<AnalysisReviewService> _logger;

    public AnalysisReviewService(
        IServiceScopeFactory scopeFactory,
        AppSettings appSettings,
        ILogger<AnalysisReviewService> logger,
        IHikvisionApiService? apiService = null,
        RecordingIntegrityService? integrityService = null)
        : base(scopeFactory)
    {
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _apiService = apiService;
        _integrityService = integrityService;
    }

    /// <summary>
    /// Obtiene análisis pendientes de revisión
    /// </summary>
    public async Task<List<AnalysisReviewItemDto>> GetPendingReviewAsync()
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.AnalysisRuns
                .AsNoTracking()
                .Where(a => a.ValidationStatus == "PENDIENTE_REVISION")
                .OrderByDescending(a => a.StartTime)
                .Select(a => new AnalysisReviewItemDto
                {
                    AnalysisId = a.Id,
                    StoreId = a.StoreId,
                    StoreName = a.Store != null ? a.Store.Name : a.StoreId,
                    AnalysisDate = a.StartTime,
                    Status = a.Status,
                    ValidationStatus = a.ValidationStatus,
                    AnalysisType = a.AnalysisType,
                    IntegrityMode = a.IntegrityMode,
                    AvgContinuityPercentage = a.AvgContinuityPercentage,
                    TotalChannels = a.TotalChannels,
                    ValidChannels = a.ValidChannels,
                    AvgRetentionDays = a.AvgRetentionDays,
                    IsManuallyEdited = a.IsManuallyEdited
                })
                .ToListAsync();
        });
    }

    /// <summary>
    /// Obtiene análisis aprobados en un período
    /// </summary>
    public async Task<List<AnalysisReviewItemDto>> GetApprovedAnalysesAsync(DateTime periodStart, DateTime periodEnd)
    {
        var effectiveEnd = periodEnd.TimeOfDay == TimeSpan.Zero
            ? periodEnd.Date.AddDays(1).AddTicks(-1)
            : periodEnd;

        return await ExecuteWithContextAsync(async context =>
        {
            return await context.AnalysisRuns
                .AsNoTracking()
                .Where(a => 
                    a.ValidationStatus == "APROBADA" &&
                    a.StartTime >= periodStart &&
                    a.StartTime <= effectiveEnd &&
                    a.ConsolidatedReportId == null)
                .OrderBy(a => a.Store.Name)
                .Select(a => new AnalysisReviewItemDto
                {
                    AnalysisId = a.Id,
                    StoreId = a.StoreId,
                    StoreName = a.Store != null ? a.Store.Name : a.StoreId,
                    AnalysisDate = a.StartTime,
                    Status = a.Status,
                    ValidationStatus = a.ValidationStatus,
                    AnalysisType = a.AnalysisType,
                    IntegrityMode = a.IntegrityMode,
                    AvgContinuityPercentage = a.AvgContinuityPercentage,
                    TotalChannels = a.TotalChannels,
                    ValidChannels = a.ValidChannels,
                    AvgRetentionDays = a.AvgRetentionDays,
                    IsManuallyEdited = a.IsManuallyEdited
                })
                .ToListAsync();
        });
    }

    /// <summary>
    /// Aprueba un análisis individual
    /// </summary>
    public async Task ApproveAnalysisAsync(int analysisId, string approvedBy = "Usuario")
    {
        await ExecuteWithContextAsync(async context =>
        {
            var analysis = await context.AnalysisRuns
                .Include(a => a.ChannelResults)
                .FirstOrDefaultAsync(a => a.Id == analysisId);
            if (analysis == null)
                throw new NotFoundException($"Análisis con ID {analysisId} no encontrado");
            
            analysis.ValidationStatus = "APROBADA";
            analysis.ApprovedAt = DateTime.UtcNow;
            analysis.ApprovedBy = approvedBy;

            foreach (var channel in analysis.ChannelResults)
            {
                channel.IsApproved = true;
            }
            
            await context.SaveChangesAsync();
            _logger.LogInformation("Análisis {Id} y sus {Count} canales aprobados por {User}", 
                analysisId, analysis.ChannelResults.Count, approvedBy);
        });
    }

    /// <summary>
    /// Aprueba múltiples análisis
    /// </summary>
    public async Task ApproveMultipleAsync(List<int> analysisIds, string approvedBy = "Usuario")
    {
        await ExecuteWithContextAsync(async context =>
        {
            var analyses = await context.AnalysisRuns
                .Include(a => a.ChannelResults)
                .Where(a => analysisIds.Contains(a.Id))
                .ToListAsync();
            
            foreach (var analysis in analyses)
            {
                analysis.ValidationStatus = "APROBADA";
                analysis.ApprovedAt = DateTime.UtcNow;
                analysis.ApprovedBy = approvedBy;

                foreach (var channel in analysis.ChannelResults)
                {
                    channel.IsApproved = true;
                }
            }
            
            await context.SaveChangesAsync();
            _logger.LogInformation("{Count} análisis aprobados por {User}", analyses.Count, approvedBy);
        });
    }

    /// <summary>
    /// Rechaza un análisis
    /// </summary>
    public async Task RejectAnalysisAsync(int analysisId, string reason)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var analysis = await context.AnalysisRuns.FindAsync(analysisId);
            if (analysis == null)
                throw new NotFoundException($"Análisis con ID {analysisId} no encontrado");
            
            analysis.ValidationStatus = "RECHAZADA";
            analysis.RejectionReason = reason;
            
            await context.SaveChangesAsync();
            _logger.LogInformation("Análisis {Id} rechazado. Razón: {Reason}", analysisId, reason);
        });
    }

    /// <summary>
    /// Guarda análisis editado manualmente
    /// </summary>
    public async Task<AnalysisRunEntity> SaveManualAnalysisAsync(
        string storeId,
        List<ManualChannelResult> channelResults,
        string editReason,
        string editedBy = "Usuario")
    {
        return await ExecuteWithContextAsync(async context =>
        {
            var store = await context.Stores.FindAsync(storeId);
            if (store == null)
                throw new NotFoundException($"Tienda con ID {storeId} no encontrada");
            
            var analysisRun = new AnalysisRunEntity
            {
                StoreId = storeId,
                StartTime = DateTime.UtcNow,
                EndTime = DateTime.UtcNow,
                Status = "Completed",
                AnalysisType = "MANUAL",
                IsManuallyEdited = true,
                ManualEditedAt = DateTime.UtcNow,
                ManualEditedBy = editedBy,
                ManualEditReason = editReason,
                ValidationStatus = "PENDIENTE_REVISION",
                TotalChannels = channelResults.Count,
                ValidChannels = channelResults.Count(r => r.HasRecording && r.Status.Equals("OK", StringComparison.OrdinalIgnoreCase)),
                AvgRetentionDays = channelResults
                    .Where(r => r.HasRecording && r.RetentionDays > 0)
                    .DefaultIfEmpty()
                    .Average(r => r?.RetentionDays ?? 0)
            };
            
            foreach (var result in channelResults)
            {
                var effectiveStatus = result.HasRecording ? result.Status : (result.Status == "OK" ? "NO VIDEO" : result.Status);
                analysisRun.ChannelResults.Add(new ChannelResultEntity
                {
                    ChannelNumber = result.ChannelNumber,
                    ChannelName = result.ChannelName,
                    TrackId = 1,
                    FirstClipDate = result.FirstClipDate,
                    RetentionDays = result.HasRecording ? (int)result.RetentionDays : 0,
                    Status = effectiveStatus,
                    MethodUsed = "MANUAL",
                    IsManuallyEntered = true
                });
            }
            
            context.AnalysisRuns.Add(analysisRun);
            await context.SaveChangesAsync();
            
            _logger.LogInformation("Análisis manual creado para tienda {StoreId}, ID: {RunId}", 
                storeId, analysisRun.Id);
            
            return analysisRun;
        });
    }

    /// <summary>
    /// Actualiza análisis existente con datos manuales
    /// </summary>
    public async Task UpdateAnalysisWithManualDataAsync(
        int analysisId,
        List<ManualChannelResult> channelResults,
        string editReason,
        string editedBy = "Usuario")
    {
        await ExecuteWithContextAsync(async context =>
        {
            var analysis = await context.AnalysisRuns
                .Include(a => a.ChannelResults)
                .FirstOrDefaultAsync(a => a.Id == analysisId);
            
            if (analysis == null)
                throw new NotFoundException($"Análisis con ID {analysisId} no encontrado");
            
            // Marcar como editado manualmente
            analysis.AnalysisType = analysis.AnalysisType == "AUTOMATIC" 
                ? "HYBRID" 
                : "MANUAL";
            analysis.IsManuallyEdited = true;
            analysis.ManualEditedAt = DateTime.UtcNow;
            analysis.ManualEditedBy = editedBy;
            analysis.ManualEditReason = editReason;
            
            // Eliminar resultados anteriores
            context.ChannelResults.RemoveRange(analysis.ChannelResults);
            
            // Agregar nuevos resultados
            foreach (var result in channelResults)
            {
                var effectiveStatus = result.HasRecording ? result.Status : (result.Status == "OK" ? "NO VIDEO" : result.Status);
                analysis.ChannelResults.Add(new ChannelResultEntity
                {
                    ChannelNumber = result.ChannelNumber,
                    ChannelName = result.ChannelName,
                    TrackId = 1,
                    FirstClipDate = result.FirstClipDate,
                    RetentionDays = result.HasRecording ? (int)result.RetentionDays : 0,
                    Status = effectiveStatus,
                    MethodUsed = "MANUAL",
                    IsManuallyEntered = true
                });
            }
            
            // Recalcular estadísticas
            analysis.TotalChannels = channelResults.Count;
            analysis.ValidChannels = channelResults.Count(r => r.HasRecording && r.Status.Equals("OK", StringComparison.OrdinalIgnoreCase));
            analysis.AvgRetentionDays = channelResults
                .Where(r => r.HasRecording && r.RetentionDays > 0)
                .DefaultIfEmpty()
                .Average(r => r?.RetentionDays ?? 0);
            
            await context.SaveChangesAsync();
            
            _logger.LogInformation("Análisis {Id} actualizado manualmente por {User}", 
                analysisId, editedBy);
        });
    }

    /// <summary>
    /// Obtiene los detalles de un análisis con sus resultados de canales
    /// </summary>
    public async Task<AnalysisRunEntity?> GetAnalysisWithDetailsAsync(int analysisId)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.AnalysisRuns
                .AsNoTracking()
                .Include(a => a.Store)
                .Include(a => a.ChannelResults)
                .FirstOrDefaultAsync(a => a.Id == analysisId);
        });
    }

    /// <summary>
    /// Guarda los resultados de un análisis automático en la base de datos
    /// </summary>
    public async Task<int> SaveAnalysisAsync(List<ChannelResult> results)
    {
        if (results == null || !results.Any()) return 0;

        return await ExecuteWithContextAsync(async context =>
        {
            // Agrupar por tienda por si vienen varias, aunque normalmente vendrá una por una
            var storeGroups = results.GroupBy(r => r.StoreId);
            int totalSaved = 0;

            foreach (var group in storeGroups)
            {
                var storeId = group.Key;
                var storeResults = group.ToList();

                var activeChannels = storeResults
                    .Where(r => !string.Equals(r.Status, "NO VIDEO", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(r.Status, "NO_VIDEO", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var analysisRun = new AnalysisRunEntity
                {
                    StoreId = storeId,
                    StartTime = DateTime.UtcNow,
                    EndTime = DateTime.UtcNow,
                    Status = "Completed",
                    ValidationStatus = "PENDIENTE_REVISION",
                    AnalysisType = "AUTOMATIC",
                    IntegrityMode = _appSettings.AnalysisIntegrityMode,
                    TotalChannels = storeResults.Count,
                    ValidChannels = storeResults.Count(r => r.Status == "OK"),
                    AvgRetentionDays = activeChannels.Count > 0
                        ? activeChannels.Average(r => (double)r.RetentionDays)
                        : 0.0,
                    AvgContinuityPercentage = activeChannels.Count > 0
                        ? activeChannels.Average(r => r.ContinuityPercentage)
                        : 0.0
                };

                foreach (var r in storeResults)
                {
                    analysisRun.ChannelResults.Add(new ChannelResultEntity
                    {
                        ChannelNumber = r.Channel,
                        ChannelName = r.ChannelName,
                        TrackId = r.Track,
                        FirstClipDate = r.FirstClip,
                        LastClipDate = r.LastClip,
                        RetentionDays = r.RetentionDays,
                        ContinuityPercentage = r.ContinuityPercentage,
                        RecordedDays = r.RecordedDays,
                        ContinuityStatus = r.ContinuityStatus,
                        DetectedGapsSummary = r.DetectedGaps != null && r.DetectedGaps.Count > 0
                            ? string.Join("; ", r.DetectedGaps)
                            : null,
                        Status = r.Status,
                        MethodUsed = r.Method,
                        IsManuallyEntered = false
                    });
                }

                context.AnalysisRuns.Add(analysisRun);
                totalSaved++;
            }

            await context.SaveChangesAsync();
            return totalSaved;
        });
    }

    /// <summary>
    /// Ejecuta una auditoría profunda de integridad día a día para una tienda específica
    /// actualizando los canales analizados en la base de datos.
    /// </summary>
    public async Task<AnalysisRunEntity> RunDeepAuditOnStoreAsync(
        int analysisId,
        CancellationToken ct = default,
        Action<string>? progressCallback = null)
    {
        if (_apiService == null || _integrityService == null)
            throw new InvalidOperationException("Servicios de comunicación e integridad no inicializados");

        var snapshot = await ExecuteWithContextAsync(async context =>
            await context.AnalysisRuns
                .AsNoTracking()
                .Include(a => a.Store)
                .Include(a => a.ChannelResults)
                .FirstOrDefaultAsync(a => a.Id == analysisId, ct));

        if (snapshot == null)
            throw new NotFoundException($"Análisis con ID {analysisId} no encontrado");

        var store = snapshot.Store;
        var nvr = NvrConfig.FromStore(store);
        var client = _apiService.CreateAuthenticatedClient(nvr);

        progressCallback?.Invoke($"Iniciando auditoría profunda para tienda {store.Name}...");

        var channelUpdates = new Dictionary<int, VideoRetentionPro.Application.Analysis.RecordingIntegrityResult>();
        foreach (var ch in snapshot.ChannelResults.Where(c => c.FirstClipDate.HasValue && c.FirstClipDate != DateTime.MinValue))
        {
            ct.ThrowIfCancellationRequested();
            progressCallback?.Invoke($"Auditando día a día Canal {ch.ChannelNumber} ({ch.ChannelName})...");

            var trackId = ch.TrackId > 0 ? ch.TrackId : ch.ChannelNumber * 100 + 1;
            var integrity = await _integrityService.EvaluateChannelIntegrityAsync(
                client, trackId, ch.FirstClipDate!.Value, Domain.Enums.IntegrityAnalysisMode.DeepAudit, ct, progressCallback);
            channelUpdates[ch.Id] = integrity;
        }

        return await ExecuteWithContextAsync(async context =>
        {
            var analysis = await context.AnalysisRuns
                .Include(a => a.Store)
                .Include(a => a.ChannelResults)
                .FirstOrDefaultAsync(a => a.Id == analysisId, ct);

            if (analysis == null)
                throw new NotFoundException($"Análisis con ID {analysisId} no encontrado");

            int updatedChannels = 0;
            foreach (var ch in analysis.ChannelResults)
            {
                if (!channelUpdates.TryGetValue(ch.Id, out var integrity))
                    continue;

                ch.LastClipDate = integrity.LastClip;
                ch.RetentionDays = integrity.EffectiveRetentionDays;
                ch.ContinuityPercentage = integrity.ContinuityPercentage;
                ch.RecordedDays = integrity.RecordedDays;
                ch.ContinuityStatus = integrity.ContinuityStatus;
                ch.DetectedGapsSummary = integrity.DetectedGaps.Count > 0 ? string.Join("; ", integrity.DetectedGaps) : null;
                ch.Status = integrity.RecommendedChannelStatus;
                ch.MethodUsed = "auditoría-profunda-día-a-día";
                updatedChannels++;
            }

            var evaluatedChannels = analysis.ChannelResults
                .Where(c => !string.Equals(c.Status, "NO VIDEO", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(c.Status, "NO_VIDEO", StringComparison.OrdinalIgnoreCase))
                .ToList();

            analysis.IntegrityMode = Domain.Enums.IntegrityAnalysisMode.DeepAudit;
            analysis.ValidChannels = analysis.ChannelResults.Count(c => c.Status == "OK");
            analysis.AvgRetentionDays = evaluatedChannels.Count > 0
                ? evaluatedChannels.Average(c => (double)c.RetentionDays)
                : 0.0;
            analysis.AvgContinuityPercentage = evaluatedChannels.Count > 0
                ? evaluatedChannels.Average(c => c.ContinuityPercentage ?? 0.0)
                : 0.0;

            await context.SaveChangesAsync(ct);
            progressCallback?.Invoke($"Auditoría profunda completada para {updatedChannels} canales.");
            return analysis;
        });
    }
}

