using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.DTOs;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace VideoRetentionPro.Application.Analysis;

/// <summary>
/// Orquestador central del proceso de análisis.
/// Unifica la lógica transaccional de la interfaz gráfica y el paralelismo optimizado de la consola.
/// Sigue el principio de responsabilidad única (SRP), limitándose a coordinar el flujo.
/// </summary>
public class AnalysisOrchestratorService
{
    private readonly RetentionAnalyzer _analyzer;
    private readonly AnalysisReviewService _reviewService;
    private readonly AppSettings _appSettings;
    private readonly ILogger<AnalysisOrchestratorService> _logger;

    public AnalysisOrchestratorService(
        RetentionAnalyzer analyzer,
        AnalysisReviewService reviewService,
        AppSettings appSettings,
        ILogger<AnalysisOrchestratorService> logger)
    {
        _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
        _reviewService = reviewService ?? throw new ArgumentNullException(nameof(reviewService));
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Ejecuta el análisis en lote para una lista de tiendas, utilizando 
    /// paralelismo acotado y persistencia inmediata hacia la base de datos.
    /// </summary>
    public async Task<List<ChannelResult>> RunBatchAnalysisAsync(
        List<StoreEntity> stores, 
        IProgress<AnalysisProgressUpdate>? progress, 
        CancellationToken cancellationToken = default)
    {
        var allResults = new ConcurrentBag<ChannelResult>();
        int completedStores = 0;

        // Configuramos los límites del paralelismo de manera estructurada y limpia
        int maxDegree = Math.Max(1, Math.Min(_appSettings.MaxParallelStores, 10));
        var parallelOptions = new ParallelOptions 
        { 
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = cancellationToken
        };

        try
        {
            // Parallel.ForEachAsync maneja internamente la concurrencia asíncrona de alto rendimiento
            await Parallel.ForEachAsync(stores, parallelOptions, async (store, ct) => 
            {
                try 
                {
                    // Interbloqueamos el contador asegurando thread-safety
                    var currentStoreIndex = Interlocked.Increment(ref completedStores);

                    // 1. Extraemos los datos: El método interno debe manejar sus propias excepciones de conectividad
                    var (results, _) = await _analyzer.AnalyzeStoreWithBufferedOutputAsync(
                        store, 
                        currentStoreIndex, 
                        stores.Count, 
                        ct, 
                        progress);
                    
                    // 2. Persistimos los datos: Delegamos la validación a la capa de revisión
                    await _reviewService.SaveAnalysisAsync(results);

                    // 3. Acumulamos para reportes de consumo global (ej. Consola)
                    foreach(var r in results)
                    {
                        allResults.Add(r);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Propagamos la cancelación SOLO si fue iniciada por el usuario (o por el timeout total del ParallelOptions)
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error crítico en orquestador al analizar tienda {StoreId} ({StoreName})", store.Id, store.Name);
                }
            });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("El análisis en lote ha sido cancelado.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "El análisis en lote falló de forma imprevista.");
            throw;
        }

        return allResults.ToList();
    }
}
