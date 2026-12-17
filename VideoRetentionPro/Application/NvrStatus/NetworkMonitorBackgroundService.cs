using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VideoRetentionPro.Application.NvrStatus;

/// <summary>
/// Event arguments for when an NVR's status changes during background monitoring
/// </summary>
public class NvrStatusChangedEventArgs : EventArgs
{
    public string StoreId { get; }
    public bool IsOnline { get; }
    public int? SessionCount { get; }

    public NvrStatusChangedEventArgs(string storeId, bool isOnline, int? sessionCount)
    {
        StoreId = storeId;
        IsOnline = isOnline;
        SessionCount = sessionCount;
    }
}

/// <summary>
/// Background service that periodically checks the status of all enabled NVRs.
/// Incluye backoff adaptativo para tiendas fuera de línea (evita saturar los logs y sockets
/// golpeando cada 15-30s grabadores apagados, espaciándolos hasta 3 minutos).
/// </summary>
public class NetworkMonitorBackgroundService : BackgroundService
{
    private readonly IStoreService _storeService;
    private readonly NvrStatusService _nvrStatusService;
    private readonly ILogger<NetworkMonitorBackgroundService> _logger;
    private readonly AppSettings _appSettings;
    private readonly object _refreshLock = new();
    private CancellationTokenSource? _refreshCts;
    private bool _immediateRequested;

    private readonly ConcurrentDictionary<string, (int ConsecutiveFailures, DateTime NextCheckUtc)> _offlineBackoff = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler<NvrStatusChangedEventArgs>? NvrStatusChanged;

    public NetworkMonitorBackgroundService(
        IStoreService storeService,
        NvrStatusService nvrStatusService,
        AppSettings appSettings,
        ILogger<NetworkMonitorBackgroundService> logger)
    {
        _storeService = storeService;
        _nvrStatusService = nvrStatusService;
        _appSettings = appSettings;
        _logger = logger;
    }

    public void TriggerImmediateCheck()
    {
        _logger.LogInformation("Forzando chequeo de red inmediato por solicitud externa (backoff reiniciado).");
        _offlineBackoff.Clear();

        lock (_refreshLock)
        {
            _immediateRequested = true;
            try
            {
                _refreshCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // El ciclo anterior ya estaba saliendo de la espera.
            }
        }
    }

    /// <summary>
    /// Filtra las tiendas que deben verificarse en el ciclo actual según su estado de backoff por desconexión.
    /// </summary>
    public List<StoreEntity> SelectStoresDueForCheck(IEnumerable<StoreEntity> allStores, DateTime nowUtc)
    {
        var due = new List<StoreEntity>();
        foreach (var store in allStores)
        {
            if (_offlineBackoff.TryGetValue(store.Id, out var state) && nowUtc < state.NextCheckUtc)
            {
                continue;
            }
            due.Add(store);
        }
        return due;
    }

    /// <summary>
    /// Registra el resultado de conectividad de una tienda para actualizar o limpiar su backoff adaptativo.
    /// </summary>
    public void RecordCheckOutcome(string storeId, bool isOnline, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(storeId))
            return;

        if (isOnline)
        {
            _offlineBackoff.TryRemove(storeId, out _);
            return;
        }

        int failures = _offlineBackoff.TryGetValue(storeId, out var prev) ? prev.ConsecutiveFailures + 1 : 1;
        // 1er fallo: se reintenta en el próximo ciclo normal para descartar microcorte.
        // 2do fallo: espera 2 minutos. 3er+ fallo: espera 3.5 minutos.
        TimeSpan cooldown = failures switch
        {
            <= 1 => TimeSpan.Zero,
            2 => TimeSpan.FromMinutes(2),
            _ => TimeSpan.FromMinutes(3.5)
        };

        _offlineBackoff[storeId] = (failures, nowUtc.Add(cooldown));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.IsDemoMode)
        {
            _logger.LogInformation("NetworkMonitorBackgroundService desactivado en modo demostración.");
            return;
        }

        _logger.LogInformation("NetworkMonitorBackgroundService is starting.");

        await InterruptibleDelayAsync(TimeSpan.FromSeconds(3), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_appSettings.EnableNetworkMonitor)
            {
                try
                {
                    await RunHealthCheckAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error occurred executing NVR health check in background. Will retry in the next cycle.");
                }
            }

            var interval = TimeSpan.FromSeconds(_appSettings.NetworkCheckIntervalSeconds > 0
                ? _appSettings.NetworkCheckIntervalSeconds
                : 30);
            await InterruptibleDelayAsync(interval, stoppingToken);
        }

        _logger.LogInformation("NetworkMonitorBackgroundService is stopping.");
    }

    private async Task InterruptibleDelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        CancellationTokenSource? localCts;
        lock (_refreshLock)
        {
            if (_immediateRequested)
            {
                _immediateRequested = false;
                return;
            }

            localCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _refreshCts = localCts;
        }

        try
        {
            await Task.Delay(delay, localCts.Token);
        }
        catch (TaskCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Solicitud inmediata recibida vía TriggerImmediateCheck().
        }
        finally
        {
            lock (_refreshLock)
            {
                if (ReferenceEquals(_refreshCts, localCts))
                {
                    _refreshCts = null;
                }
                _immediateRequested = false;
            }
            localCts.Dispose();
        }
    }

    private async Task RunHealthCheckAsync(CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested) return;

        var allStores = await _storeService.GetAllStoresAsync();
        if (!allStores.Any()) return;

        var nowUtc = DateTime.UtcNow;
        var dueStores = SelectStoresDueForCheck(allStores, nowUtc);
        if (dueStores.Count == 0) return;

        await _nvrStatusService.CheckStoresStatusWithProgressAsync(dueStores, (storeId, isOnline, sessionCount) =>
        {
            RecordCheckOutcome(storeId, isOnline, DateTime.UtcNow);
            RaiseStatusChanged(new NvrStatusChangedEventArgs(storeId, isOnline, sessionCount));
        }, stoppingToken);
    }

    private void RaiseStatusChanged(NvrStatusChangedEventArgs e)
    {
        try
        {
            NvrStatusChanged?.Invoke(this, e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error dispatching NVR status changed event for Store {StoreId}", e.StoreId);
        }
    }
}
