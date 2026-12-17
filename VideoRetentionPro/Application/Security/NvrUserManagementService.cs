using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Persistence;

namespace VideoRetentionPro.Application.Security;

/// <summary>
/// Orquestador para la gobernanza de identidades, aprovisionamiento de usuarios por cámara,
/// borrado masivo seguro y auditoría forense de cuentas clandestinas en grabadores NVR.
/// </summary>
public class NvrUserManagementService : BaseDbService, INvrUserManagementService
{
    private readonly IHikvisionApiService _apiService;
    private readonly ILogger<NvrUserManagementService> _logger;
    private string? _lastBulkReportFilePath;

    public string? LastBulkReportFilePath => _lastBulkReportFilePath ?? TryFindMostRecentBulkReportFile();

    public NvrUserManagementService(
        IServiceScopeFactory scopeFactory,
        IHikvisionApiService apiService,
        ILogger<NvrUserManagementService> logger)
        : base(scopeFactory)
    {
        _apiService = apiService ?? throw new ArgumentNullException(nameof(apiService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<List<NvrUserAccountEntity>> GetAllUsersAsync(string? storeIdFilter = null, bool includeRetired = false, CancellationToken ct = default)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            var query = context.NvrUsers
                .Include(u => u.Store)
                .AsNoTracking();

            if (!includeRetired)
            {
                query = query.Where(u => !u.IsRetired);
            }

            if (!string.IsNullOrWhiteSpace(storeIdFilter))
            {
                query = query.Where(u => u.StoreId == storeIdFilter);
            }

            return await query
                .OrderBy(u => u.Store.Name)
                .ThenBy(u => u.UserName)
                .ToListAsync(ct);
        });
    }

    /// <inheritdoc />
    public async Task<List<SecurityAlertEntity>> GetSecurityAlertsAsync(bool onlyUnresolved = true, CancellationToken ct = default)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            if (onlyUnresolved)
            {
                // Auto-reconciliación: resolver alertas residuales de cuentas que ya fueron retiradas o autorizadas
                var openAlerts = await context.SecurityAlerts
                    .Where(a => !a.IsResolved && a.AlertType == "UNAUTHORIZED_USER")
                    .ToListAsync(ct);

                if (openAlerts.Count > 0)
                {
                    var storeIds = openAlerts.Select(a => a.StoreId).Distinct().ToList();
                    var inactiveOrAuthUsers = await context.NvrUsers
                        .Where(u => storeIds.Contains(u.StoreId) && (u.IsRetired || u.IsAuthorized))
                        .ToListAsync(ct);

                    bool hasReconciled = false;
                    foreach (var alert in openAlerts)
                    {
                        var match = inactiveOrAuthUsers.FirstOrDefault(u =>
                            u.StoreId == alert.StoreId && IsAlertMatchingUser(alert.Title, u.UserName));

                        if (match != null)
                        {
                            alert.IsResolved = true;
                            alert.ResolvedBy = "Auto-Reconciliación";
                            alert.ResolvedAt = DateTime.UtcNow;
                            alert.ResolutionNotes = match.IsRetired
                                ? $"Auto-resuelto: La cuenta '{match.UserName}' ya fue eliminada del grabador."
                                : $"Auto-resuelto: La cuenta '{match.UserName}' ya figura como autorizada.";
                            hasReconciled = true;
                        }
                    }

                    if (hasReconciled)
                    {
                        await context.SaveChangesAsync(ct);
                    }
                }
            }

            var query = context.SecurityAlerts
                .Include(a => a.Store)
                .AsNoTracking();

            if (onlyUnresolved)
            {
                query = query.Where(a => !a.IsResolved);
            }

