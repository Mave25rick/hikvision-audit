using VideoRetentionPro.Infrastructure.Hikvision.Client;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Application.NvrStatus;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Application.Analysis;

/// <summary>
/// Analizador principal de retención de grabaciones para NVRs Hikvision.
/// Coordina el proceso de análisis de tiendas y maneja la comunicación con NVRs.
/// Implementa el patrón de responsabilidad única: solo analiza y devuelve datos.
/// </summary>
public class RetentionAnalyzer : IRetentionAnalyzer
{
    #region Fields

    private readonly IHikvisionApiService _apiService;
    private readonly RecordingIntegrityService _integrityService;
    private readonly AppSettings _appSettings;
    private readonly ILogger<RetentionAnalyzer> _logger;
    private readonly IServiceScopeFactory? _scopeFactory;

    #endregion

    #region Constructor

    /// <summary>
    /// Inicializa una nueva instancia del analizador de retención.
    /// </summary>
    /// <param name="appSettings">Configuración de la aplicación</param>
    /// <param name="apiService">Servicio para comunicación con API de Hikvision</param>
    /// <param name="integrityService">Servicio de evaluación de integridad y continuidad</param>
    /// <param name="logger">Logger para registro de eventos</param>
    /// <param name="scopeFactory">Fábrica de contextos de BD opcional para consultar inventario</param>
    public RetentionAnalyzer(
        AppSettings appSettings,
        IHikvisionApiService apiService,
        RecordingIntegrityService integrityService,
        ILogger<RetentionAnalyzer> logger,
        IServiceScopeFactory? scopeFactory = null)
    {
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _apiService = apiService ?? throw new ArgumentNullException(nameof(apiService));
        _integrityService = integrityService ?? throw new ArgumentNullException(nameof(integrityService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scopeFactory = scopeFactory;
    }

    #endregion

    #region Public Methods - Interface Implementation

    /// <inheritdoc />
    public async Task<(List<VideoRetentionPro.Domain.ValueObjects.ChannelResult> results, string output)> AnalyzeStoreWithBufferedOutputAsync(
        StoreEntity store, int storeIndex, int totalStores, 
        CancellationToken cancellationToken = default,
        IProgress<AnalysisProgressUpdate>? progress = null)
    {
        var outputBuffer = new StringBuilder();
        var results = await AnalyzeStoreInternalAsync(store, storeIndex, totalStores,
            message => outputBuffer.AppendLine(message), cancellationToken, progress);
        return (results, outputBuffer.ToString());
    }

    #endregion

    #region Private Methods

    /// <summary>
    /// Método interno que implementa la lógica central de análisis de tienda.
    /// Utiliza el patrón de inyección de dependencia para el manejo de salida.
    /// </summary>
    /// <param name="store">Tienda a analizar</param>
    /// <param name="storeIndex">Índice de la tienda actual</param>
    /// <param name="totalStores">Total de tiendas a procesar</param>
    /// <param name="outputHandler">Delegado para manejar la salida (consola o buffer)</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Lista de resultados del análisis por canal</returns>
    private async Task<List<VideoRetentionPro.Domain.ValueObjects.ChannelResult>> AnalyzeStoreInternalAsync(
        StoreEntity store, int storeIndex, int totalStores, Action<string> outputHandler, 
        CancellationToken cancellationToken = default,
        IProgress<AnalysisProgressUpdate>? progress = null)
    {
        var analysisResults = new List<VideoRetentionPro.Domain.ValueObjects.ChannelResult>();
        
        void ReportProgress(AnalysisStatus status, string message, int? current = null, int? total = null)
        {
            progress?.Report(new AnalysisProgressUpdate
            {
                StoreId = store.Id,
                StoreName = store.Name,
                Status = status,
                Message = message,
                CurrentChannel = current,
                TotalChannels = total
            });
        }

        try
        {
            ReportProgress(AnalysisStatus.Running, "Iniciando análisis...");
            cancellationToken.ThrowIfCancellationRequested();

            if (IsRecentlyOffline(store))
            {
                outputHandler("OMITIDA - NVR fuera de línea según el último chequeo de red (no se intentó conectar).");
                _logger.LogInformation(
                    "Omitiendo tienda offline {storeId} ({storeName}); último chequeo: {lastCheck:u}",
                    store.Id, store.Name, store.LastOnlineCheck);
                analysisResults.Add(CreateConnectionErrorResult(store,
                    "NVR fuera de línea según el monitor de red. No se intentó conectar en este análisis."));
                ReportProgress(AnalysisStatus.Failed, "Fuera de línea (omitida)");
                return analysisResults;
            }

            var nvr = NvrConfig.FromStore(store);
            var httpClient = _apiService.CreateAuthenticatedClient(nvr);

            outputHandler("Estado de conexión: ");
            var connectionValid = await ValidateNvrConnection(httpClient, store, analysisResults, outputHandler, cancellationToken);
            if (!connectionValid)
            {
                ReportProgress(AnalysisStatus.Failed, "Error de conexión");
                return analysisResults;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Sincronizar con el reloj interno real del grabador (/ISAPI/System/time) para evitar
            // desfases de zona horaria (UTC vs UTC-5) y detectar relojes de DVR desconfigurados.
            var deviceReferenceNow = await _apiService.GetDeviceTimeAsync(httpClient, cancellationToken);
            string? clockDriftWarning = null;
            if (deviceReferenceNow.HasValue)
            {
                var localServerWallClock = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Utc);
                var clockDiff = deviceReferenceNow.Value - localServerWallClock;
                if (Math.Abs(clockDiff.TotalHours) > 24.0)
                {
                    clockDriftWarning = $"Reloj del grabador desfasado ({deviceReferenceNow.Value:dd/MM/yyyy HH:mm}, {clockDiff.TotalDays:+0.0;-0.0}d vs servidor)";
                    outputHandler($"AVISO DE RELOJ: {clockDriftWarning}");
                    _logger.LogWarning("Tienda {StoreId} ({StoreName}): {ClockWarning}", store.Id, store.Name, clockDriftWarning);
                }
            }

            var (mainTracks, disabledChannels, channelNames, verifiedRealChannels) = await GetNvrConfiguration(httpClient, store, outputHandler, cancellationToken);

            await AnalyzeVideoChannels(
                httpClient, store, mainTracks, disabledChannels, channelNames, verifiedRealChannels,
                deviceReferenceNow, clockDriftWarning, analysisResults, outputHandler, cancellationToken, ReportProgress);

            ReportProgress(AnalysisStatus.Completed, "Análisis finalizado", analysisResults.Count, analysisResults.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outputHandler("Análisis cancelado por el usuario");
            ReportProgress(AnalysisStatus.Cancelled, "Cancelado por usuario");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error durante análisis de tienda {storeId} ({storeName})", store.Id, store.Name);
            HandleCriticalAnalysisError(store, ex, analysisResults, outputHandler);

            var displayMessage = ex is OperationCanceledException ? "Error: Tiempo de espera agotado (Timeout)" : $"Error: {ex.Message}";
            ReportProgress(AnalysisStatus.Failed, displayMessage);
        }

        return analysisResults;
    }

    /// <summary>
    /// Valida la conexión y autenticación con el NVR.
    /// </summary>
    private async Task<bool> ValidateNvrConnection(
        System.Net.Http.HttpClient httpClient, StoreEntity store, List<ChannelResult> results, Action<string> outputHandler, CancellationToken cancellationToken = default)
    {
        if (!await _apiService.ValidateConnectionAsync(httpClient, cancellationToken))
        {
            var errorMessage = "No se pudo conectar al NVR. Posibles causas:\n" +
                             "  - Credenciales incorrectas (usuario/contraseña)\n" +
                             "  - NVR no accesible en la red\n" +
                             "  - Firewall bloqueando la conexión\n" +
                             "  - Dirección IP o puerto incorrectos";
            
            outputHandler("ERROR DE CONEXIÓN");
            outputHandler(errorMessage);
            outputHandler("NOTA: El análisis continuará con las siguientes tiendas.");
            
            _logger.LogError(
                "Fallo de conexión/autenticación para tienda {storeId} ({storeName}) - IP: {ip}:{port}",
                store.Id, store.Name, store.Ip, store.Port);

            results.Add(CreateConnectionErrorResult(store, 
                "No se pudo conectar al NVR. Verifique credenciales, conectividad de red, y configuración de IP/Puerto."));
            return false;
        }

        outputHandler("CONECTADO - Autenticación exitosa");
        return true;
    }

    /// <summary>
    /// Resuelve la lista de tracks de video, estado de señal y nombres de canal del grabador,
    /// preservando las cámaras desconectadas con historial en inventario o grabaciones en disco
    /// y filtrando únicamente puertos físicos vacíos.
    /// </summary>
    private async Task<(List<int> mainTracks, Dictionary<int, bool> disabledChannels, Dictionary<int, string> channelNames, HashSet<int> verifiedRealChannels)> GetNvrConfiguration(
        System.Net.Http.HttpClient httpClient, StoreEntity store, Action<string> outputHandler, CancellationToken cancellationToken = default)
    {
        List<int> mainTracks;
        Dictionary<int, bool> disabledChannels = new();
        Dictionary<int, string> channelNames = new();
        var verifiedRealChannels = new HashSet<int>();

        var (liveDisabledMap, liveNames) = await _apiService.GetVideoChannelInfoAsync(
            httpClient, includeDisabled: true, cancellationToken);
        disabledChannels = liveDisabledMap;

        if (_appSettings.SkipNoVideo)
        {
            try
            {
                var cameras = await _apiService.GetCamerasAsync(httpClient, cancellationToken);
                var (retiredChannels, customNames, knownActiveInventoryChannels) = await GetInventoryInfoAsync(store.Id, cancellationToken);
                if (retiredChannels.Count > 0)
                {
                    cameras = cameras.Where(c => !retiredChannels.Contains(c.ChannelNumber)).ToList();
                }

                var detectedSet = cameras.Select(c => c.ChannelNumber).ToHashSet();
                foreach (var cam in cameras)
                {
                    verifiedRealChannels.Add(cam.ChannelNumber);
                    if (!cam.IsOnline)
                    {
                        disabledChannels[cam.ChannelNumber] = true;
                    }
                    else
                    {
                        disabledChannels[cam.ChannelNumber] = false;
                    }
                }

                // Rescatar cámaras registradas previamente en inventario (no retiradas) aunque hoy no aparezcan en el sondeo vivo
                foreach (var invCh in knownActiveInventoryChannels)
                {
                    if (retiredChannels.Contains(invCh)) continue;
                    verifiedRealChannels.Add(invCh);
                    if (!detectedSet.Contains(invCh))
                    {
                        cameras.Add(new CameraDescriptor
                        {
                            ChannelNumber = invCh,
                            Name = customNames.TryGetValue(invCh, out var n) ? n : (liveNames.TryGetValue(invCh, out var ln) ? ln : $"Canal {invCh}"),
                            IsOnline = false
                        });
                        disabledChannels[invCh] = true;
                    }
                }

                if (cameras.Count > 0)
                {
                    mainTracks = cameras.Select(c => c.ChannelNumber * 100 + 1).Distinct().OrderBy(t => t).ToList();

                    foreach (var cam in cameras)
                    {
                        if (customNames.TryGetValue(cam.ChannelNumber, out var customName) && !string.IsNullOrWhiteSpace(customName))
                        {
                            channelNames[cam.ChannelNumber] = customName;
                        }
                        else if (!string.IsNullOrWhiteSpace(cam.Name))
                        {
                            channelNames[cam.ChannelNumber] = cam.Name;
                        }
                        else if (liveNames.TryGetValue(cam.ChannelNumber, out var liveName) && !string.IsNullOrWhiteSpace(liveName))
                        {
                            channelNames[cam.ChannelNumber] = liveName;
                        }
                    }

                    int fallenCount = cameras.Count(c => !c.IsOnline);
                    outputHandler(fallenCount > 0
                        ? $"Detección inteligente: {mainTracks.Count} cámaras reales ({fallenCount} sin señal actual incluidas para medir su retención en disco)."
                        : $"Detección inteligente: {mainTracks.Count} cámaras reales en línea identificadas.");
                    return (mainTracks, disabledChannels, channelNames, verifiedRealChannels);
                }

                outputHandler("Aviso: No se identificaron cámaras mediante detección inteligente, recurriendo a tracks directos...");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo realizar la detección inteligente de cámaras para tienda {StoreId}, recurriendo a tracks directos.", store.Id);
            }
        }

        // Fallback o modo sin filtro (si SkipNoVideo está desactivado)
        mainTracks = await _apiService.GetMainVideoTracksAsync(httpClient, cancellationToken);
        if (mainTracks.Count == 0)
        {
            outputHandler("Aviso: No se detectaron tracks configurados, usando canales 1-8 por defecto");
            _logger.LogWarning("No se detectaron tracks configurados para NVR, usando configuración por defecto");
            mainTracks = Enumerable.Range(1, 8).Select(channel => channel * 100 + 1).ToList();
        }

        foreach (var kvp in liveNames)
        {
            if (!HikvisionXmlParser.IsDefaultChannelName(kvp.Value, kvp.Key))
            {
                verifiedRealChannels.Add(kvp.Key);
            }
        }

        return (mainTracks, disabledChannels, liveNames, verifiedRealChannels);
    }

    /// <summary>
    /// Consulta el inventario persistido para obtener canales retirados, nombres personalizados y canales reales conocidos.
    /// </summary>
    private async Task<(HashSet<int> retiredChannels, Dictionary<int, string> customNames, HashSet<int> knownActiveChannels)> GetInventoryInfoAsync(
        string storeId, CancellationToken cancellationToken)
    {
        var retiredChannels = new HashSet<int>();
        var customNames = new Dictionary<int, string>();
        var knownActiveChannels = new HashSet<int>();

        if (_scopeFactory == null || string.IsNullOrWhiteSpace(storeId))
            return (retiredChannels, customNames, knownActiveChannels);

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var items = await context.CameraInventory
                .AsNoTracking()
                .Where(c => c.StoreId == storeId)
                .Select(c => new { c.ChannelNumber, c.ChannelName, c.IsRetired, c.IsOnline, c.SerialNumber, c.Model, c.Notes })
                .ToListAsync(cancellationToken);

            foreach (var item in items)
            {
                if (item.IsRetired)
                {
                    retiredChannels.Add(item.ChannelNumber);
                    continue;
                }

                bool hasRealEvidence = item.IsOnline ||
                                       !string.IsNullOrWhiteSpace(item.SerialNumber) ||
                                       !string.IsNullOrWhiteSpace(item.Model) ||
                                       !string.IsNullOrWhiteSpace(item.Notes) ||
                                       !HikvisionXmlParser.IsDefaultChannelName(item.ChannelName, item.ChannelNumber);

                if (hasRealEvidence)
                {
                    knownActiveChannels.Add(item.ChannelNumber);
                }

                if (!string.IsNullOrWhiteSpace(item.ChannelName) && !HikvisionXmlParser.IsDefaultChannelName(item.ChannelName, item.ChannelNumber))
                {
                    customNames[item.ChannelNumber] = item.ChannelName;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error al consultar inventario de cámaras en BD para tienda {StoreId}", storeId);
        }

        return (retiredChannels, customNames, knownActiveChannels);
    }

    /// <summary>
    /// Analiza todos los canales de video de la tienda.
    /// </summary>
    private async Task AnalyzeVideoChannels(
        System.Net.Http.HttpClient httpClient, StoreEntity store, List<int> mainTracks,
        Dictionary<int, bool> disabledChannels, Dictionary<int, string> channelNames,
        HashSet<int> verifiedRealChannels, DateTime? deviceReferenceNow, string? clockDriftWarning,
        List<ChannelResult> results, Action<string> outputHandler, CancellationToken cancellationToken = default,
        Action<AnalysisStatus, string, int?, int?>? reportProgress = null)
    {
        outputHandler($"Analizando {mainTracks.Count} canales de video...");
        reportProgress?.Invoke(AnalysisStatus.Running, $"Escaneando {mainTracks.Count} canales...", 0, mainTracks.Count);

        int current = 0;
        int total = mainTracks.Count;

        // En DVRs el índice de búsqueda ISAPI colapsa si se consulta desde múltiples hilos concurrentes
        // (y HikvisionSearchService ya serializa ContentMgmt/search por host); limitamos el paralelismo de canales
        // a 1 en DVR y máximo 2 en NVR para evitar timeouts innecesarios esperando el semáforo del equipo.
        bool isDvr = string.Equals(store.DeviceType, "DVR", StringComparison.OrdinalIgnoreCase);
        int degree = isDvr ? 1 : Math.Clamp(_appSettings.MaxConnectionsPerServer, 1, 2);

        var orderedTracks = mainTracks.OrderBy(t => t).ToList();
        var channelResults = new System.Collections.Concurrent.ConcurrentBag<ChannelResult>();

        var outputLock = new object();
        void SafeOutput(string message)
        {
            lock (outputLock) outputHandler(message);
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = degree,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(orderedTracks, parallelOptions, async (track, ct) =>
        {
            var channelNumber = track / 100;
            var position = Interlocked.Increment(ref current);

            reportProgress?.Invoke(AnalysisStatus.Running, $"Escaneando Canal {channelNumber}...", position, total);
            SafeOutput($"  [{position}/{total}] Escaneando Canal {channelNumber}...");

            var channelResult = await AnalyzeSingleChannel(
                httpClient, store, track, channelNumber, disabledChannels, channelNames,
                verifiedRealChannels, deviceReferenceNow, clockDriftWarning, SafeOutput, ct);

            if (channelResult.Status != ChannelStatus.NoVideo)
            {
                channelResults.Add(channelResult);
            }
            else
            {
                SafeOutput($"  Canal {channelNumber} omitido (Puerto físico vacío sin señal ni grabaciones)");
            }

            if (_appSettings.InterRequestDelayMs > 0)
                await Task.Delay(_appSettings.InterRequestDelayMs, ct);
        });

        foreach (var channelResult in channelResults.OrderBy(r => r.Channel))
        {
            results.Add(channelResult);
        }

        outputHandler("Escaneo de canales completado.");
    }

    /// <summary>
    /// Analiza un canal individual de video sin omitir jamás cámaras reales caídas que conservan grabaciones en disco.
    /// </summary>
    private async Task<ChannelResult> AnalyzeSingleChannel(
        System.Net.Http.HttpClient httpClient, StoreEntity store, int trackId, int channelNumber,
        Dictionary<int, bool> disabledChannels, Dictionary<int, string> channelNames,
        HashSet<int> verifiedRealChannels, DateTime? deviceReferenceNow, string? clockDriftWarning,
        Action<string> outputHandler, CancellationToken cancellationToken = default)
    {
        var result = CreateChannelResult(store, channelNumber, trackId);

        if (channelNames.TryGetValue(channelNumber, out string? channelName) && !string.IsNullOrWhiteSpace(channelName))
        {
            result.ChannelName = channelName;
        }
        else
        {
            result.ChannelName = $"Canal {channelNumber}";
        }

        try
        {
            bool isSignalOffline = disabledChannels.TryGetValue(channelNumber, out bool isDisabled) && isDisabled;
            bool isKnownRealCamera = verifiedRealChannels.Contains(channelNumber);

            var (firstClip, searchMethod) = await _apiService.FindEarliestRecordingAsync(httpClient, trackId, cancellationToken, outputHandler);
            result.FirstClip = firstClip;
            result.Method = searchMethod;

            if (firstClip == null)
            {
                if (_appSettings.SkipNoVideo && isSignalOffline && !isKnownRealCamera)
                {
                    result.Status = ChannelStatus.NoVideo;
                    return result;
                }

                result.Status = ChannelStatus.NoRecordings;
                if (isSignalOffline)
                {
                    result.DetectedGaps = new List<string> { "Cámara sin señal actual y sin grabaciones en disco" };
                }
            }
            else if (firstClip == DateTime.MinValue)
            {
                result.Status = ChannelStatus.ClockResetError;
            }
            else
            {
                var integrity = await _integrityService.EvaluateChannelIntegrityAsync(
                    httpClient,
                    trackId,
                    firstClip.Value,
                    _appSettings.AnalysisIntegrityMode,
                    cancellationToken,
                    msg => outputHandler(msg),
                    referenceNow: deviceReferenceNow,
                    isSignalCurrentlyOffline: isSignalOffline);

                result.LastClip = integrity.LastClip;
                result.RetentionDays = integrity.EffectiveRetentionDays;
                result.ContinuityPercentage = integrity.ContinuityPercentage;
                result.RecordedDays = integrity.RecordedDays;
                result.SampledDays = integrity.SampledDays;
                result.ContinuityStatus = integrity.ContinuityStatus;
                result.DetectedGaps = new List<string>(integrity.DetectedGaps);
                result.Status = integrity.RecommendedChannelStatus;

                if (searchMethod == SearchMethods.ActiveCycleOrphanSkipped)
                {
                    result.DetectedGaps.Add("Clip antiguo aislado omitido; retención medida sobre ciclo continuo activo");
                }

                if (!string.IsNullOrWhiteSpace(clockDriftWarning))
                {
                    result.DetectedGaps.Add(clockDriftWarning);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error analizando canal {channel} (track {track})", channelNumber, trackId);
            result.Status = ChannelStatus.AnalysisError;
            result.Error = ex.Message;
        }

        return result;
    }

    /// <summary>
    /// Determina si la tienda fue marcada como offline por el monitor de red en un chequeo
    /// suficientemente reciente como para confiar en ese estado y omitir el intento de conexión.
    /// Si nunca fue chequeada o el dato es viejo, devolvemos false (intentamos conectar).
    /// </summary>
    private bool IsRecentlyOffline(StoreEntity store)
    {
        if (store.IsOnline)
            return false;

        if (store.LastOnlineCheck is not DateTime lastCheck)
            return false; // Nunca chequeada: no asumimos nada, intentamos conectar.

        // Ventana de frescura: varios ciclos del monitor, con un mínimo razonable.
        var freshness = TimeSpan.FromSeconds(Math.Max(30, _appSettings.NetworkCheckIntervalSeconds * 3));
        return DateTime.UtcNow - lastCheck <= freshness;
    }

    /// <summary>
    /// Calcula los días de retención desde la fecha del primer clip.
    /// </summary>
    private static int CalculateRetentionDays(DateTime firstClip)
    {
        return (int)Math.Floor((DateTime.UtcNow - firstClip).TotalDays);
    }

    /// <summary>
    /// Valida que el período de retención esté dentro de rangos razonables.
    /// </summary>
    private bool ValidateRetentionPeriod(int retentionDays)
    {
        return RetentionValidation.IsValidRetentionPeriod(retentionDays);
    }

    /// <summary>
    /// Crea un resultado de canal con la información base.
    /// </summary>
    private static VideoRetentionPro.Domain.ValueObjects.ChannelResult CreateChannelResult(StoreEntity store, int channelNumber, int trackId)
    {
        return new ChannelResult
        {
            StoreId = store.Id,
            StoreName = store.Name,
            Channel = channelNumber,
            Track = trackId
        };
    }

    /// <summary>
    /// Crea un resultado de error de conexión.
    /// </summary>
    private static VideoRetentionPro.Domain.ValueObjects.ChannelResult CreateConnectionErrorResult(StoreEntity store, string errorMessage)
    {
        return new ChannelResult
        {
            StoreId = store.Id,
            StoreName = store.Name,
            Status = ChannelStatus.ConnectionError,
            Error = errorMessage
        };
    }

    /// <summary>
    /// Maneja errores críticos durante el análisis.
    /// </summary>
    private void HandleCriticalAnalysisError(StoreEntity store, Exception ex, List<ChannelResult> results, Action<string> outputHandler)
    {
        outputHandler($"ERROR CRÍTICO: {ex.Message}");
        _logger.LogError(ex, "Error crítico procesando tienda {storeId}", store.Id);

        results.Add(new ChannelResult
        {
            StoreId = store.Id,
            StoreName = store.Name,
            Status = ChannelStatus.ProcessingError,
            Error = ex.Message
        });
    }

    #endregion
}
