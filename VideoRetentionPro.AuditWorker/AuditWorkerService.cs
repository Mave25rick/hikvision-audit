using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Persistence;

namespace VideoRetentionPro.AuditWorker;

/// <summary>
/// Servicio autónomo de recolección y auditoría de sesiones para ejecución 24/7 en el servidor central.
/// Desacoplado totalmente de la aplicación de escritorio; actúa como el único productor
/// que vigila los 108 grabadores e inserta/actualiza de forma atómica en SQL Server.
/// </summary>
public class AuditWorkerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHikvisionApiService _apiService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuditWorkerService> _logger;
    private readonly ConcurrentDictionary<string, DateTime> _lastForensicLogPollUtc = new(StringComparer.OrdinalIgnoreCase);
    private CancellationToken _hostStoppingToken;

    public AuditWorkerService(
        IServiceScopeFactory scopeFactory,
        IHikvisionApiService apiService,
        IConfiguration configuration,
        ILogger<AuditWorkerService> logger)
    {
        _scopeFactory = scopeFactory;
        _apiService = apiService;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _hostStoppingToken = stoppingToken;
        _logger.LogInformation("[OK] VideoRetention AuditWorker iniciado en modo Servidor 24/7.");

        // Pequeña espera inicial de 2 segundos para asegurar inicialización de BD y red
        await Task.Delay(2000, stoppingToken);

        // Limpieza de arranque: cerrar sesiones zombi que quedaron abiertas en ejecuciones anteriores
        try
        {
            await CleanupStaleZombieSessionsAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Advertencia: Error al ejecutar la limpieza de arranque de sesiones zombi.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var intervalSeconds = _configuration.GetValue<int>("AuditWorker:PollingIntervalSeconds", 30);
            if (intervalSeconds < 5) intervalSeconds = 5;

            var parallelism = _configuration.GetValue<int>("AuditWorker:MaxDegreeOfParallelism", 5);
            if (parallelism < 1) parallelism = 1;

            try
            {
                await RunAuditCycleAsync(parallelism, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error crítico no controlado durante el ciclo de auditoría. Se reintentará en el próximo ciclo.");
            }

            _logger.LogDebug("Ciclo de auditoría finalizado. Próxima ejecución en {Seconds} segundos...", intervalSeconds);
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken);
        }

        _logger.LogInformation("[STOP] VideoRetention AuditWorker detenido.");
    }

    private async Task RunAuditCycleAsync(int maxParallelism, CancellationToken ct)
    {
        List<StoreEntity> stores;
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            stores = await context.Stores
                .Where(s => s.Enabled)
                .AsNoTracking()
                .ToListAsync(ct);
        }

        if (!stores.Any())
        {
            _logger.LogDebug("No hay tiendas habilitadas para auditar.");
            return;
        }

        _logger.LogInformation("Auditoría en curso: Verificando sesiones en {Count} grabadores (Paralelismo: {Max})...", stores.Count, maxParallelism);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxParallelism,
            CancellationToken = ct
        };

        int totalSessionsDetected = 0;

        await Parallel.ForEachAsync(stores, parallelOptions, async (store, token) =>
        {
            using var storeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Timeout de 10 segundos por grabador para evitar retrasar el ciclo de 30s si hay tiendas caídas
            storeCts.CancelAfter(TimeSpan.FromSeconds(10));

            try
            {
                int count = await HarvestStoreSessionsAsync(store, storeCts.Token);
                Interlocked.Add(ref totalSessionsDetected, count);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                _logger.LogWarning("Timeout (>10s) al auditar sesiones de tienda {Store} ({Ip}). Se reintentará en el siguiente ciclo.", store.Name, store.Ip);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Error al auditar tienda {Store} ({Ip}): {Msg}", store.Name, store.Ip, ex.Message);
            }
        });

        _logger.LogInformation("Auditoría completada: {Sessions} sesiones vivas monitoreadas en la red.", totalSessionsDetected);
    }

    public async Task<int> HarvestStoreSessionsAsync(StoreEntity store, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var nvrConfig = new NvrConfig
        {
            Ip = store.Ip,
            Port = store.Port,
            Username = store.Username,
            Password = store.Password,
            Protocol = store.Protocol
        };

        var client = _apiService.CreateAuthenticatedClient(nvrConfig);

        List<NvrSession> activeSessions;
        try
        {
            activeSessions = await _apiService.GetActiveSessionsAsync(client, ct);
        }
        catch (OperationCanceledException) when (_hostStoppingToken.IsCancellationRequested)
        {
            // Parada limpia del servicio de Windows: no cerrar falsamente las sesiones activas en curso.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("NVR inalcanzable para tienda {StoreId} ({Ip}): {Msg}. Cerrando sesiones colgadas.", store.Id, store.Ip, ex.Message);
            await CloseStoreOpenSessionsAsync(context, store.Id, CancellationToken.None);
            return 0;
        }

        var dbActiveSessions = await context.NvrUserSessions
            .Where(s => s.StoreId == store.Id && s.IsActive)
            .OrderByDescending(s => s.LastHeartbeatAt)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var matchedDbSessionIds = new HashSet<string>();

        foreach (var nvrSession in activeSessions)
        {
            if (string.IsNullOrWhiteSpace(nvrSession.UserName)) continue;

            var cleanUser = nvrSession.UserName.Trim();
            var cleanIp = string.IsNullOrWhiteSpace(nvrSession.IpAddress) ? "Red Local / Consola" : nvrSession.IpAddress.Trim();

            // Solo emparejar si el registro activo en BD tiene un latido reciente (<= 15 min).
            // Si el latido es más antiguo, se considera zombi/obsoleta y no se secuestra.
            var existing = dbActiveSessions.FirstOrDefault(d =>
                !matchedDbSessionIds.Contains(d.Id) &&
                string.Equals(d.UserName, cleanUser, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(d.RemoteIp, cleanIp, StringComparison.OrdinalIgnoreCase) &&
                (now - d.LastHeartbeatAt).TotalMinutes <= 15);

            if (existing != null)
            {
                // Sigue conectado: actualizar heartbeat y duración
                existing.LastHeartbeatAt = now;
                var duration = (now - existing.LoginTime).TotalMinutes;
                existing.DurationMinutes = Math.Max(1, (int)Math.Round(duration));
                matchedDbSessionIds.Add(existing.Id);
            }
            else
            {
                var loginTime = nvrSession.LoginTime?.ToUniversalTime() ?? now;

                // Buscar sesión previa cerrada recientemente con misma IP o instante de inicio para reanudarla tras microcortes
                var candidateSession = await context.NvrUserSessions
                    .Where(s => s.StoreId == store.Id &&
                                s.UserName == cleanUser &&
                                s.RemoteIp == cleanIp &&
                                !s.IsActive &&
                                !matchedDbSessionIds.Contains(s.Id))
                    .OrderByDescending(s => s.LogoutTime)
                    .FirstOrDefaultAsync(ct);

                bool canResume = candidateSession != null &&
                    (
                        (nvrSession.LoginTime.HasValue && Math.Abs((candidateSession.LoginTime - loginTime).TotalMinutes) < 2) ||
                        (candidateSession.LogoutTime.HasValue && (now - candidateSession.LogoutTime.Value).TotalMinutes <= 15)
                    );

                if (canResume && candidateSession != null)
                {
                    // Reanudar la sesión existente para evitar duplicados y preservar la duración acumulada real
                    candidateSession.IsActive = true;
                    candidateSession.LogoutTime = null;
                    candidateSession.LastHeartbeatAt = now;
                    var duration = (now - candidateSession.LoginTime).TotalMinutes;
                    candidateSession.DurationMinutes = Math.Max(1, (int)Math.Round(duration));
                    matchedDbSessionIds.Add(candidateSession.Id);
                }
                else
                {
                    // Nueva conexión detectada
                    var duration = (now - loginTime).TotalMinutes;

                    var newSession = new NvrUserSessionHistoryEntity
                    {
                        Id = Guid.NewGuid().ToString(),
                        StoreId = store.Id,
                        UserName = cleanUser,
                        UserLevel = string.IsNullOrWhiteSpace(nvrSession.UserLevel) ? "Operator" : nvrSession.UserLevel,
                        RemoteIp = cleanIp,
                        LoginTime = loginTime,
                        LastHeartbeatAt = now,
                        DurationMinutes = Math.Max(1, (int)Math.Round(duration)),
                        IsActive = true,
                        CaptureSource = "ServerWorker24/7",
                        CreatedAt = now
                    };

                    context.NvrUserSessions.Add(newSession);
                    matchedDbSessionIds.Add(newSession.Id);

                    // Detección de cuentas clandestinas
                    await CheckForUnauthorizedUserAlertAsync(context, store.Id, cleanUser, cleanIp, now, ct);
                }
            }
        }

        // Cerrar sesiones que ya no aparecen en el NVR
        var closedSessions = dbActiveSessions.Where(d => !matchedDbSessionIds.Contains(d.Id)).ToList();
        foreach (var closed in closedSessions)
        {
            closed.IsActive = false;
            closed.LogoutTime = now;
            var totalDuration = (now - closed.LoginTime).TotalMinutes;
            closed.DurationMinutes = Math.Max(1, (int)Math.Round(totalDuration));
        }

        // Persistir de inmediato las sesiones activas, cierres y alertas antes de la consulta forense opcional de logs
        // para que un timeout en logSearch de un DVR lento nunca descarte las sesiones recolectadas.
        if (context.ChangeTracker.HasChanges())
        {
            await context.SaveChangesAsync(CancellationToken.None);
        }

        // Complemento forense espaciado (cada 5 min por tienda) con timeout propio para no saturar DVRs ni abortar el ciclo
        bool shouldPollLogs = !_lastForensicLogPollUtc.TryGetValue(store.Id, out var lastLogPoll) ||
                              (now - lastLogPoll).TotalMinutes >= 5.0;

        if (shouldPollLogs && !_hostStoppingToken.IsCancellationRequested)
        {
            _lastForensicLogPollUtc[store.Id] = now;
            try
            {
                using var logCts = CancellationTokenSource.CreateLinkedTokenSource(_hostStoppingToken);
                logCts.CancelAfter(TimeSpan.FromSeconds(8));

                var recentLogs = await _apiService.GetSecurityLogsAsync(client, DateTime.Now.AddMinutes(-15), DateTime.Now, logCts.Token);
                if (recentLogs != null && recentLogs.Count > 0)
                {
                    var nonAdminLogins = recentLogs.Where(l =>
                        !string.IsNullOrWhiteSpace(l.UserName) &&
                        !string.Equals(l.UserName, "admin", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(l.UserName, "administrator", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(l.UserName, store.Username, StringComparison.OrdinalIgnoreCase) &&
                        (l.MinorType.Contains("Login", StringComparison.OrdinalIgnoreCase) ||
                         l.MinorType.Contains("Play", StringComparison.OrdinalIgnoreCase) ||
                         l.MinorType.Contains("Backup", StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(l => l.Timestamp)
                        .ToList();

                    if (nonAdminLogins.Count > 0)
                    {
                        var minLogUtc = nonAdminLogins.Min(l => l.Timestamp.ToUniversalTime()).AddMinutes(-5);
                        var recentDbSessions = await context.NvrUserSessions
                            .AsNoTracking()
                            .Where(s => s.StoreId == store.Id && s.LoginTime >= minLogUtc)
                            .Select(s => new { s.UserName, s.RemoteIp, s.LoginTime })
                            .ToListAsync(CancellationToken.None);

                        var storeUsers = await context.NvrUsers
                            .Where(u => u.StoreId == store.Id && !u.IsRetired)
                            .ToListAsync(CancellationToken.None);

                        foreach (var logEvt in nonAdminLogins)
                        {
                            var logUser = logEvt.UserName.Trim();
                            var logIp = string.IsNullOrWhiteSpace(logEvt.RemoteIp) ? "Red Local / Consola" : logEvt.RemoteIp.Trim();
                            var logUtc = logEvt.Timestamp.ToUniversalTime();

                            bool alreadyRecorded = context.NvrUserSessions.Local.Any(s =>
                                    s.StoreId == store.Id &&
                                    string.Equals(s.UserName, logUser, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(s.RemoteIp, logIp, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs((s.LoginTime - logUtc).TotalMinutes) <= 5)
                                || recentDbSessions.Any(s =>
                                    string.Equals(s.UserName, logUser, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(s.RemoteIp, logIp, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs((s.LoginTime - logUtc).TotalMinutes) <= 5);

                            if (!alreadyRecorded)
                            {
                                var userEntity = storeUsers.FirstOrDefault(u =>
                                    string.Equals(u.UserName, logUser, StringComparison.OrdinalIgnoreCase));

                                if (userEntity != null)
                                {
                                    if (string.IsNullOrWhiteSpace(userEntity.CreatedFromIp))
                                    {
                                        userEntity.CreatedFromIp = logIp;
                                    }
                                    if (userEntity.CreatedAtOnDevice == null)
                                    {
                                        userEntity.CreatedAtOnDevice = logUtc;
                                    }
                                    userEntity.LastSeenAt = now;
                                }

                                context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
                                {
                                    Id = Guid.NewGuid().ToString(),
                                    StoreId = store.Id,
                                    UserName = logUser,
                                    UserLevel = userEntity?.UserLevel ?? "Operator",
                                    RemoteIp = logIp,
                                    LoginTime = logUtc,
                                    LogoutTime = logUtc.AddMinutes(1),
                                    LastHeartbeatAt = now,
                                    DurationMinutes = 1,
                                    IsActive = false,
                                    CaptureSource = "ServerWorker24/7 (LogSearch)",
                                    CreatedAt = now
                                });

                                await CheckForUnauthorizedUserAlertAsync(context, store.Id, logUser, logIp, now, CancellationToken.None);
                            }
                        }

                        if (context.ChangeTracker.HasChanges())
                        {
                            await context.SaveChangesAsync(CancellationToken.None);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (_hostStoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Consulta complementaria de logSearch omitida para {StoreId}: {Msg}", store.Id, ex.Message);
            }
        }

        return activeSessions.Count;
    }

    private static async Task CloseStoreOpenSessionsAsync(RetentionContext context, string storeId, CancellationToken ct)
    {
        var openSessions = await context.NvrUserSessions
            .Where(s => s.StoreId == storeId && s.IsActive)
            .ToListAsync(ct);

        if (!openSessions.Any()) return;

        var now = DateTime.UtcNow;
        foreach (var session in openSessions)
        {
            session.IsActive = false;
            session.LogoutTime = now;
            var duration = (now - session.LoginTime).TotalMinutes;
            session.DurationMinutes = Math.Max(1, (int)Math.Round(duration));
        }

        await context.SaveChangesAsync(ct);
    }

    private static async Task CheckForUnauthorizedUserAlertAsync(
        RetentionContext context,
        string storeId,
        string userName,
        string ipAddress,
        DateTime now,
        CancellationToken ct)
    {
        if (string.Equals(userName, "admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(userName, "administrator", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var userAccount = await context.NvrUsers
            .FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == userName && !u.IsRetired, ct);

        bool isUnauthorized = userAccount == null || !userAccount.IsAuthorized;

        if (isUnauthorized)
        {
            string expectedTitle = $"Sesión de cuenta no autorizada detectada: {userName}";
            string quotedUser = $"'{userName}'";
            string colonSuffix = $": {userName}";

            bool existsInLocal = context.SecurityAlerts.Local.Any(a =>
                a.StoreId == storeId &&
                a.AlertType == "UNAUTHORIZED_USER" &&
                !a.IsResolved &&
                (string.Equals(a.Title, expectedTitle, StringComparison.OrdinalIgnoreCase) ||
                 a.Title.EndsWith(colonSuffix, StringComparison.OrdinalIgnoreCase) ||
                 a.Title.Contains(quotedUser, StringComparison.OrdinalIgnoreCase)));

            var recentAlertExists = existsInLocal || await context.SecurityAlerts
                .AnyAsync(a => a.StoreId == storeId &&
                               a.AlertType == "UNAUTHORIZED_USER" &&
                               !a.IsResolved &&
                               (a.Title == expectedTitle ||
                                a.Title.EndsWith(colonSuffix) ||
                                a.Title.Contains(quotedUser)), ct);

            if (!recentAlertExists)
            {
                string alertReason = userAccount == null
                    ? "Esta cuenta no está autorizada ni registrada en el inventario central."
                    : "Esta cuenta está registrada pero figura con estado 'Usuario Temporal / No Autorizado'.";

                context.SecurityAlerts.Add(new SecurityAlertEntity
                {
                    StoreId = storeId,
                    AlertType = "UNAUTHORIZED_USER",
                    Severity = "CRITICAL",
                    Title = expectedTitle,
                    Description = $"El grabador reportó una conexión activa para el usuario '{userName}' desde la IP {ipAddress}. {alertReason}",
                    DetectedAt = now,
                    IsResolved = false
                });
            }
        }
    }

    /// <summary>
    /// Limpieza de arranque: Cierra sesiones que quedaron marcadas como activas (IsActive = true)
    /// pero cuyo último latido es anterior al umbral de tolerancia (10 minutos),
    /// típicamente tras un reinicio del servidor o cierre forzado del worker.
    /// </summary>
    public async Task<int> CleanupStaleZombieSessionsAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var cutoff = DateTime.UtcNow.AddMinutes(-10);
        var staleSessions = await context.NvrUserSessions
            .Where(s => s.IsActive && s.LastHeartbeatAt < cutoff)
            .ToListAsync(ct);

        if (!staleSessions.Any()) return 0;

        _logger.LogInformation("Limpieza de arranque: Cerrando {Count} sesiones zombies con latido desactualizado (>10 min)...", staleSessions.Count);

        foreach (var s in staleSessions)
        {
            s.IsActive = false;
            var logout = s.LastHeartbeatAt;
            s.LogoutTime = logout;
            var duration = (logout - s.LoginTime).TotalMinutes;
            s.DurationMinutes = Math.Max(1, (int)Math.Round(duration));
        }

        await context.SaveChangesAsync(ct);
        _logger.LogInformation("[OK] Limpieza de arranque completada. {Count} sesiones zombies cerradas.", staleSessions.Count);
        return staleSessions.Count;
    }
}