            return await query
                .OrderByDescending(a => a.DetectedAt)
                .ToListAsync(ct);
        });
    }

    /// <inheritdoc />
    public async Task<bool> ResolveAlertAsync(int alertId, string resolvedBy, string? resolutionNotes = null, CancellationToken ct = default)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            var alert = await context.SecurityAlerts.FindAsync(new object[] { alertId }, ct);
            if (alert == null) return false;

            alert.IsResolved = true;
            alert.ResolvedBy = resolvedBy;
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionNotes = resolutionNotes;

            await context.SaveChangesAsync(ct);
            return true;
        });
    }

    /// <inheritdoc />
    public async Task<(bool success, string message)> CreateUserAsync(CreateNvrUserRequest request, CancellationToken ct = default)
    {
        if (request.TargetStoreIds == null || request.TargetStoreIds.Count == 0)
        {
            return (false, "Debe seleccionar al menos una tienda destino.");
        }

        var storeId = request.TargetStoreIds[0];

        var store = await ExecuteWithContextAsync(async context =>
            await context.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct));

        if (store == null)
        {
            return (false, "La tienda seleccionada no existe.");
        }

        try
        {
            var nvrConfig = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);
            var (success, message) = await _apiService.CreateUserAsync(client, request, store.Password, ct);

            if (success)
            {
                // Persistir en Base de Datos como cuenta autorizada
                await ExecuteWithContextAsync(async context =>
                {
                    var normalizedUserLower = request.UserName.Trim().ToLower();
                    var existing = await context.NvrUsers
                        .FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName.ToLower() == normalizedUserLower, ct);

                    string allowedChannelsStr = "*";
                    if (!string.Equals(request.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) &&
                        request.ChannelPermissions != null && request.ChannelPermissions.Count > 0)
                    {
                        var allowedList = request.ChannelPermissions
                            .Where(c => c.AllowLive || c.AllowPlayback)
                            .Select(c => c.ChannelNumber)
                            .Distinct()
                            .OrderBy(c => c)
                            .ToList();

                        allowedChannelsStr = allowedList.Count == 0
                            ? ""
                            : (allowedList.Count < request.ChannelPermissions.Count ? string.Join(",", allowedList) : "*");
                    }

                    if (existing == null)
                    {
                        var newAccount = new NvrUserAccountEntity
                        {
                            StoreId = storeId,
                            UserName = request.UserName,
                            UserLevel = request.UserLevel,
                            Priority = request.Priority ?? "normal",
                            AllowedChannels = allowedChannelsStr,
                            AllowLive = request.AllowLive,
                            AllowPlayback = request.AllowPlayback,
                            AllowLogSearch = request.AllowLogSearch,
                            FirstDetectedAt = DateTime.UtcNow,
                            LastSeenAt = DateTime.UtcNow,
                            CreatedAtOnDevice = DateTime.UtcNow,
                            CreatedByDeviceUser = "Consola Central",
                            IsAuthorized = true,
                            IsRetired = false,
                            Notes = request.Notes
                        };
                        context.NvrUsers.Add(newAccount);
                    }
                    else
                    {
                        existing.UserLevel = request.UserLevel;
                        existing.Priority = request.Priority ?? "normal";
                        existing.AllowedChannels = allowedChannelsStr;
                        existing.AllowLive = request.AllowLive;
                        existing.AllowPlayback = request.AllowPlayback;
                        existing.AllowLogSearch = request.AllowLogSearch;
                        existing.LastSeenAt = DateTime.UtcNow;
                        if (existing.IsRetired || existing.CreatedAtOnDevice == null)
                        {
                            existing.CreatedAtOnDevice = DateTime.UtcNow;
                            existing.CreatedByDeviceUser = "Consola Central";
                        }
                        existing.IsAuthorized = true;
                        existing.IsRetired = false;
                        if (!string.IsNullOrWhiteSpace(request.Notes))
                        {
                            existing.Notes = request.Notes;
                        }
                    }

                    // Resolver alertas previas abiertas para este mismo usuario si existían
                    var openAlerts = await context.SecurityAlerts
                        .Where(a => a.StoreId == storeId && !a.IsResolved)
                        .ToListAsync(ct);

                    foreach (var alert in openAlerts.Where(a => IsAlertMatchingUser(a.Title, request.UserName)))
                    {
                        alert.IsResolved = true;
                        alert.ResolvedBy = "Consola Central";
                        alert.ResolvedAt = DateTime.UtcNow;
                        alert.ResolutionNotes = $"Cuenta '{request.UserName}' aprovisionada formalmente desde consola central.";
                    }

                    await context.SaveChangesAsync(ct);
                });
            }

            return (success, message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al crear usuario '{user}' en tienda {store}", request.UserName, store.Name);
            return (false, $"Error al conectar con el grabador: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<BulkOperationResult> BulkCreateUserAsync(CreateNvrUserRequest request, Action<int, int, string>? progressCallback = null, CancellationToken ct = default)
    {
        var result = new BulkOperationResult
        {
            TotalTargeted = request.TargetStoreIds.Count
        };

        if (result.TotalTargeted == 0) return result;

        var stores = await ExecuteWithContextAsync(async context =>
            await context.Stores.AsNoTracking()
                .Where(s => request.TargetStoreIds.Contains(s.Id) && s.Enabled)
                .ToListAsync(ct));

        int completed = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(stores, parallelOptions, async (store, token) =>
        {
            var singleRequest = new CreateNvrUserRequest
            {
                TargetStoreIds = new List<string> { store.Id },
                UserName = request.UserName,
                Password = request.Password,
                UserLevel = request.UserLevel,
                Priority = request.Priority,
                AllowLive = request.AllowLive,
                AllowPlayback = request.AllowPlayback,
                AllowLogSearch = request.AllowLogSearch,
                ChannelPermissions = request.ChannelPermissions,
                Notes = request.Notes
            };

            var (success, msg) = await CreateUserAsync(singleRequest, token);

            lock (result)
            {
                completed++;
                if (success)
                {
                    result.SucceededCount++;
                    result.Details.Add((store.Name, request.UserName, true, msg));
                }
                else
                {
                    result.FailedCount++;
                    result.Details.Add((store.Name, request.UserName, false, msg));
                }
            }

            progressCallback?.Invoke(completed, result.TotalTargeted, $"Procesado {store.Name}: {(success ? "OK" : "Fallo")}");
        });

        result.Messages.Add($"Aprovisionamiento masivo completado. Éxitos: {result.SucceededCount}, Fallos: {result.FailedCount}.");
        PersistBulkOperationReport("Creacion_Usuarios", result);
        return result;
    }

    /// <inheritdoc />
    public async Task<(bool success, string message)> DeleteUserAsync(string storeId, string userName, CancellationToken ct = default)
    {
        if (string.Equals(userName, "admin", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Operación denegada: La cuenta 'admin' está protegida por seguridad contra eliminación.");
        }

        var store = await ExecuteWithContextAsync(async context =>
            await context.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct));

        if (store == null)
        {
            return (false, "La tienda especificada no existe.");
        }

        // Protección adicional si el usuario coincide con la cuenta configurada en la tienda
        if (string.Equals(userName, store.Username, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Operación denegada: No puede eliminar la cuenta '{userName}' porque es la cuenta principal configurada para conectar a esta tienda.");
        }

        try
        {
            var nvrConfig = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);
            var (success, message) = await _apiService.DeleteUserByNameAsync(client, userName, store.Password, ct);

            if (success)
            {
                // Si el NVR confirmó la eliminación (o la cuenta ya no existe allí), marcamos en BD como retirada
                await ExecuteWithContextAsync(async context =>
                {
                    var account = await context.NvrUsers
                        .FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == userName, ct);

                    if (account != null)
                    {
                        account.IsRetired = true;
                        account.LastSeenAt = DateTime.UtcNow;
                    }

                    // Resolver automáticamente cualquier alerta de seguridad abierta para esta cuenta
                    var openAlerts = await context.SecurityAlerts
                        .Where(a => a.StoreId == storeId && !a.IsResolved)
                        .ToListAsync(ct);
                    foreach (var alert in openAlerts.Where(a => IsAlertMatchingUser(a.Title, userName)))
                    {
                        alert.IsResolved = true;
                        alert.ResolvedBy = "Consola Central";
                        alert.ResolvedAt = DateTime.UtcNow;
                        alert.ResolutionNotes = $"Incidente remediado: Cuenta '{userName}' eliminada del grabador.";
                    }

                    await context.SaveChangesAsync(ct);
                });
            }

            return (success, message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al eliminar usuario '{user}' de tienda {store}", userName, store.Name);
            return (false, $"Error al comunicar con el grabador: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<BulkOperationResult> BulkDeleteUsersAsync(BulkDeleteUsersRequest request, Action<int, int, string>? progressCallback = null, CancellationToken ct = default)
    {
        var result = new BulkOperationResult
        {
            TotalTargeted = request.Targets.Count
        };

        if (result.TotalTargeted == 0) return result;

        int completed = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(request.Targets, parallelOptions, async (target, token) =>
        {
            if (string.Equals(target.UserName, "admin", StringComparison.OrdinalIgnoreCase))
            {
                lock (result)
                {
                    completed++;
                    result.SkippedCount++;
                    result.Details.Add(("NVR", target.UserName, false, "Omitido: Cuenta 'admin' protegida."));
                }
                return;
            }

            var (success, message) = await DeleteUserAsync(target.StoreId, target.UserName, token);

            lock (result)
            {
                completed++;
                if (success)
                {
                    result.SucceededCount++;
                    result.Details.Add((target.StoreId, target.UserName, true, message));
                }
                else
                {
                    result.FailedCount++;
                    result.Details.Add((target.StoreId, target.UserName, false, message));
                }
            }

            progressCallback?.Invoke(completed, result.TotalTargeted, $"Eliminando {target.UserName}... {(success ? "OK" : "Fallo")}");
        });

        result.Messages.Add($"Borrado masivo finalizado. Éxitos: {result.SucceededCount}, Fallos: {result.FailedCount}, Omitidos: {result.SkippedCount}.");
        PersistBulkOperationReport("Borrado_Usuarios", result);
        return result;
    }

    /// <inheritdoc />
    public async Task<List<SecurityAlertEntity>> SyncAndAuditStoreUsersAsync(string storeId, CancellationToken ct = default)
    {
        var (_, _, alerts) = await SyncAndAuditStoreInternalAsync(storeId, ct);
        return alerts;
    }

    private async Task<(bool succeeded, string statusDetail, List<SecurityAlertEntity> alerts)> SyncAndAuditStoreInternalAsync(
        string storeId,
        CancellationToken ct = default)
    {
        var alertsGenerated = new List<SecurityAlertEntity>();

        var store = await ExecuteWithContextAsync(async context =>
            await context.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct));

        if (store == null || !store.Enabled)
            return (false, "Tienda inexistente o deshabilitada.", alertsGenerated);

        try
        {
            var nvrConfig = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);
            var currentUsers = await _apiService.GetUsersAsync(client, ct);

            if (currentUsers == null || currentUsers.Count == 0)
            {
                return (false, $"Sin respuesta de ISAPI/Security/users en {store.Ip}:{store.Port} (equipo fuera de línea, timeout o credenciales rechazadas).", alertsGenerated);
            }

            // Consultar logs de seguridad recientes y sesiones vivas para cruzar fechas de creación e IPs de conexión
            var recentLogs = new List<SecurityLogEventDto>();
            try
            {
                recentLogs = await _apiService.GetSecurityLogsAsync(client, DateTime.UtcNow.AddDays(-30), DateTime.UtcNow, ct) ?? new List<SecurityLogEventDto>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudieron obtener logs de seguridad para {store}", store.Name);
            }

            var liveSessions = new List<NvrSession>();
            try
            {
                liveSessions = await _apiService.GetActiveSessionsAsync(client, ct) ?? new List<NvrSession>();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No se pudieron obtener sesiones activas durante auditoría de {store}", store.Name);
            }

            await ExecuteWithContextAsync(async context =>
            {
                var dbUsers = await context.NvrUsers
                    .Where(u => u.StoreId == storeId)
                    .ToListAsync(ct);

                var dbUsersDict = dbUsers
                    .GroupBy(u => u.UserName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        g => g.Key,
                        g => g.OrderByDescending(x => !x.IsRetired).ThenByDescending(x => x.LastSeenAt).First(),
                        StringComparer.OrdinalIgnoreCase);

                var minRecentLogUtc = recentLogs.Count > 0
                    ? recentLogs.Min(l => l.Timestamp.ToUniversalTime()).AddMinutes(-5)
                    : DateTime.UtcNow;

                var existingStoreSessions = recentLogs.Count > 0
                    ? await context.NvrUserSessions
                        .AsNoTracking()
                        .Where(s => s.StoreId == storeId && s.LoginTime >= minRecentLogUtc)
                        .Select(s => new { s.UserName, s.RemoteIp, s.LoginTime })
                        .ToListAsync(ct)
                    : [];

                var openStoreAlerts = await context.SecurityAlerts
                    .Where(a => a.StoreId == storeId && !a.IsResolved)
                    .ToListAsync(ct);

                // Capturar la última marca de auditoría previa de este grabador ANTES de mutar LastSeenAt en el bucle:
                // cualquier cuenta nueva descubierta hoy necesariamente fue creada después de la última auditoría exitosa.
                DateTime? previousStoreAuditUtc = dbUsers.Count > 0
                    ? dbUsers.Max(u => u.LastSeenAt)
                    : null;

                var claimedCreationSeconds = dbUsers
                    .Where(u => u.CreatedAtOnDevice.HasValue)
                    .Select(u => u.CreatedAtOnDevice!.Value.Ticks / TimeSpan.TicksPerSecond)
                    .ToHashSet();

                foreach (var liveUser in currentUsers)
                {
                    int parsedId = int.TryParse(liveUser.Id, out int p) ? p : 0;
                    bool isKnownUser = dbUsersDict.TryGetValue(liveUser.UserName, out var existingAccount) && !existingAccount.IsRetired;

                    DateTime? minCreationUtc;
                    DateTime? maxCreationUtc;
                    if (isKnownUser && existingAccount != null)
                    {
                        maxCreationUtc = existingAccount.FirstDetectedAt;
                        // Si otras cuentas del mismo grabador fueron vistas o retiradas al menos 2 minutos antes de que
                        // esta cuenta fuera detectada, la cuenta no existía en aquella auditoría previa.
                        var priorAuditMarks = dbUsers
                            .Where(o => !string.Equals(o.UserName, liveUser.UserName, StringComparison.OrdinalIgnoreCase))
                            .SelectMany(o => new[] { o.FirstDetectedAt, o.LastSeenAt })
                            .Where(t => t < existingAccount.FirstDetectedAt.AddMinutes(-2))
                            .ToList();
                        minCreationUtc = priorAuditMarks.Count > 0 ? priorAuditMarks.Max().AddSeconds(10) : null;
                    }
                    else
                    {
                        maxCreationUtc = DateTime.UtcNow;
                        minCreationUtc = previousStoreAuditUtc?.AddSeconds(10);
                    }

                    var (resolvedCreationUtc, resolvedCreator, resolvedIp) = ResolveUserForensicTrace(
                        recentLogs,
                        liveSessions,
                        liveUser.UserName,
                        parsedId,
                        minCreationUtc,
                        maxCreationUtc,
                        claimedCreationSeconds);

                    if (resolvedCreationUtc.HasValue)
                    {
                        claimedCreationSeconds.Add(resolvedCreationUtc.Value.Ticks / TimeSpan.TicksPerSecond);
                    }

                    // Si encontramos conexiones en logSearch para cuentas no-admin, asegurarlas también en el historial central de sesiones
                    if (!string.Equals(liveUser.UserName, "admin", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(liveUser.UserName, store.Username, StringComparison.OrdinalIgnoreCase))
                    {
                        var userLoginLogs = recentLogs.Where(l =>
                            string.Equals(l.UserName, liveUser.UserName, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(l.RemoteIp) &&
                            l.MinorType.Contains("Login", StringComparison.OrdinalIgnoreCase)).ToList();

                        foreach (var uLog in userLoginLogs)
                        {
                            var uLogUtc = uLog.Timestamp.ToUniversalTime();
                            var uLogIp = uLog.RemoteIp.Trim();

                            bool sessionExists = context.NvrUserSessions.Local.Any(s =>
                                    s.StoreId == storeId &&
                                    string.Equals(s.UserName, liveUser.UserName, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(s.RemoteIp, uLogIp, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs((s.LoginTime - uLogUtc).TotalMinutes) <= 5)
                                || existingStoreSessions.Any(s =>
                                    string.Equals(s.UserName, liveUser.UserName, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(s.RemoteIp, uLogIp, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs((s.LoginTime - uLogUtc).TotalMinutes) <= 5);

                            if (!sessionExists)
                            {
                                context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
                                {
                                    Id = Guid.NewGuid().ToString(),
                                    StoreId = storeId,
                                    UserName = liveUser.UserName,
                                    UserLevel = liveUser.UserLevel,
                                    RemoteIp = uLogIp,
                                    LoginTime = uLogUtc,
                                    LogoutTime = uLogUtc.AddMinutes(1),
                                    LastHeartbeatAt = DateTime.UtcNow,
                                    DurationMinutes = 1,
                                    IsActive = false,
                                    CaptureSource = "NvrLogAudit",
                                    CreatedAt = DateTime.UtcNow
                                });
                            }
                        }
                    }

                    if (existingAccount != null)
                    {
                        bool wasRetired = existingAccount.IsRetired;

                        // Usuario ya conocido (o re-creado tras haber sido retirado): actualizar telemetría
                        existingAccount.LastSeenAt = DateTime.UtcNow;
                        existingAccount.IsRetired = false;
                        existingAccount.NvrUserId = parsedId;
                        existingAccount.UserLevel = liveUser.UserLevel;
                        existingAccount.Priority = liveUser.Priority;
                        if (!string.IsNullOrWhiteSpace(liveUser.AllowedChannels) && liveUser.AllowedChannels != "*")
                        {
                            existingAccount.AllowedChannels = liveUser.AllowedChannels;
                        }
                        existingAccount.AllowLive = liveUser.AllowLive;
                        existingAccount.AllowPlayback = liveUser.AllowPlayback;
                        existingAccount.AllowLogSearch = liveUser.AllowLogSearch;

                        if (wasRetired)
                        {
                            existingAccount.FirstDetectedAt = DateTime.UtcNow;
                            existingAccount.CreatedAtOnDevice = resolvedCreationUtc;
                            existingAccount.CreatedByDeviceUser = resolvedCreator;
                            existingAccount.CreatedFromIp = resolvedIp;
                        }
                        else
                        {
                            if (existingAccount.CreatedAtOnDevice == null && resolvedCreationUtc.HasValue)
                            {
                                existingAccount.CreatedAtOnDevice = resolvedCreationUtc;
                            }
                            if (string.IsNullOrWhiteSpace(existingAccount.CreatedByDeviceUser) && !string.IsNullOrWhiteSpace(resolvedCreator))
                            {
                                existingAccount.CreatedByDeviceUser = resolvedCreator;
                            }
                            if (string.IsNullOrWhiteSpace(existingAccount.CreatedFromIp) && !string.IsNullOrWhiteSpace(resolvedIp))
                            {
                                existingAccount.CreatedFromIp = resolvedIp;
                            }
                        }

                        // Si existía una alerta sin IP para este usuario y ahora tenemos IP forense, enriquecer la descripción de la alerta
                        if (!string.IsNullOrWhiteSpace(resolvedIp))
                        {
                            var openAlert = openStoreAlerts
                                .FirstOrDefault(a => IsAlertMatchingUser(a.Title, liveUser.UserName));
                            if (openAlert != null && openAlert.Description.Contains("No se encontró registro", StringComparison.OrdinalIgnoreCase))
                            {
                                openAlert.Description = resolvedCreationUtc.HasValue
                                    ? $"Se descubrió el usuario '{liveUser.UserName}' con nivel '{liveUser.UserLevel}' en el NVR ({store.Ip}). Creación registrada el {resolvedCreationUtc.Value.ToLocalTime():dd/MM/yyyy HH:mm:ss} desde la IP {resolvedIp}."
                                    : $"Se descubrió el usuario '{liveUser.UserName}' con nivel '{liveUser.UserLevel}' en el NVR ({store.Ip}). Actividad detectada desde la IP {resolvedIp} (sin log de creación en memoria del NVR).";
                            }
                        }
                    }
                    else
                    {
                        bool isSystemAdmin = string.Equals(liveUser.UserName, store.Username, StringComparison.OrdinalIgnoreCase) ||
                                             string.Equals(liveUser.UserName, "admin", StringComparison.OrdinalIgnoreCase);

                        var newAccount = new NvrUserAccountEntity
                        {
                            StoreId = storeId,
                            NvrUserId = parsedId,
                            UserName = liveUser.UserName,
                            UserLevel = liveUser.UserLevel,
                            Priority = liveUser.Priority,
                            AllowedChannels = string.IsNullOrWhiteSpace(liveUser.AllowedChannels) ? "*" : liveUser.AllowedChannels,
                            AllowLive = liveUser.AllowLive,
                            AllowPlayback = liveUser.AllowPlayback,
                            AllowLogSearch = liveUser.AllowLogSearch,
                            FirstDetectedAt = DateTime.UtcNow,
                            LastSeenAt = DateTime.UtcNow,
                            CreatedAtOnDevice = resolvedCreationUtc,
                            CreatedByDeviceUser = resolvedCreator,
                            CreatedFromIp = resolvedIp,
                            IsAuthorized = isSystemAdmin, // Si es el admin configurado se asume autorizado; si es foráneo, no.
                            IsRetired = false,
                            Notes = isSystemAdmin ? "Cuenta administrativa configurada en tienda." : "Cuenta detectada en grabador sin registro central."
                        };

                        context.NvrUsers.Add(newAccount);

                        if (!isSystemAdmin)
                        {
                            string traceDetail;
                            if (resolvedCreationUtc.HasValue)
                            {
                                var ipPart = !string.IsNullOrWhiteSpace(resolvedIp) ? $" desde IP {resolvedIp}" : " (consola local del grabador)";
                                traceDetail = $"Creación registrada en NVR el {resolvedCreationUtc.Value.ToLocalTime():dd/MM/yyyy HH:mm} por '{resolvedCreator ?? "admin"}'{ipPart}.";
                            }
                            else if (!string.IsNullOrWhiteSpace(resolvedIp))
                            {
                                traceDetail = $"Conexión detectada desde IP {resolvedIp} (fecha de creación ya no disponible en logs del grabador).";
                            }
                            else
                            {
                                traceDetail = "No se encontró registro de creación en la memoria circular de logs del grabador.";
                            }

                            var alert = new SecurityAlertEntity
                            {
                                StoreId = storeId,
                                AlertType = "UNAUTHORIZED_USER",
                                Severity = "CRITICAL",
                                Title = $"Usuario temporal '{liveUser.UserName}' detectado en {store.Name}",
                                Description = $"Se detectó el usuario temporal '{liveUser.UserName}' con rol '{liveUser.UserLevel}' en el NVR ({store.Ip}). {traceDetail}",
                                DetectedAt = DateTime.UtcNow,
                                IsResolved = false
                            };

                            context.SecurityAlerts.Add(alert);
                            alertsGenerated.Add(alert);
                        }
                    }
                }

                // Marcar como retirados los que estaban en BD pero ya no están en el NVR
                var liveUsernames = currentUsers.Select(u => u.UserName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var dbUser in dbUsers)
                {
                    if (!liveUsernames.Contains(dbUser.UserName) && !dbUser.IsRetired)
                    {
                        dbUser.IsRetired = true;
                        dbUser.LastSeenAt = DateTime.UtcNow;

                        // Auto-resolver alertas abiertas para esta cuenta porque ya fue eliminada del grabador
                        foreach (var alert in openStoreAlerts.Where(a => !a.IsResolved && IsAlertMatchingUser(a.Title, dbUser.UserName)))
                        {
                            alert.IsResolved = true;
                            alert.ResolvedBy = "Sincronización NVR";
                            alert.ResolvedAt = DateTime.UtcNow;
                            alert.ResolutionNotes = $"Remediado: La cuenta '{dbUser.UserName}' fue eliminada del grabador físico.";
                        }
                    }
                }

                await context.SaveChangesAsync(ct);
            });

            string okMsg = alertsGenerated.Count > 0
                ? $"Sincronizado ({alertsGenerated.Count} alerta(s) detectada(s))."
                : "Sincronizado y verificado sin anomalías.";
            return (true, okMsg, alertsGenerated);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al sincronizar usuarios de la tienda {store}", store.Name);
            return (false, $"Error al sincronizar {store.Ip}: {ex.Message}", alertsGenerated);
        }
    }

    /// <inheritdoc />
    public async Task<BulkOperationResult> SyncAndAuditAllStoresAsync(Action<int, int, string>? progressCallback = null, CancellationToken ct = default)
    {
        var stores = await ExecuteWithContextAsync(async context =>
            await context.Stores.AsNoTracking().Where(s => s.Enabled).ToListAsync(ct));

        var result = new BulkOperationResult
        {
            TotalTargeted = stores.Count
        };

        int completed = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(stores, parallelOptions, async (store, token) =>
        {
            var (succeeded, statusDetail, alerts) = await SyncAndAuditStoreInternalAsync(store.Id, token);

            lock (result)
            {
                completed++;
                if (succeeded)
                {
                    result.SucceededCount++;
                    string targetInfo = alerts.Count > 0 ? $"{store.Ip} ({alerts.Count} alertas)" : store.Ip;
                    result.Details.Add((store.Name, targetInfo, true, statusDetail));
                }
                else
                {
                    result.FailedCount++;
                    result.Details.Add((store.Name, store.Ip, false, statusDetail));
                }
            }

            progressCallback?.Invoke(completed, result.TotalTargeted, $"Auditando {store.Name}... {(succeeded ? "OK" : "Sin respuesta")}");
        });

        result.Messages.Add($"Auditoría completada: {result.SucceededCount} sincronizados, {result.FailedCount} con fallo/fuera de línea.");
        PersistBulkOperationReport("Auditoria_Grabadores", result);
        return result;
    }

    /// <inheritdoc />
    public async Task<(bool success, string message)> AuthorizeUserAsync(string storeId, string userName, string authorizedBy, string? notes = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storeId) || string.IsNullOrWhiteSpace(userName))
        {
            return (false, "Parámetros inválidos para autorizar la cuenta.");
        }

        return await ExecuteWithContextAsync(async context =>
        {
            var account = await context.NvrUsers
                .FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == userName, ct);

            if (account == null)
            {
                return (false, $"No se encontró la cuenta '{userName}' en el inventario.");
            }

            account.IsAuthorized = true;
            account.LastSeenAt = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(notes))
            {
                account.Notes = notes;
            }
            else
            {
                account.Notes = string.IsNullOrWhiteSpace(account.Notes)
                    ? $"Homologada y autorizada por {authorizedBy}."
                    : $"{account.Notes} | Homologada por {authorizedBy}.";
            }

            // Resolver automáticamente cualquier alerta de seguridad abierta vinculada a esta cuenta
            var openAlerts = await context.SecurityAlerts
                .Where(a => a.StoreId == storeId && !a.IsResolved)
                .ToListAsync(ct);

            foreach (var alert in openAlerts.Where(a => IsAlertMatchingUser(a.Title, userName)))
            {
                alert.IsResolved = true;
                alert.ResolvedBy = authorizedBy;
                alert.ResolvedAt = DateTime.UtcNow;
                alert.ResolutionNotes = $"Cuenta '{userName}' validada y autorizada formalmente en el sistema central.";
            }

            await context.SaveChangesAsync(ct);
            _logger.LogInformation("Usuario '{user}' en tienda {store} homologado y autorizado exitosamente por {authBy}.", userName, storeId, authorizedBy);
            return (true, $"La cuenta '{userName}' ha sido autorizada formalmente y sus alertas asociadas han sido resueltas.");
        });
    }

    /// <inheritdoc />
    public async Task<BulkOperationResult> BulkAuthorizeUsersAsync(List<(string storeId, string userName)> targets, string authorizedBy, string? notes = null, CancellationToken ct = default)
    {
        var result = new BulkOperationResult
        {
            TotalTargeted = targets?.Count ?? 0
        };

        if (targets == null || targets.Count == 0) return result;

        await ExecuteWithContextAsync(async context =>
        {
            var targetStoreIds = targets
                .Where(t => !string.IsNullOrWhiteSpace(t.storeId))
                .Select(t => t.storeId)
                .Distinct()
                .ToList();

            var dbUsersForStores = await context.NvrUsers
                .Where(u => targetStoreIds.Contains(u.StoreId))
                .ToListAsync(ct);

            var openAlertsForStores = await context.SecurityAlerts
                .Where(a => targetStoreIds.Contains(a.StoreId) && !a.IsResolved)
                .ToListAsync(ct);

            foreach (var (storeId, userName) in targets)
            {
                if (string.IsNullOrWhiteSpace(storeId) || string.IsNullOrWhiteSpace(userName))
                {
                    result.FailedCount++;
                    result.Details.Add((storeId ?? "", userName ?? "", false, "Identificadores inválidos."));
                    continue;
                }

                var account = dbUsersForStores.FirstOrDefault(u =>
                    string.Equals(u.StoreId, storeId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));

                if (account == null)
                {
                    result.FailedCount++;
                    result.Details.Add((storeId, userName, false, $"No se encontró la cuenta '{userName}' en el inventario."));
                    continue;
                }

                account.IsAuthorized = true;
                account.LastSeenAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(notes))
                {
                    account.Notes = notes;
                }
                else
                {
                    account.Notes = string.IsNullOrWhiteSpace(account.Notes)
                        ? $"Homologada y autorizada por {authorizedBy}."
                        : $"{account.Notes} | Homologada por {authorizedBy}.";
                }

                foreach (var alert in openAlertsForStores.Where(a =>
                             !a.IsResolved &&
                             string.Equals(a.StoreId, storeId, StringComparison.OrdinalIgnoreCase) &&
                             IsAlertMatchingUser(a.Title, userName)))
                {
                    alert.IsResolved = true;
                    alert.ResolvedBy = authorizedBy;
                    alert.ResolvedAt = DateTime.UtcNow;
                    alert.ResolutionNotes = $"Cuenta '{userName}' validada y autorizada formalmente en el sistema central.";
                }

                result.SucceededCount++;
                result.Details.Add((storeId, userName, true, $"Cuenta '{userName}' homologada y autorizada."));
            }

            await context.SaveChangesAsync(ct);
        });

        _logger.LogInformation("Autorización masiva finalizada: {success}/{total} cuentas autorizadas por {authBy}.", result.SucceededCount, result.TotalTargeted, authorizedBy);
        result.Messages.Add($"Autorización masiva completada: {result.SucceededCount} autorizadas, {result.FailedCount} fallidas.");
        PersistBulkOperationReport("Autorizacion_Usuarios", result);
        return result;
    }

    /// <inheritdoc />
    public async Task<(bool isActive, string stateLabel, string detailText)> GetForensicWorkerStatusAsync(CancellationToken ct = default)
    {
        bool processRunning = false;
        try
        {
            processRunning = System.Diagnostics.Process.GetProcessesByName("VideoRetentionPro.AuditWorker").Length > 0;
        }
        catch
        {
            // Ignorar restricciones de permisos de inspección de procesos
        }

        DateTime? latestWorkerHeartbeat = await ExecuteWithContextAsync(async context =>
            await context.NvrUserSessions
                .AsNoTracking()
                .Where(s => s.CaptureSource != null && s.CaptureSource.StartsWith("ServerWorker"))
                .MaxAsync(s => (DateTime?)s.LastHeartbeatAt, ct));

        var nowUtc = DateTime.UtcNow;
        bool recentHeartbeat = latestWorkerHeartbeat.HasValue && (nowUtc - latestWorkerHeartbeat.Value).TotalMinutes <= 4.0;

        if (processRunning || recentHeartbeat)
        {
            string detail = latestWorkerHeartbeat.HasValue
                ? $"Último latido 24/7: {latestWorkerHeartbeat.Value.ToLocalTime():dd/MM/yyyy HH:mm:ss}"
                : "Servicio AuditWorker activo en este equipo";
            return (true, "● Activo (24/7)", detail);
        }

        if (latestWorkerHeartbeat.HasValue)
        {
            return (false, "● Detenido", $"Sin latido desde {latestWorkerHeartbeat.Value.ToLocalTime():dd/MM/yyyy HH:mm}");
        }

        return (false, "● Solo Manual", "Servicio 24/7 no iniciado (auditoría bajo demanda)");
    }

    private void PersistBulkOperationReport(string operationName, BulkOperationResult result)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "operaciones-masivas");
            System.IO.Directory.CreateDirectory(dir);

            var filePath = System.IO.Path.Combine(dir, $"{operationName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("FechaHora,Operacion,Tienda,Objetivo_IP_o_Usuario,Resultado,DetalleTecnico");

            var stamp = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
            foreach (var d in result.Details.OrderBy(x => x.Success).ThenBy(x => x.StoreName))
            {
                string CsvEscape(string? s) => $"\"{(s ?? string.Empty).Replace("\"", "\"\"")}\"";
                sb.AppendLine(string.Join(",",
                    CsvEscape(stamp),
                    CsvEscape(operationName),
                    CsvEscape(d.StoreName),
                    CsvEscape(d.UserName),
                    CsvEscape(d.Success ? "EXITO" : "FALLO"),
                    CsvEscape(d.Message)));
            }

            System.IO.File.WriteAllText(filePath, sb.ToString(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            _lastBulkReportFilePath = filePath;
            _logger.LogInformation("Bitácora de operación masiva guardada en {Path}", filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo guardar la bitácora CSV de la operación masiva {Op}", operationName);
        }
    }

    private static string? TryFindMostRecentBulkReportFile()
    {
        try
        {
            var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "operaciones-masivas");
            if (!System.IO.Directory.Exists(dir))
                return null;

            return new System.IO.DirectoryInfo(dir)
                .GetFiles("*.csv")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()
                ?.FullName;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resuelve la trazabilidad forense de una cuenta en el NVR separando estrictamente:
    /// 1) Fecha y autor real de creación en el grabador (<c>CreatedAtUtc</c>, <c>CreatedByUser</c>), que SOLO se asigna
    ///    a partir de eventos de configuración de usuarios/seguridad (<c>remoteCfgPara</c> / <c>localCfgPara</c>) ocurridos
    ///    dentro de la ventana cronológica válida (nunca desde un login posterior ni para la cuenta raíz de fábrica 'admin').
    /// 2) IP de origen (<c>SourceIp</c>), priorizando la IP desde donde se ejecutó el alta (<c>CfgPara</c>) o, en su defecto,
    ///    la primera/última conexión directa registrada del propio usuario.
    /// </summary>
    public static (DateTime? CreatedAtUtc, string? CreatedByUser, string? SourceIp) ResolveUserForensicTrace(
        IReadOnlyList<SecurityLogEventDto>? recentLogs,
        IReadOnlyList<NvrSession>? liveSessions,
        string userName,
        int nvrUserId = 0,
        DateTime? minAllowedCreationUtc = null,
        DateTime? maxAllowedCreationUtc = null,
        ISet<long>? alreadyClaimedCreationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(userName))
            return (null, null, null);

        // La cuenta raíz de fábrica (ID 1 / admin) viene preinstalada en el firmware;
        // nunca debe atribuírsele un login rutinario de monitoreo como "fecha de creación".
        bool isFactoryAdmin = nvrUserId == 1 ||
                              string.Equals(userName, "admin", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(userName, "administrator", StringComparison.OrdinalIgnoreCase);

        if (isFactoryAdmin)
            return (null, null, null);

        var safeLogs = recentLogs ?? Array.Empty<SecurityLogEventDto>();

        // 1. Eventos directos del usuario ordenados CRONOLÓGICAMENTE (del más antiguo al más reciente)
        var directLogsAsc = safeLogs
            .Where(l => string.Equals(l.UserName, userName, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(l.Details) && l.Details.Contains(userName, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(l => l.Timestamp.ToUniversalTime())
            .ToList();

        var earliestDirect = directLogsAsc.FirstOrDefault();
        var earliestDirectWithIp = directLogsAsc.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.RemoteIp));
        var activeSessionWithIp = liveSessions?.FirstOrDefault(s =>
            string.Equals(s.UserName, userName, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(s.IpAddress));

        // 2. Cota superior temporal: la cuenta no pudo ser creada después de haber sido detectada por primera vez
        //    ni después de su primer inicio de sesión registrado en el equipo.
        DateTime upperBoundUtc = (maxAllowedCreationUtc ?? DateTime.UtcNow).AddMinutes(3);
        if (earliestDirect != null)
        {
            var firstActivityLimit = earliestDirect.Timestamp.ToUniversalTime().AddMinutes(2);
            if (firstActivityLimit < upperBoundUtc)
            {
                upperBoundUtc = firstActivityLimit;
            }
        }

        // 3. Buscar el evento de alta/modificación de cuentas:
        //    - remoteCfgPara / localCfgPara con paraType user o security
        //    - O un log explícito de creación ejecutado por otro operador cuyo Details nombre al usuario creado (ej. "Add user clandestine_guard")
        var qualifyingCfgLogs = safeLogs
            .Where(l =>
            {
                bool isCfgParaUserOrSecurity =
                    l.MinorType.Contains("CfgPara", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(l.Details) &&
                    (l.Details.Contains("Cuentas de Usuario", StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("Usuario", StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("security", StringComparison.OrdinalIgnoreCase));

                bool isExplicitCreationByAnotherActor =
                    !string.IsNullOrWhiteSpace(l.Details) &&
                    l.Details.Contains(userName, StringComparison.OrdinalIgnoreCase) &&
                    (!string.Equals(l.UserName, userName, StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("Add user", StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("Create", StringComparison.OrdinalIgnoreCase) ||
                     l.Details.Contains("Creación", StringComparison.OrdinalIgnoreCase));

                return isCfgParaUserOrSecurity || isExplicitCreationByAnotherActor;
            })
            .Select(l => (Log: l, Utc: l.Timestamp.ToUniversalTime()))
            .Where(x => x.Utc <= upperBoundUtc &&
                        (!minAllowedCreationUtc.HasValue || x.Utc >= minAllowedCreationUtc.Value) &&
                        (alreadyClaimedCreationSeconds == null || !alreadyClaimedCreationSeconds.Contains(x.Utc.Ticks / TimeSpan.TicksPerSecond)))
            .OrderByDescending(x => x.Utc)
            .ToList();

        // Si el evento CfgPara menciona explícitamente el nombre del usuario, tiene prioridad absoluta;
        // de lo contrario, tomamos el CfgPara válido más cercano inmediatamente anterior a su primera aparición/actividad.
        var explicitUserCfg = qualifyingCfgLogs
            .FirstOrDefault(x => x.Log.Details.Contains(userName, StringComparison.OrdinalIgnoreCase));

        var bestCfg = explicitUserCfg.Log != null
            ? explicitUserCfg
            : qualifyingCfgLogs.FirstOrDefault();

        if (bestCfg.Log != null)
        {
            string? creator = !string.IsNullOrWhiteSpace(bestCfg.Log.UserName)
                ? bestCfg.Log.UserName
                : (bestCfg.Log.MinorType.StartsWith("local", StringComparison.OrdinalIgnoreCase) ? "Consola Local DVR" : null);

            string? sourceIp = !string.IsNullOrWhiteSpace(bestCfg.Log.RemoteIp)
                ? bestCfg.Log.RemoteIp
                : (bestCfg.Log.MinorType.StartsWith("local", StringComparison.OrdinalIgnoreCase)
                    ? "Consola Local"
                    : (earliestDirectWithIp?.RemoteIp ?? activeSessionWithIp?.IpAddress));

            return (bestCfg.Utc, creator, sourceIp);
        }

        // 4. Sin log CfgPara en la memoria circular del NVR: NO inventar ni falsificar CreatedAtUtc con un login o sesión viva.
        //    Únicamente conservar la IP de conexión conocida si el usuario tuvo sesiones remotas.
        string? fallbackIp = earliestDirectWithIp?.RemoteIp ?? activeSessionWithIp?.IpAddress;
        return (null, null, fallbackIp);
    }

    private static bool IsAlertMatchingUser(string? title, string userName)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(userName))
            return false;

        return title.Contains($"'{userName}'", StringComparison.OrdinalIgnoreCase) ||
               title.EndsWith($": {userName}", StringComparison.OrdinalIgnoreCase) ||
               title.EndsWith($"({userName})", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(title.Trim(), userName.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
