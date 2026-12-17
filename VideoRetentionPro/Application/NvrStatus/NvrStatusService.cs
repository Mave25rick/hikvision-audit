using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Application.NvrStatus;
using System.Collections.Generic;
using System.Linq;
using VideoRetentionPro.Domain.Entities;
using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net.NetworkInformation;

namespace VideoRetentionPro.Application.NvrStatus;

public class PingResult
{
    public bool IsReachable { get; set; }
    public long RoundtripTime { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}

public class NvrStatusService
{
    private readonly IHikvisionApiService _apiService;
    private readonly IStoreService _storeService;
    private readonly AppSettings _appSettings;
    private readonly ILogger<NvrStatusService> _logger;

    public NvrStatusService(
        IHikvisionApiService apiService,
        IStoreService storeService,
        AppSettings appSettings,
        ILogger<NvrStatusService> logger)
    {
        _apiService = apiService;
        _storeService = storeService;
        _appSettings = appSettings;
        _logger = logger;
    }

    /// <summary>
    /// Realiza un ping ICMP a la dirección IP especificada.
    /// </summary>
    public async Task<PingResult> PingStoreAsync(string ipAddress, int? timeout = null)
    {
        int effectiveTimeout = timeout ?? (_appSettings.PingTimeoutMs > 0 ? _appSettings.PingTimeoutMs : 3000);
        try
        {
            using var ping = new Ping();
            _logger.LogDebug("Haciendo ping a {IP} con timeout de {Timeout}ms", ipAddress, effectiveTimeout);
            
            var reply = await ping.SendPingAsync(ipAddress, effectiveTimeout);
            
            if (reply.Status == IPStatus.Success)
            {
                _logger.LogInformation("Ping exitoso a {IP}: {Time}ms", ipAddress, reply.RoundtripTime);
                return new PingResult
                {
                    IsReachable = true,
                    RoundtripTime = reply.RoundtripTime
                };
            }
            else
            {
                _logger.LogWarning("Ping a {IP} falló: {Status}", ipAddress, reply.Status);
                return new PingResult
                {
                    IsReachable = false,
                    ErrorMessage = $"Estado: {reply.Status}"
                };
            }
        }
        catch (PingException ex)
        {
            _logger.LogError(ex, "Error de ping a {IP}", ipAddress);
            return new PingResult
            {
                IsReachable = false,
                ErrorMessage = ex.InnerException?.Message ?? ex.Message
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado haciendo ping a {IP}", ipAddress);
            return new PingResult
            {
                IsReachable = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task CheckAllStoresStatusAsync(CancellationToken cancellationToken = default)
    {
        var stores = await _storeService.GetAllStoresAsync();
        _logger.LogInformation("Verificando estado de {Count} tiendas registradas...", stores.Count);

        await Parallel.ForEachAsync(stores,
            new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = cancellationToken },
            async (store, ct) => await CheckStoreStatusAsync(store, ct));

        _logger.LogInformation("Verificación de estado completada.");
    }

    public async Task<bool> CheckStoreStatusAsync(StoreEntity store, CancellationToken cancellationToken = default)
    {
        try
        {
            var nvrConfig = NvrConfig.FromStore(store);

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);
            bool isOnline = await _apiService.ValidateConnectionAsync(client, cancellationToken);

            int? sessionCount = null;
            if (isOnline)
            {
                try 
                {
                    var sessions = await _apiService.GetActiveSessionsAsync(client, cancellationToken);
                    sessionCount = sessions.Count;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Online, pero falló conteo de sesiones para {StoreId}: {Msg}", store.Id, ex.Message);
                }
            }

            store.ActiveSessionCount = sessionCount; 
            await _storeService.UpdateStoreStatusAsync(store.Id, isOnline, sessionCount); 
            
            return isOnline;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falló la verificación de estado para {StoreId}", store.Id);
            await _storeService.UpdateStoreStatusAsync(store.Id, false, null);
            return false;
        }
    }
    public async Task CheckStoresStatusWithProgressAsync(
        List<StoreEntity> stores, 
        Action<string, bool, int?> onStatusChanged,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Verificando estado de {Count} tiendas en tiempo real...", stores.Count);

        var parallelOptions = new ParallelOptions 
        { 
            MaxDegreeOfParallelism = 5,
            CancellationToken = cancellationToken 
        };

        await Parallel.ForEachAsync(stores, parallelOptions, async (store, ct) =>
        {
            try
            {
                bool isOnline = await CheckStoreStatusAsync(store, ct);
                onStatusChanged?.Invoke(store.Id, isOnline, store.ActiveSessionCount);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Error verificando tienda {Id}: {Msg}", store.Id, ex.Message);
                onStatusChanged?.Invoke(store.Id, false, null);
            }
        });

        _logger.LogInformation("Verificación en tiempo real completada.");
    }
}
