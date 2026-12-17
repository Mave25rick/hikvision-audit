using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Hikvision.Retry;
using VideoRetentionPro.Infrastructure.Hikvision.Search;

namespace VideoRetentionPro.Infrastructure.Hikvision.Client;

/// <summary>
/// Servicio para interactuar con la API de Hikvision NVR.
/// Implementa autenticación Digest con cache de clientes para mantener estado de sesión.
/// Usa HttpClient manual (NO IHttpClientFactory) porque Digest requiere persistencia de estado.
/// </summary>
public class HikvisionApiService : IHikvisionApiService, IDisposable
{
    #region Constants and Fields

    private static readonly XNamespace HikvisionNamespace = "http://www.hikvision.com/ver20/XMLSchema";

    private sealed class ManagedCachedHttpClient : HttpClient
    {
        private long _lastAccessTicks;

        public ManagedCachedHttpClient(HttpMessageHandler handler)
            : base(handler, disposeHandler: true)
        {
            Touch();
        }

        public DateTime LastAccessUtc => new(Interlocked.Read(ref _lastAccessTicks), DateTimeKind.Utc);

        public void Touch() => Interlocked.Exchange(ref _lastAccessTicks, DateTime.UtcNow.Ticks);

        protected override void Dispose(bool disposing)
        {
            // Ignorar Dispose externo para proteger instancias compartidas en caché.
        }

        internal void ForceDispose() => base.Dispose(true);
    }

    private sealed record CachedClientEntry(ManagedCachedHttpClient Client, string ConfigSignature);

    private readonly AppSettings _appSettings;
    private readonly AppSettingsManager? _settingsManager;
    private readonly HikvisionXmlParser _xmlParser;
    private readonly ILogger<HikvisionApiService> _logger;
    private readonly IHikvisionSearchService _searchService;
    private bool _disposed;
    
    /// <summary>
    /// Caché de clientes HTTP por destino (IP:Puerto) para reutilizar sesiones HTTP Digest autenticadas,
    /// con invalidación automática por firma hash cuando cambian credenciales o protocolo.
    /// </summary>
    private readonly ConcurrentDictionary<string, Lazy<CachedClientEntry>> _clientCache = new();
    private readonly ConcurrentQueue<(ManagedCachedHttpClient Client, DateTime RetiredUtc)> _retiredClients = new();
    private readonly ConcurrentDictionary<string, (string? MetaDomain, string? LogNamespace)> _logDialectCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Recuerda por NVR (clave: "operación|BaseAddress") qué endpoint respondió con datos
    /// válidos, para ir directo a él en llamadas posteriores en lugar de re-sondear la lista.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _endpointCache = new();
    private const string UnsupportedEndpoint = "__UNSUPPORTED__";
    private readonly System.Timers.Timer _cacheCleanupTimer;
    private readonly IEnumerable<ISearchStrategy> _searchStrategies;

    #endregion

    #region Constructor

    public HikvisionApiService(
        AppSettings appSettings, 
        AppSettingsManager settingsManager, 
        HikvisionXmlParser xmlParser,
        IEnumerable<ISearchStrategy> searchStrategies,
        IHikvisionSearchService searchService,
        ILogger<HikvisionApiService> logger)
    {
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _settingsManager = settingsManager;
        _xmlParser = xmlParser ?? throw new ArgumentNullException(nameof(xmlParser));
        _searchStrategies = searchStrategies ?? throw new ArgumentNullException(nameof(searchStrategies));
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Suscribirse a cambios de configuración para actualizar timeout dinámicamente
        if (_settingsManager != null)
        {
            _settingsManager.SettingsChanged += OnSettingsChanged;
        }

        // Configurar timer para limpiar clientes inactivos por más de 10 minutos
        _cacheCleanupTimer = new System.Timers.Timer(TimeSpan.FromMinutes(5).TotalMilliseconds);
        _cacheCleanupTimer.Elapsed += CleanExpiredCache;
        _cacheCleanupTimer.AutoReset = true;
        _cacheCleanupTimer.Enabled = true;
    }

    private void CleanExpiredCache(object? sender, System.Timers.ElapsedEventArgs e)
    {
        var now = DateTime.UtcNow;
        var expirationTime = now.AddMinutes(-15);
        foreach (var kvp in _clientCache)
        {
            if (!kvp.Value.IsValueCreated)
                continue;

            var entry = kvp.Value.Value;
            if (entry.Client.LastAccessUtc < expirationTime)
            {
                var cacheKey = kvp.Key;
                _logger.LogInformation("Removiendo cliente inactivo del caché por desuso: {key}", cacheKey);
                if (_clientCache.TryRemove(kvp))
                {
                    RetireClient(entry.Client);
                }
            }
        }

        DrainRetiredClients(forceAll: false);
    }

    private void RetireClient(ManagedCachedHttpClient? client)
    {
        if (client == null) return;
        _retiredClients.Enqueue((client, DateTime.UtcNow));
    }

    private void DrainRetiredClients(bool forceAll)
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-2);
        int count = _retiredClients.Count;
        for (int i = 0; i < count; i++)
        {
            if (!_retiredClients.TryDequeue(out var item))
                break;

            if (forceAll || item.RetiredUtc <= cutoff)
            {
                try { item.Client.ForceDispose(); }
                catch (Exception ex) { _logger.LogDebug(ex, "Error al liberar cliente retirado"); }
            }
            else
            {
                _retiredClients.Enqueue(item);
            }
        }
    }

    /// <summary>
    /// Maneja cambios en la configuración de la aplicación.
    /// Limpia cache de clientes para que se recreen con nuevos valores.
    /// </summary>
    private void OnSettingsChanged(object? sender, AppSettings newSettings)
    {
        _logger.LogInformation("Configuración actualizada. TimeoutSeconds: {Timeout}, MaxRetries: {Retries}", 
            newSettings.TimeoutSeconds, newSettings.MaxRetries);
        
        // Limpiar cache de clientes para que se recreen con el nuevo timeout
        ClearAllClientCache();
        
        _logger.LogInformation("Cache de clientes HTTP limpiado. Próximas conexiones usarán nueva configuración");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_settingsManager != null)
        {
            _settingsManager.SettingsChanged -= OnSettingsChanged;
        }

        _cacheCleanupTimer.Stop();
        _cacheCleanupTimer.Elapsed -= CleanExpiredCache;
        _cacheCleanupTimer.Dispose();

        ClearAllClientCache(forceDisposeNow: true);
        GC.SuppressFinalize(this);
    }

    #endregion

    #region Public Methods

    /// <inheritdoc />
    public HttpClient CreateAuthenticatedClient(NvrConfig nvr)
    {
        ValidateNvrConfig(nvr);

        var cacheKey = $"{nvr.Ip}:{nvr.Port}";
        var sigBytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{nvr.Protocol}://{nvr.Username}:{nvr.Password}@{nvr.Ip}:{nvr.Port}"));
        var configSignature = Convert.ToHexString(sigBytes);

        // Si las credenciales o protocolo cambiaron para esta IP:Puerto, invalidar el cliente anterior
        if (_clientCache.TryGetValue(cacheKey, out var existingLazy) &&
            existingLazy.IsValueCreated &&
            !string.Equals(existingLazy.Value.ConfigSignature, configSignature, StringComparison.Ordinal))
        {
            _logger.LogInformation("Credenciales o protocolo actualizados para {CacheKey}. Recreando HttpClient.", cacheKey);
            if (_clientCache.TryRemove(KeyValuePair.Create(cacheKey, existingLazy)))
            {
                RetireClient(existingLazy.Value.Client);
            }
            RemoveEndpointCacheForHost(nvr.Ip, nvr.Port);
        }

        var lazyEntry = _clientCache.GetOrAdd(cacheKey, _ => new Lazy<CachedClientEntry>(() =>
        {
            var baseUri = new Uri($"{nvr.Protocol}://{nvr.Ip}:{nvr.Port}/");
            var credentials = CreateCredentials(baseUri, nvr.Username, nvr.Password);
            var connectSeconds = Math.Clamp(_appSettings.TimeoutSeconds, 3, 8);

            var handler = new SocketsHttpHandler
            {
                Credentials = credentials,
                PreAuthenticate = false, // Requerido para negociación challenge-response HTTP Digest
                UseCookies = true,
                CookieContainer = new CookieContainer(),
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                MaxConnectionsPerServer = Math.Max(1, _appSettings.MaxConnectionsPerServer),
                ConnectTimeout = TimeSpan.FromSeconds(connectSeconds),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true
                }
            };

            var client = new ManagedCachedHttpClient(handler)
            {
                BaseAddress = baseUri,
                Timeout = TimeSpan.FromSeconds(_appSettings.TimeoutSeconds)
            };

            client.DefaultRequestHeaders.Add("User-Agent", "VideoRetentionPro/2.0");
            client.DefaultRequestHeaders.Add("Accept", "application/xml, text/xml, */*");
            client.DefaultRequestHeaders.Add("Cache-Control", "no-cache");
            client.DefaultRequestHeaders.Add("Connection", "keep-alive");
            
            return new CachedClientEntry(client, configSignature);
        }, LazyThreadSafetyMode.ExecutionAndPublication));

        var resolved = lazyEntry.Value;
        resolved.Client.Touch();
        return resolved.Client;
    }

    /// <summary>
    /// Limpia el cache de clientes para un NVR específico.
    /// </summary>
    public void ClearClientCache(NvrConfig nvr)
    {
        var cacheKey = $"{nvr.Ip}:{nvr.Port}";
        if (_clientCache.TryRemove(cacheKey, out var lazyEntry) && lazyEntry.IsValueCreated)
        {
            RetireClient(lazyEntry.Value.Client);
        }
        RemoveEndpointCacheForHost(nvr.Ip, nvr.Port);
    }

    private void RemoveEndpointCacheForHost(string ip, int port)
    {
        var hostSegment = $"://{ip}:{port}/";
        foreach (var key in _endpointCache.Keys)
        {
            if (key.Contains(hostSegment, StringComparison.OrdinalIgnoreCase))
            {
                _endpointCache.TryRemove(key, out _);
            }
        }
        _logDialectCache.TryRemove($"{ip}:{port}", out _);
    }

    /// <summary>
    /// Limpia internamente todo el cache de clientes HTTP ante cambios de configuración o cierre.
    /// </summary>
    private void ClearAllClientCache(bool forceDisposeNow = false)
    {
        foreach (var kvp in _clientCache)
        {
            if (_clientCache.TryRemove(kvp) && kvp.Value.IsValueCreated)
            {
                if (forceDisposeNow)
                {
                    try { kvp.Value.Value.Client.ForceDispose(); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Error al liberar cliente {CacheKey}", kvp.Key); }
                }
                else
                {
                    RetireClient(kvp.Value.Value.Client);
                }
            }
        }
        
        _endpointCache.Clear();
        _logDialectCache.Clear();

        if (forceDisposeNow)
        {
            DrainRetiredClients(forceAll: true);
        }
    }

    /// <inheritdoc />
    public async Task<bool> ValidateConnectionAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        try
        {
            (client as ManagedCachedHttpClient)?.Touch();

            var basic = await TestBasicConnectivity(client, cancellationToken);
            if (basic == ConnectivityResult.Unreachable)
            {
                return false;
            }
            if (basic == ConnectivityResult.Authenticated)
            {
                return true;
            }
            if (basic == ConnectivityResult.Unauthorized)
            {
                // No insistir con otros endpoints tras un 401 para evitar disparar "Illegal Login Lock" en el NVR.
                _logger.LogWarning("Credenciales rechazadas (401) en {baseUri}; abortando sondeo adicional.", client.BaseAddress);
                return false;
            }

            // Solo cuando deviceInfo devuelve 404/403/501 en firmwares legados probamos endpoints alternativos
            var endpoints = new[]
            {
                "ISAPI/System/status",
                "ISAPI/System/capabilities"
            };

            foreach (var endpoint in endpoints)
            {
                try
                {
                    using var response = await SendRequestWithRetryAsync(
                        () => client.GetAsync(endpoint, cancellationToken), cancellationToken);

                    if (response?.IsSuccessStatusCode == true)
                    {
                        return true;
                    }

                    if (response?.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        _logger.LogWarning("Credenciales rechazadas (401) en {baseUri}", client.BaseAddress);
                        return false;
                    }
                    
                    if (response?.StatusCode == HttpStatusCode.Forbidden)
                    {
                        _logger.LogWarning("Usuario sin permisos suficientes en NVR");
                        continue;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    continue;
                }
            }

            _logger.LogError("Fallo de autenticación en {baseUri}", client.BaseAddress);
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validando conexión a {baseUri}", client.BaseAddress);
            return false;
        }
    }

    /// <summary>
    /// Obtiene la lista de tracks principales (canales de video) configurados en el NVR.
    /// Intenta múltiples endpoints para compatibilidad con DVR antiguos, recordando por
    /// NVR cuál funcionó para evitar re-sondear en análisis posteriores.
    /// </summary>
    public Task<List<int>> GetMainVideoTracksAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        var endpoints = new[]
        {
            "ISAPI/ContentMgmt/record/tracks",         // DVR - tracks de grabación directos (más confiable)
            "ISAPI/System/Video/inputs/channels",      // DVR antiguos - entrada de video
            "ISAPI/Streaming/channels",                // NVR/DVR modernos (más común)
            "ISAPI/ContentMgmt/InputProxy/channels"    // NVR con cámaras IP
        };

        return QueryWithEndpointCacheAsync(
            client, "MainVideoTracks", endpoints,
            (endpoint, xml) => _xmlParser.ParseMainVideoTracks(xml, endpoint),
            tracks => tracks.Count > 0,
            new List<int>(),
            cancellationToken);
    }

    /// <summary>
    /// Obtiene en una sola petición HTTP sobre <c>ISAPI/System/Video/inputs/channels</c>
    /// tanto el mapa de canales sin señal de video como los nombres configurados por cámara.
    /// </summary>
    public async Task<(Dictionary<int, bool> disabled, Dictionary<int, string> names)> GetVideoChannelInfoAsync(
        HttpClient client, bool includeDisabled, CancellationToken cancellationToken = default)
    {
        var disabled = new Dictionary<int, bool>();
        var names = new Dictionary<int, string>();

        const string primaryEndpoint = "ISAPI/System/Video/inputs/channels";
        var (ok, xml) = await TryFetchXmlAsync(client, primaryEndpoint, cancellationToken);
        if (ok)
        {
            if (includeDisabled)
                disabled = _xmlParser.ParseDisabledVideoChannels(xml);

            names = _xmlParser.ParseChannelNames(xml);
        }

        // Solo si el endpoint principal no aportó nombres probamos alternativas (para NVR con IP).
        if (names.Count == 0)
        {
            var nameFallbacks = new[]
            {
                "ISAPI/ContentMgmt/InputProxy/channels",
                "ISAPI/Streaming/channels"
            };

            names = await QueryWithEndpointCacheAsync(
                client, "ChannelNames", nameFallbacks,
                (_, x) => _xmlParser.ParseChannelNames(x),
                n => n.Count > 0,
                new Dictionary<int, string>(),
                cancellationToken);
        }

        return (disabled, names);
    }

    /// <inheritdoc />
    public async Task<(DateTime? firstClip, string searchMethod)> FindEarliestRecordingAsync(HttpClient client, int trackId, CancellationToken cancellationToken = default, Action<string>? progressCallback = null)
    {
        _logger.LogDebug("Iniciando búsqueda de grabación más antigua para track {trackId} usando estrategias", trackId);

        // Orden óptimo: 1) Rango amplio (con anti-clamping), 2) Búsqueda binaria (~9 req), 3) Mensual (fallback).
        var orderedStrategies = _searchStrategies
            .OrderBy(s => s is WideRangeSearchStrategy ? 0 : s is BinarySearchStrategy ? 1 : 2)
            .ToList();

        DateTime? candidateDate = null;
        string winningMethod = SearchMethods.NoResults;
        bool sawCorruptedOrphan = false;
        string corruptedMethod = SearchMethods.NoResults;

        foreach (var strategy in orderedStrategies)
        {
            var (success, date) = await strategy.SearchAsync(client, trackId, _appSettings.MonthsBack, cancellationToken, progressCallback);

            if (success && date.HasValue)
            {
                if (date.Value == DateTime.MinValue)
                {
                    sawCorruptedOrphan = true;
                    corruptedMethod = strategy.Name;
                    break;
                }

                candidateDate = date.Value;
                winningMethod = strategy.Name;
                break;
            }
        }

        // Verificar el último clip real y validar que candidateDate no sea un clip antiguo bloqueado/aislado
        // separado del ciclo continuo de grabación por >= 14 días vacíos (o rescatar si hubo clip 1970/2000 o clamping).
        var latestClip = await _searchService.FindLatestRecordingAsync(client, trackId, cancellationToken);
        if (latestClip.HasValue && latestClip.Value != DateTime.MinValue)
        {
            var (cycleStart, skippedOrphan) = await _searchService.FindActiveCycleStartAsync(
                client,
                trackId,
                latestClip.Value,
                candidateDate,
                _appSettings.MonthsBack,
                minOrphanGapDays: 14,
                cancellationToken,
                progressCallback);

            if (cycleStart.HasValue && cycleStart.Value != DateTime.MinValue)
            {
                string finalMethod = (skippedOrphan || sawCorruptedOrphan)
                    ? SearchMethods.ActiveCycleOrphanSkipped
                    : (candidateDate.HasValue ? winningMethod : SearchMethods.ActiveCycleBisection);

                _logger.LogInformation("Inicio de ciclo activo para track {TrackId}: {Date} (método: {Method})",
                    trackId, cycleStart.Value, finalMethod);
                return (cycleStart.Value, finalMethod);
            }
        }

        if (sawCorruptedOrphan)
        {
            return (DateTime.MinValue, corruptedMethod);
        }

        if (candidateDate.HasValue)
        {
            _logger.LogInformation("Estrategia '{Strategy}' exitosa para track {TrackId}: {Date}",
                winningMethod, trackId, candidateDate.Value);
            return (candidateDate.Value, winningMethod);
        }

        _logger.LogWarning("No se encontraron grabaciones para track {trackId} después de probar todas las estrategias", trackId);
        return (null, SearchMethods.NoResults);
    }

    /// <inheritdoc />
    public async Task<(bool success, DateTime? firstClip)> ExecuteSearchAsync(HttpClient client, int trackId, DateTime startUtc, DateTime endUtc, bool includeMetadata, bool useAlternativeTrackFormat, CancellationToken cancellationToken = default)
    {
        return await _searchService.ExecuteSearchAsync(client, trackId, startUtc, endUtc, includeMetadata, useAlternativeTrackFormat, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<List<NvrUser>> GetUsersAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestWithRetryAsync(
                () => client.GetAsync("ISAPI/Security/users", cancellationToken), cancellationToken);

            if (response?.IsSuccessStatusCode != true)
            {
                _logger.LogWarning("Fallo al obtener lista de usuarios de {baseUri}", client.BaseAddress);
                return new List<NvrUser>();
            }

            var xmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
            var users = _xmlParser.ParseUsers(xmlContent);

            // Consultar permisos y asignación granular de canales desde ISAPI/Security/userPermission
            try
            {
                using var permResponse = await SendRequestWithRetryAsync(
                    () => client.GetAsync("ISAPI/Security/userPermission", cancellationToken), cancellationToken);

                if (permResponse?.IsSuccessStatusCode == true)
                {
                    var permXml = await permResponse.Content.ReadAsStringAsync(cancellationToken);
                    var permMap = _xmlParser.ParseUserPermissions(permXml);

                    foreach (var u in users)
                    {
                        if (string.Equals(u.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase))
                        {
                            u.AllowedChannels = "*";
                            u.AllowLive = true;
                            u.AllowPlayback = true;
                            u.AllowLogSearch = true;
                        }
                        else if (permMap.TryGetValue(u.Id, out var p))
                        {
                            u.AllowedChannels = p.AllowedChannels;
                            u.AllowLive = p.AllowLive;
                            u.AllowPlayback = p.AllowPlayback;
                            u.AllowLogSearch = p.AllowLogSearch;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug("No se pudo consultar userPermission en {baseUri}: {reason}", client.BaseAddress, ex.Message);
            }

            return users;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedConnectionFailure(ex))
        {
            _logger.LogWarning("No se pudo obtener usuarios de {baseUri}: {reason}", client.BaseAddress, GetRootMessage(ex));
            return new List<NvrUser>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error obteniendo usuarios de {baseUri}", client.BaseAddress);
            return new List<NvrUser>();
        }
    }

    /// <inheritdoc />
    public async Task<NvrUser?> GetUserByIdAsync(HttpClient client, string userId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestWithRetryAsync(
                () => client.GetAsync($"ISAPI/Security/users/{userId}", cancellationToken), cancellationToken);

            if (response?.IsSuccessStatusCode != true)
            {
                return null;
            }

            var xmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
            var user = _xmlParser.ParseSingleUser(xmlContent);
            if (user == null) return null;

            if (string.Equals(user.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase))
            {
                user.AllowedChannels = "*";
                user.AllowLive = true;
                user.AllowPlayback = true;
                user.AllowLogSearch = true;
            }
            else
            {
                try
                {
                    using var permResponse = await SendRequestWithRetryAsync(
                        () => client.GetAsync("ISAPI/Security/userPermission", cancellationToken), cancellationToken);

                    if (permResponse?.IsSuccessStatusCode == true)
                    {
                        var permXml = await permResponse.Content.ReadAsStringAsync(cancellationToken);
                        var permMap = _xmlParser.ParseUserPermissions(permXml);
                        if (permMap.TryGetValue(userId, out var p))
                        {
                            user.AllowedChannels = p.AllowedChannels;
                            user.AllowLive = p.AllowLive;
                            user.AllowPlayback = p.AllowPlayback;
                            user.AllowLogSearch = p.AllowLogSearch;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("No se pudo consultar userPermission para usuario {id}: {msg}", userId, ex.Message);
                }
            }

            return user;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("No se pudo obtener detalle del usuario {id} en {baseUri}: {reason}", userId, client.BaseAddress, ex.Message);
            return null;
        }
    }

    /// <inheritdoc />
    public Task<(bool success, string message)> CreateUserAsync(HttpClient client, CreateNvrUserRequest request, CancellationToken cancellationToken = default)
        => CreateUserAsync(client, request, null, cancellationToken);

    /// <inheritdoc />
    public async Task<(bool success, string message)> CreateUserAsync(HttpClient client, CreateNvrUserRequest request, string? adminPassword, CancellationToken cancellationToken = default)
    {
        try
        {
            var (isValidCreds, validationError) = HikvisionXmlParser.ValidateUserCredentialsForDevice(request.UserName, request.Password);
            if (!isValidCreds)
            {
                return (false, validationError);
            }

            var cleanUserName = request.UserName.Trim();

            // 1. Obtener usuarios existentes validando que el grabador realmente respondió y detectando su namespace (ver10 vs ver20)
            var (fetchedOk, existingUsers, deviceNamespace) = await TryGetUsersFromDeviceAsync(client, cancellationToken);
            if (!fetchedOk)
            {
                return (false, "No se pudo consultar la lista actual de usuarios del grabador. Verifique la conexión y las credenciales.");
            }

            if (existingUsers.Any(u => u.UserName.Equals(cleanUserName, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, $"El usuario '{cleanUserName}' ya existe en el grabador.");
            }

            int nextId = 2;
            var usedIds = existingUsers
                .Where(u => !string.IsNullOrWhiteSpace(u.UserName))
                .Select(u => int.TryParse(u.Id, out int parsed) ? parsed : 0)
                .Where(id => id > 0)
                .ToHashSet();

            while (usedIds.Contains(nextId))
            {
                nextId++;
            }

            if (nextId > 32)
            {
                return (false, "El grabador ha alcanzado el límite máximo de 32 cuentas de usuario.");
            }

            // 2. Construir estrategias de creación en cascada para cubrir todos los modelos y firmwares (V3.x, V4.x, DVRs TurboHD, AcuSense, I/K-Series)
            var attempts = new List<(string Description, Func<Task<HttpResponseMessage>> Send)>();

            // Intentar leer plantilla nativa de la ranura destino (clave en DVRs DS-72xx/DS-73xx con 16/32 slots pre-asignados)
            string? slotTemplateXml = null;
            try
            {
                using var slotResp = await SendRequestWithRetryAsync(
                    () => client.GetAsync($"ISAPI/Security/users/{nextId}", cancellationToken), cancellationToken);
                if (slotResp?.IsSuccessStatusCode == true)
                {
                    var slotBody = await slotResp.Content.ReadAsStringAsync(cancellationToken);
                    if (slotBody.Contains("<User", StringComparison.OrdinalIgnoreCase) &&
                        !slotBody.Contains("<ResponseStatus", StringComparison.OrdinalIgnoreCase))
                    {
                        slotTemplateXml = slotBody;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Sondeo opcional de plantilla users/{Id} omitido: {Msg}", nextId, ex.Message);
            }

            var primaryXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword, xmlNamespace: deviceNamespace);
            attempts.Add(($"PUT ISAPI/Security/users/{nextId} (estándar)", () =>
                client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(primaryXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

            // Si el rol solicitado es "User", en ISAPI ver20 de Hikvision suele denominarse "Viewer"
            if (string.Equals(request.UserLevel, "User", StringComparison.OrdinalIgnoreCase))
            {
                var viewerXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword, overrideUserLevel: "Viewer", xmlNamespace: deviceNamespace);
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (rol Viewer)", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(viewerXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
            }

            // Variantes con userLevel en minúsculas estrictas ("operator" / "viewer") exigidas por DVRs TurboHD V3.4-V4.30
            string lowercaseRole = HikvisionXmlParser.MapDeviceUserLevel(request.UserLevel, lowercase: true);
            var lowerXmlWithPass = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword, overrideUserLevel: lowercaseRole, includeBondAddresses: true, xmlNamespace: deviceNamespace);
            attempts.Add(($"PUT ISAPI/Security/users/{nextId} (DVR rol '{lowercaseRole}')", () =>
                client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(lowerXmlWithPass, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

            var lowerXmlNoLoginPass = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword: null, overrideUserLevel: lowercaseRole, includeBondAddresses: true, xmlNamespace: deviceNamespace);
            attempts.Add(($"PUT ISAPI/Security/users/{nextId} (DVR rol '{lowercaseRole}' sin loginPassword)", () =>
                client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(lowerXmlNoLoginPass, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

            // Variantes clonando el nodo <User> nativo del propio grabador si la ranura respondió en GET users/{nextId}
            if (!string.IsNullOrWhiteSpace(slotTemplateXml))
            {
                var clonedLower = _xmlParser.BuildClonedUserFromTemplateXml(slotTemplateXml, request, nextId, adminPassword, lowercaseUserLevel: true);
                if (!string.IsNullOrWhiteSpace(clonedLower))
                {
                    attempts.Add(($"PUT ISAPI/Security/users/{nextId} (plantilla nativa DVR minúsculas)", () =>
                        client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(clonedLower, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
                }

                var clonedNoAdminTag = _xmlParser.BuildClonedUserFromTemplateXml(slotTemplateXml, request, nextId, adminPassword: null, lowercaseUserLevel: true);
                if (!string.IsNullOrWhiteSpace(clonedNoAdminTag))
                {
                    attempts.Add(($"PUT ISAPI/Security/users/{nextId} (plantilla nativa DVR sin loginPassword)", () =>
                        client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(clonedNoAdminTag, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
                }
            }

            // Variante con ?loginPassword= en URL y sin tag <loginPassword> interno
            if (!string.IsNullOrWhiteSpace(adminPassword))
            {
                var noTagXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword: null, xmlNamespace: deviceNamespace);
                var queryUrl = $"ISAPI/Security/users/{nextId}?loginPassword={Uri.EscapeDataString(adminPassword)}";
                var redactedDesc = $"PUT ISAPI/Security/users/{nextId}?loginPassword=[REDACTED]";
                attempts.Add((redactedDesc, () =>
                    client.PutAsync(queryUrl, new StringContent(noTagXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

                var queryLowerUrl = $"ISAPI/Security/users/{nextId}?loginPassword={Uri.EscapeDataString(adminPassword)}";
                attempts.Add(($"{redactedDesc} (minúsculas)", () =>
                    client.PutAsync(queryLowerUrl, new StringContent(lowerXmlNoLoginPass, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

                // Variante con listas bondIpAddressList y bondMacAddressList explícitas
                var bondXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword, includeBondAddresses: true, xmlNamespace: deviceNamespace);
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (con bondAddresses)", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(bondXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

                // Fallback sin loginPassword para grabadores de firmware heredado (V3.3 / V3.4 / V3.5)
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (heredado sin loginPassword)", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(noTagXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
            }
            else
            {
                var bondXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword: null, includeBondAddresses: true, xmlNamespace: deviceNamespace);
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (con bondAddresses)", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(bondXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
            }

            // Fallback explícito ver10 (PascalCase y minúsculas) para DVRs antiguos (DS-7316HQHI-SH V3.3.2 / F2-N V3.4.x)
            if (!string.Equals(deviceNamespace, "http://www.hikvision.com/ver10/XMLSchema", StringComparison.OrdinalIgnoreCase))
            {
                var ver10LowerXml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword: null, overrideUserLevel: lowercaseRole, includeBondAddresses: true, xmlNamespace: "http://www.hikvision.com/ver10/XMLSchema");
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (compatibilidad ver10 '{lowercaseRole}')", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(ver10LowerXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

                var ver10Xml = _xmlParser.BuildStandardUserXml(request, nextId, adminPassword: null, includeBondAddresses: true, xmlNamespace: "http://www.hikvision.com/ver10/XMLSchema");
                attempts.Add(($"PUT ISAPI/Security/users/{nextId} (compatibilidad ver10)", () =>
                    client.PutAsync($"ISAPI/Security/users/{nextId}", new StringContent(ver10Xml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));
            }

            // Fallback POST /ISAPI/Security/users (estándar y legado v2.0)
            attempts.Add(("POST ISAPI/Security/users (estándar)", () =>
                client.PostAsync("ISAPI/Security/users", new StringContent(primaryXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

            var legacyXml = _xmlParser.BuildCreateUserXml(request, nextId);
            attempts.Add(("POST ISAPI/Security/users (legado v2.0)", () =>
                client.PostAsync("ISAPI/Security/users", new StringContent(legacyXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)));

            bool created = false;
            string lastErrorDetail = "No se recibió respuesta del grabador.";

            foreach (var attempt in attempts)
            {
                using var response = await SendRequestWithRetryAsync(attempt.Send, cancellationToken);
                if (response == null) continue;

                var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

                // Corte inmediato ante 401 o bloqueo para nunca disparar "Illegal Login Lock" en el NVR
                if (response.StatusCode == HttpStatusCode.Unauthorized ||
                    responseContent.Contains("userLocked", StringComparison.OrdinalIgnoreCase) ||
                    responseContent.Contains("deviceLocked", StringComparison.OrdinalIgnoreCase) ||
                    responseContent.Contains("illegalLogin", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("Abortando cascada en {baseUri} por rechazo de credenciales (401/Lock) para evitar bloqueo de IP.", client.BaseAddress);
                    return (false, "El grabador rechazó las credenciales del administrador (401 / bloqueo). Se detuvieron los reintentos para proteger la IP contra bloqueo en el NVR.");
                }

                if (HikvisionXmlParser.IsIsapiResponseSuccess(response, responseContent))
                {
                    created = true;
                    _logger.LogInformation("Usuario '{userName}' creado en {baseUri} con ID {id} vía {method}",
                        cleanUserName, client.BaseAddress, nextId, attempt.Description);
                    break;
                }

                lastErrorDetail = ExtractResponseError(responseContent, response.StatusCode.ToString());
                _logger.LogDebug("Intento '{method}' rechazado en {baseUri}: {detail}", attempt.Description, client.BaseAddress, lastErrorDetail);

                // Si el grabador rechaza por contraseña insegura/débil, no tiene sentido seguir probando formatos XML
                if (responseContent.Contains("riskPassword", StringComparison.OrdinalIgnoreCase) ||
                    responseContent.Contains("weakPassword", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "El grabador rechazó la contraseña por considerarla débil o de riesgo. Use al menos 8 caracteres combinando mayúsculas, minúsculas, números y símbolos.");
                }
            }

            if (!created)
            {
                _logger.LogWarning("Fallo definitivo al crear usuario '{userName}' en {baseUri}. Último error: {err}",
                    cleanUserName, client.BaseAddress, lastErrorDetail);
                return (false, $"Fallo del grabador al crear usuario: {lastErrorDetail}");
            }

            // 3. Configurar permisos granulares y cámaras en /ISAPI/Security/userPermission (para cuentas no Administradoras)
            bool permissionsApplied = true;
            if (!string.Equals(request.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase))
            {
                permissionsApplied = await ApplyUserPermissionsAsync(client, nextId, request, adminPassword, cancellationToken);
            }

            // 4. Verificación Post-Creación (Read-After-Write)
            var (verifyOk, updatedUsers, _) = await TryGetUsersFromDeviceAsync(client, cancellationToken);
            if (verifyOk && updatedUsers.Count > 0 &&
                !updatedUsers.Any(u => u.UserName.Equals(cleanUserName, StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogWarning("Verificación post-creación fallida: '{userName}' no aparece en la lista de usuarios de {baseUri}",
                    cleanUserName, client.BaseAddress);
                return (false, $"El grabador respondió OK pero la cuenta '{cleanUserName}' no quedó persistida en el equipo.");
            }

            var permNote = permissionsApplied ? string.Empty : " (Nota: el firmware del grabador aplicó permisos por defecto del rol)";
            return (true, $"Usuario '{cleanUserName}' creado exitosamente con ID {nextId}.{permNote}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al crear usuario '{userName}' en {baseUri}", request.UserName, client.BaseAddress);
            return (false, $"Error de conexión: {GetRootMessage(ex)}");
        }
    }

    private async Task<bool> ApplyUserPermissionsAsync(
        HttpClient client,
        int userId,
        CreateNvrUserRequest request,
        string? adminPassword,
        CancellationToken cancellationToken)
    {
        try
        {
            string? currentPermXml = null;

            // Intentar obtener primero el nodo individual o la lista completa de permisos como plantilla nativa
            using (var singleResp = await SendRequestWithRetryAsync(
                () => client.GetAsync($"ISAPI/Security/userPermission/{userId}", cancellationToken), cancellationToken))
            {
                if (singleResp?.IsSuccessStatusCode == true)
                {
                    var body = await singleResp.Content.ReadAsStringAsync(cancellationToken);
                    if (body.Contains("UserPermission", StringComparison.OrdinalIgnoreCase) &&
                        !body.Contains("ResponseStatus", StringComparison.OrdinalIgnoreCase))
                    {
                        currentPermXml = body;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(currentPermXml))
            {
                using var listResp = await SendRequestWithRetryAsync(
                    () => client.GetAsync("ISAPI/Security/userPermission", cancellationToken), cancellationToken);

                if (listResp?.IsSuccessStatusCode == true)
                {
                    var body = await listResp.Content.ReadAsStringAsync(cancellationToken);
                    if (body.Contains("UserPermission", StringComparison.OrdinalIgnoreCase))
                    {
                        currentPermXml = body;
                    }
                }
            }

            var (singleXml, singleEntryListXml, compactXml) = _xmlParser.BuildUserPermissionPayloads(currentPermXml, userId, request);

            var permAttempts = new List<Func<Task<HttpResponseMessage>>>
            {
                () => client.PutAsync($"ISAPI/Security/userPermission/{userId}", new StringContent(singleXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                () => client.PutAsync("ISAPI/Security/userPermission", new StringContent(singleEntryListXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                () => client.PutAsync("ISAPI/Security/userPermission", new StringContent(singleXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                () => client.PutAsync($"ISAPI/Security/userPermission/{userId}", new StringContent(compactXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken)
            };

            if (!string.IsNullOrWhiteSpace(adminPassword))
            {
                var esc = Uri.EscapeDataString(adminPassword);
                permAttempts.Add(() => client.PutAsync($"ISAPI/Security/userPermission/{userId}?loginPassword={esc}", new StringContent(singleXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken));
                permAttempts.Add(() => client.PutAsync($"ISAPI/Security/userPermission?loginPassword={esc}", new StringContent(singleEntryListXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken));
            }

            foreach (var sendPerm in permAttempts)
            {
                using var resp = await SendRequestWithRetryAsync(sendPerm, cancellationToken);
                if (resp == null) continue;

                var body = await resp.Content.ReadAsStringAsync(cancellationToken);
                if (HikvisionXmlParser.IsIsapiResponseSuccess(resp, body))
                {
                    _logger.LogInformation("Permisos de cámara aplicados exitosamente para usuario ID {id} en {baseUri}", userId, client.BaseAddress);
                    return true;
                }
            }

            _logger.LogWarning("No se pudieron aplicar permisos personalizados de cámara para usuario ID {id} en {baseUri}", userId, client.BaseAddress);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Advertencia al aplicar permisos para usuario ID {id} en {baseUri}", userId, client.BaseAddress);
            return false;
        }
    }

    private async Task<(bool fetchedOk, List<NvrUser> users, string xmlNamespace)> TryGetUsersFromDeviceAsync(HttpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendRequestWithRetryAsync(
                () => client.GetAsync("ISAPI/Security/users", cancellationToken), cancellationToken);

            if (response?.IsSuccessStatusCode != true)
            {
                return (false, new List<NvrUser>(), HikvisionNamespace.NamespaceName);
            }

            var xmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(xmlContent) ||
                xmlContent.Contains("<ResponseStatus", StringComparison.OrdinalIgnoreCase))
            {
                return (false, new List<NvrUser>(), HikvisionNamespace.NamespaceName);
            }

            var detectedNs = HikvisionXmlParser.ExtractXmlNamespace(xmlContent);
            return (true, _xmlParser.ParseUsers(xmlContent), detectedNs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("No se pudo consultar ISAPI/Security/users en {baseUri}: {reason}", client.BaseAddress, GetRootMessage(ex));
            return (false, new List<NvrUser>(), HikvisionNamespace.NamespaceName);
        }
    }

    /// <inheritdoc />
    public Task<(bool success, string message)> DeleteUserAsync(HttpClient client, int userId, CancellationToken cancellationToken = default)
        => DeleteUserAsync(client, userId, null, cancellationToken);

    /// <inheritdoc />
    public async Task<(bool success, string message)> DeleteUserAsync(HttpClient client, int userId, string? adminPassword, CancellationToken cancellationToken = default)
    {
        try
        {
            // Protección crítica de software: ID 1 suele ser la cuenta principal de administrador
            if (userId <= 1)
            {
                return (false, "Operación denegada: La cuenta principal del grabador está protegida contra borrado.");
            }

            HttpResponseMessage? response = null;
            string responseContent = string.Empty;
            bool deleted = false;

            // 1. En NVRs modernos (firmware V4.7x / V4.8x / AcuSense ver20), el NVR exige confirmar
            // la eliminación mediante el parámetro de consulta ?loginPassword= (de lo contrario retorna 400 badXmlContent).
            if (!string.IsNullOrWhiteSpace(adminPassword))
            {
                var queryUrl = $"ISAPI/Security/users/{userId}?loginPassword={Uri.EscapeDataString(adminPassword)}";
                response = await SendRequestWithRetryAsync(
                    () => client.DeleteAsync(queryUrl, cancellationToken),
                    cancellationToken);

                if (response != null)
                {
                    responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

                    if (response.StatusCode == HttpStatusCode.Unauthorized ||
                        responseContent.Contains("userLocked", StringComparison.OrdinalIgnoreCase) ||
                        responseContent.Contains("deviceLocked", StringComparison.OrdinalIgnoreCase) ||
                        responseContent.Contains("illegalLogin", StringComparison.OrdinalIgnoreCase))
                    {
                        response.Dispose();
                        return (false, "El grabador rechazó las credenciales del administrador (401 / bloqueo). Se detuvieron los reintentos para proteger la IP contra bloqueo en el NVR.");
                    }

                    if (HikvisionXmlParser.IsIsapiResponseSuccess(response, responseContent))
                    {
                        deleted = true;
                        _logger.LogInformation("Usuario con ID {id} eliminado exitosamente de {baseUri} (con loginPassword)", userId, client.BaseAddress);
                    }
                }
            }

            // 2. Fallback o intento estándar sin parámetro de consulta (para firmwares heredados)
            if (!deleted)
            {
                response?.Dispose();
                response = await SendRequestWithRetryAsync(
                    () => client.DeleteAsync($"ISAPI/Security/users/{userId}", cancellationToken),
                    cancellationToken);

                if (response == null)
                {
                    return (false, "No se recibió respuesta del grabador.");
                }

                responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
                if (HikvisionXmlParser.IsIsapiResponseSuccess(response, responseContent))
                {
                    deleted = true;
                    _logger.LogInformation("Usuario con ID {id} eliminado exitosamente de {baseUri}", userId, client.BaseAddress);
                }
            }

            if (!deleted)
            {
                _logger.LogWarning("Fallo al eliminar usuario con ID {id} en {baseUri}. Respuesta: {resp}", userId, client.BaseAddress, responseContent);
                var errorDetail = ExtractResponseError(responseContent, response?.StatusCode.ToString() ?? "Error");
                return (false, $"El grabador rechazó la eliminación: {errorDetail}");
            }

            response?.Dispose();

            // 3. Verificación Post-Eliminación (Read-After-Delete)
            var (verifyOk, remainingUsers, _) = await TryGetUsersFromDeviceAsync(client, cancellationToken);
            if (verifyOk && remainingUsers.Any(u => u.Id == userId.ToString() && !string.IsNullOrWhiteSpace(u.UserName)))
            {
                _logger.LogWarning("Verificación post-eliminación fallida: el usuario ID {id} aún figura activo en {baseUri}", userId, client.BaseAddress);
                return (false, $"El grabador reportó éxito pero la cuenta (ID {userId}) aún permanece en el dispositivo.");
            }

            return (true, $"Usuario con ID {userId} eliminado exitosamente.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error eliminando usuario con ID {id} en {baseUri}", userId, client.BaseAddress);
            return (false, $"Error de conexión: {GetRootMessage(ex)}");
        }
    }

    /// <inheritdoc />
    public Task<(bool success, string message)> DeleteUserByNameAsync(HttpClient client, string userName, CancellationToken cancellationToken = default)
        => DeleteUserByNameAsync(client, userName, null, cancellationToken);

    /// <inheritdoc />
    public async Task<(bool success, string message)> DeleteUserByNameAsync(HttpClient client, string userName, string? adminPassword, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.Equals(userName, "admin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(userName, "administrator", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Operación denegada: La cuenta 'admin' está protegida por seguridad y no puede ser eliminada.");
            }

            var (fetchedOk, existingUsers, _) = await TryGetUsersFromDeviceAsync(client, cancellationToken);
            if (!fetchedOk)
            {
                return (false, "No se pudo obtener la lista de usuarios del grabador para verificar la eliminación. Verifique la conectividad.");
            }

            var targetUser = existingUsers.FirstOrDefault(u => u.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));

            if (targetUser == null)
            {
                _logger.LogInformation("El usuario '{userName}' ya no existe en el grabador {baseUri}. Se procede a retirar localmente.", userName, client.BaseAddress);
                return (true, $"El usuario '{userName}' ya no existe en el grabador.");
            }

            if (!int.TryParse(targetUser.Id, out int userId))
            {
                return (false, $"No se pudo determinar el ID numérico para el usuario '{userName}'.");
            }

            return await DeleteUserAsync(client, userId, adminPassword, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al resolver y eliminar usuario '{userName}' en {baseUri}", userName, client.BaseAddress);
            return (false, $"Error: {GetRootMessage(ex)}");
        }
    }

    private static string ExtractResponseError(string responseContent, string defaultStatus)
    {
        if (string.IsNullOrWhiteSpace(responseContent)) return defaultStatus;

        try
        {
            var doc = XDocument.Parse(responseContent);
            var root = doc.Root;
            if (root != null)
            {
                var statusString = root.Elements().FirstOrDefault(e => e.Name.LocalName == "statusString")?.Value;
                var subStatusCode = root.Elements().FirstOrDefault(e => e.Name.LocalName == "subStatusCode")?.Value;

                if (!string.IsNullOrWhiteSpace(statusString) && !string.IsNullOrWhiteSpace(subStatusCode))
                {
                    return $"{statusString} ({subStatusCode})";
                }
                if (!string.IsNullOrWhiteSpace(statusString))
                {
                    return statusString;
                }
            }
        }
        catch
        {
            // Ignorar y devolver el status HTTP por defecto si no es XML
        }

        return defaultStatus;
    }

    /// <inheritdoc />
    public async Task<List<SecurityLogEventDto>> GetSecurityLogsAsync(HttpClient client, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default)
    {
        var allLogs = new List<SecurityLogEventDto>();
        try
        {
            bool unauthorizedAborted = false;
            var hostDialectKey = client.BaseAddress?.Authority ?? string.Empty;
            _logDialectCache.TryGetValue(hostDialectKey, out var cachedDialect);
            string? activeLogNamespace = cachedDialect.LogNamespace;
            string? activeMetaDomain = cachedDialect.MetaDomain;

            // Alinear la ventana solicitada con el reloj interno real del grabador (/ISAPI/System/time)
            // para no perder logins recientes cuando un DVR tiene el reloj desfasado respecto al servidor.
            TimeSpan deviceClockShift = TimeSpan.Zero;
            try
            {
                var deviceWallUtc = await GetDeviceTimeAsync(client, cancellationToken);
                if (deviceWallUtc.HasValue)
                {
                    var localWallAsUtc = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Utc);
                    var diff = deviceWallUtc.Value - localWallAsUtc;
                    if (Math.Abs(diff.TotalMinutes) >= 2.0 && Math.Abs(diff.TotalDays) <= 3650)
                    {
                        deviceClockShift = diff;
                    }
                }
            }
            catch
            {
                // Si el equipo no expone /ISAPI/System/time, usar hora local del servidor
            }

            // Hikvision ISAPI logSearch interpreta startTime/endTime en la hora local del grabador
            var startLocal = (startUtc.Kind == DateTimeKind.Utc ? startUtc.ToLocalTime() : startUtc) + deviceClockShift;
            var endLocal = (endUtc.Kind == DateTimeKind.Utc ? endUtc.ToLocalTime() : endUtc) + deviceClockShift;
            var effectiveEnd = endLocal.AddMinutes(10);

            static string ApplyMetaDomain(string rawMetaId, string? domain)
            {
                if (string.IsNullOrWhiteSpace(domain) || !string.Equals(domain, "log.std-cgi.com", StringComparison.OrdinalIgnoreCase))
                    return rawMetaId;

                if (string.Equals(rawMetaId, "log.hikvision.com/operation", StringComparison.OrdinalIgnoreCase))
                    return "log.std-cgi.com/Operation";

                if (rawMetaId.StartsWith("log.hikvision.com/", StringComparison.OrdinalIgnoreCase))
                    return "log.std-cgi.com/" + rawMetaId.Substring("log.hikvision.com/".Length);

                if (string.Equals(rawMetaId, "log.hikvision.com", StringComparison.OrdinalIgnoreCase))
                    return "log.std-cgi.com";

                return rawMetaId;
            }

            async Task QueryLogsWindowAsync(string metaId, DateTime winStart, DateTime winEnd, int maxPages = 1, int pageSize = 100)
            {
                if (unauthorizedAborted || winEnd <= winStart) return;

                try
                {
                    int position = 0;
                    string searchId = Guid.NewGuid().ToString("D");
                    string effectiveMetaId = ApplyMetaDomain(metaId, activeMetaDomain);

                    for (int page = 0; page < maxPages; page++)
                    {
                        var reqXml = _xmlParser.BuildLogSearchXml(winStart, winEnd, effectiveMetaId, pageSize, position, searchId, activeLogNamespace);
                        using var response = await SendRequestWithRetryAsync(
                            () => client.PostAsync("ISAPI/ContentMgmt/logSearch", new StringContent(reqXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                            cancellationToken);

                        if (response?.StatusCode == HttpStatusCode.Unauthorized)
                        {
                            unauthorizedAborted = true;
                            return;
                        }

                        string? xmlContent = null;
                        if (response?.IsSuccessStatusCode == true)
                        {
                            xmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
                            if (xmlContent.Contains("<ResponseStatus", StringComparison.OrdinalIgnoreCase) &&
                                !HikvisionXmlParser.IsIsapiResponseSuccess(response, xmlContent))
                            {
                                xmlContent = null; // El DVR devolvió HTTP 200 con badXmlFormat / Invalid Operation
                            }
                        }

                        // Fallback 1: Dominio PSIA/STD-CGI (log.std-cgi.com/Operation/...) para DVRs TurboHD V3.3.x (ej. DS-7316HQHI-SH V3.3.2)
                        if (xmlContent == null && activeMetaDomain == null)
                        {
                            var stdCgiMeta = ApplyMetaDomain(metaId, "log.std-cgi.com");
                            if (!string.Equals(stdCgiMeta, effectiveMetaId, StringComparison.Ordinal))
                            {
                                var stdXml = _xmlParser.BuildLogSearchXml(winStart, winEnd, stdCgiMeta, pageSize, position, searchId, activeLogNamespace);
                                using var stdResp = await SendRequestWithRetryAsync(
                                    () => client.PostAsync("ISAPI/ContentMgmt/logSearch", new StringContent(stdXml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                                    cancellationToken);

                                if (stdResp?.StatusCode == HttpStatusCode.Unauthorized)
                                {
                                    unauthorizedAborted = true;
                                    return;
                                }

                                if (stdResp?.IsSuccessStatusCode == true)
                                {
                                    var stdBody = await stdResp.Content.ReadAsStringAsync(cancellationToken);
                                    if (!stdBody.Contains("<ResponseStatus", StringComparison.OrdinalIgnoreCase))
                                    {
                                        activeMetaDomain = "log.std-cgi.com";
                                        effectiveMetaId = stdCgiMeta;
                                        xmlContent = stdBody;
                                    }
                                }
                            }
                        }

                        // Fallback 2: Namespace ver10 + metaId heredado ("Operation" / "All") para otros firmwares legacy
                        if (xmlContent == null && activeLogNamespace == null)
                        {
                            const string ver10Ns = "http://www.hikvision.com/ver10/XMLSchema";
                            string legacyMeta = effectiveMetaId.Contains("Operation", StringComparison.OrdinalIgnoreCase) ? "Operation" : "All";
                            foreach (var candidateMeta in new[] { effectiveMetaId, "log.std-cgi.com", legacyMeta, "All" })
                            {
                                var ver10Xml = _xmlParser.BuildLogSearchXml(winStart, winEnd, candidateMeta, pageSize, position, searchId, ver10Ns);
                                using var ver10Resp = await SendRequestWithRetryAsync(
                                    () => client.PostAsync("ISAPI/ContentMgmt/logSearch", new StringContent(ver10Xml, System.Text.Encoding.UTF8, "application/xml"), cancellationToken),
                                    cancellationToken);

                                if (ver10Resp?.StatusCode == HttpStatusCode.Unauthorized)
                                {
                                    unauthorizedAborted = true;
                                    return;
                                }

                                if (ver10Resp?.IsSuccessStatusCode == true)
                                {
                                    var ver10Body = await ver10Resp.Content.ReadAsStringAsync(cancellationToken);
                                    if (!ver10Body.Contains("<ResponseStatus", StringComparison.OrdinalIgnoreCase))
                                    {
                                        activeLogNamespace = ver10Ns;
                                        if (string.Equals(candidateMeta, "log.std-cgi.com", StringComparison.OrdinalIgnoreCase))
                                            activeMetaDomain = "log.std-cgi.com";
                                        effectiveMetaId = candidateMeta;
                                        xmlContent = ver10Body;
                                        break;
                                    }
                                }
                            }
                        }

                        if (string.IsNullOrWhiteSpace(xmlContent))
                        {
                            break;
                        }

                        if (!string.IsNullOrEmpty(hostDialectKey) && (activeMetaDomain != null || activeLogNamespace != null))
                        {
                            _logDialectCache[hostDialectKey] = (activeMetaDomain, activeLogNamespace);
                        }

                        var parsed = _xmlParser.ParseSecurityLogs(xmlContent);
                        if (parsed.Count == 0)
                        {
                            break;
                        }

                        if (deviceClockShift != TimeSpan.Zero)
                        {
                            foreach (var evt in parsed)
                            {
                                evt.Timestamp = DateTime.SpecifyKind(evt.Timestamp - deviceClockShift, DateTimeKind.Local);
                            }
                        }

                        allLogs.AddRange(parsed);
                        position += parsed.Count;

                        // Si el NVR indica que aún hay más páginas (<responseStatusStrg>MORE</responseStatusStrg>), continuar con el mismo searchID
                        bool hasMore = xmlContent.Contains(">MORE<", StringComparison.OrdinalIgnoreCase);
                        if (!hasMore)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("Consulta de log {metaId} en {baseUri}: {msg}", metaId, client.BaseAddress, ex.Message);
                }
            }

            // Si la ventana solicitada es corta (<= 25 min, ej. sondeo incremental del AuditWorker), consultar directamente la ventana
            if ((endLocal - startLocal) <= TimeSpan.FromMinutes(25))
            {
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteCfgPara", startLocal, effectiveEnd, maxPages: 1, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/localCfgPara", startLocal, effectiveEnd, maxPages: 1, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", startLocal, effectiveEnd, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/operation", startLocal, effectiveEnd, maxPages: 2, pageSize: 100);
            }
            else
            {
                // Consultar eventos de alta/modificación de usuarios (remotos y locales) con ventana de 365 días
                var cfgStartLocal = startLocal < endLocal.AddDays(-365) ? startLocal : endLocal.AddDays(-365);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteCfgPara", cfgStartLocal, effectiveEnd, maxPages: 3, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/localCfgPara", cfgStartLocal, effectiveEnd, maxPages: 2, pageSize: 100);

                // Consultar eventos operativos de bajo volumen
                await QueryLogsWindowAsync("log.hikvision.com/Operation/localLogin", cfgStartLocal, effectiveEnd, maxPages: 1, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remotePlayByTime", startLocal, effectiveEnd, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remotePlayByFile", startLocal, effectiveEnd, maxPages: 1, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteBackup", startLocal, effectiveEnd, maxPages: 1, pageSize: 100);

                // 2. Hikvision logSearch devuelve resultados en orden ASCENDENTE desde <startTime> (máx. 64 por página).
                // Como las estaciones de monitoreo generan ~5 logins/min con 'admin', consultamos ventanas inversas
                // desde el presente hacia atrás para garantizar que las conexiones recientes siempre estén en la página 1.
                var w15 = endLocal.AddMinutes(-15);
                var w35 = endLocal.AddMinutes(-35);
                var w60 = endLocal.AddMinutes(-60);
                var w180 = endLocal.AddHours(-3);

                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", w15, effectiveEnd, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", w35, w15, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", w60, w35, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", w180, w60, maxPages: 1, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/Operation/remoteLogin", startLocal, w180, maxPages: 1, pageSize: 100);

                // 3. Respaldo con metaId general (log.hikvision.com/operation) en ventanas recientes para firmwares legacy
                await QueryLogsWindowAsync("log.hikvision.com/operation", w15, effectiveEnd, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/operation", w35, w15, maxPages: 2, pageSize: 100);
                await QueryLogsWindowAsync("log.hikvision.com/operation", w60, w35, maxPages: 1, pageSize: 100);
            }

            // Deduplicar por Timestamp, UserName, RemoteIp, MinorType y Details
            return allLogs
                .GroupBy(l => (l.Timestamp.Ticks / TimeSpan.TicksPerSecond, l.UserName, l.RemoteIp, l.MinorType, l.Details))
                .Select(g => g.First())
                .OrderByDescending(l => l.Timestamp)
                .ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("No se pudieron obtener logs de seguridad de {baseUri}: {reason}", client.BaseAddress, GetRootMessage(ex));
            return allLogs;
        }
    }

    /// <inheritdoc />
    public Task<List<NvrSession>> GetActiveSessionsAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        var endpoints = new[]
        {
            "ISAPI/Security/sessionInformation/sessions",
            "ISAPI/Security/sessions",
            "ISAPI/Security/onlineUser"
        };

        return QueryWithEndpointCacheAsync(
            client, "ActiveSessions", endpoints,
            (_, xml) => _xmlParser.ParseSessions(xml),
            (sessions, xml) => sessions.Count > 0 || _xmlParser.IsSessionListResponse(xml),
            new List<NvrSession>(),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<List<HddInfo>> GetStorageStatusAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        // El primero devuelve la lista de discos directa; el segundo es el contenedor
        // general de almacenamiento (fallback).
        var endpoints = new[]
        {
            "ISAPI/ContentMgmt/Storage/hdd",
            "ISAPI/ContentMgmt/Storage"
        };

        var disks = await QueryWithEndpointCacheAsync(
            client, "Storage", endpoints,
            (_, xml) => _xmlParser.ParseHddStatus(xml),
            list => list.Count > 0,
            new List<HddInfo>(),
            cancellationToken);

        // Horas de encendido (Días de uso), serie y modelo casi nunca vienen en la lista
        // básica de discos: hay que pedir el endpoint SMART de cada disco.
        foreach (var disk in disks)
        {
            if (string.IsNullOrWhiteSpace(disk.Id))
                continue;
            if (disk.PowerOnHours.HasValue && !string.IsNullOrWhiteSpace(disk.SerialNumber))
                continue;

            await EnrichDiskFromSmartAsync(client, disk, cancellationToken);
        }

        return disks;
    }

    /// <summary>
    /// Consulta el endpoint SMART de un disco y le completa horas de encendido, serie y modelo.
    /// Prueba las variantes de ruta más comunes según firmware; si responde pero no se
    /// reconoce el dato, registra el XML (recortado) en debug para diagnóstico.
    /// </summary>
    private async Task EnrichDiskFromSmartAsync(HttpClient client, HddInfo disk, CancellationToken cancellationToken)
    {
        var smartEndpoints = new[]
        {
            $"ISAPI/ContentMgmt/Storage/hdd/{disk.Id}/SMARTTest/status",
            $"ISAPI/ContentMgmt/Storage/hdd/{disk.Id}/SMARTTest/config",
            $"ISAPI/ContentMgmt/Storage/hdd/{disk.Id}/smart",
            $"ISAPI/ContentMgmt/Storage/hdd/{disk.Id}/smartInfo"
        };

        foreach (var endpoint in smartEndpoints)
        {
            var (ok, xml) = await TryFetchXmlAsync(client, endpoint, cancellationToken);
            if (!ok)
                continue;

            var (hours, serial, model) = _xmlParser.ParseSmartDiskDetails(xml);
            if (hours.HasValue) disk.PowerOnHours = hours;
            if (!string.IsNullOrWhiteSpace(serial)) disk.SerialNumber = serial;
            if (!string.IsNullOrWhiteSpace(model)) disk.Model = model;

            if (hours.HasValue || !string.IsNullOrWhiteSpace(serial))
            {
                _logger.LogDebug("Disco {HddId}: {Hours}h, serie '{Serial}' (desde {Endpoint})",
                    disk.Id, hours, serial, endpoint);
                return;
            }

            // Respondió, pero no reconocimos el dato: dejamos el XML corto para ajustar el parser.
            _logger.LogDebug("SMART de disco {HddId} sin datos reconocibles. XML: {Xml}",
                disk.Id, xml.Length <= 1500 ? xml : xml[..1500]);
        }
    }

    /// <inheritdoc />
    public async Task<DateTime?> GetDeviceTimeAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        var (ok, xml) = await TryFetchXmlAsync(client, "ISAPI/System/time", cancellationToken);
        if (!ok)
            return null;

        var deviceTime = _xmlParser.ParseDeviceTime(xml);
        if (deviceTime.HasValue)
        {
            _searchService.RegisterDeviceClock(client, deviceTime.Value);
        }
        return deviceTime;
    }

    /// <inheritdoc />
    public async Task<NvrDeviceInfo> GetDeviceInfoAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        var (ok, xml) = await TryFetchXmlAsync(client, "ISAPI/System/deviceInfo", cancellationToken);
        return ok ? _xmlParser.ParseDeviceInfo(xml) : new NvrDeviceInfo();
    }

    /// <inheritdoc />
    public async Task<List<CameraDescriptor>> GetCamerasAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        // 1. Cámaras IP (información rica: IP, modelo, serie) desde InputProxy.
        var (ipOk, ipXml) = await TryFetchXmlAsync(client, "ISAPI/ContentMgmt/InputProxy/channels", cancellationToken);
        var ipCameras = ipOk ? _xmlParser.ParseInputProxyCameras(ipXml) : new List<CameraDescriptor>();

        // Estado en línea de cada canal IP (una sola petición para todos).
        var (statusOk, statusXml) = await TryFetchXmlAsync(client, "ISAPI/ContentMgmt/InputProxy/channels/status", cancellationToken);
        var onlineByChannel = statusOk ? _xmlParser.ParseInputProxyChannelStatus(statusXml) : new Dictionary<int, bool>();

        var probeNow = _searchService.GetReferenceNow(client);
        var ipByChannel = new Dictionary<int, CameraDescriptor>();
        foreach (var cam in ipCameras)
        {
            if (onlineByChannel.TryGetValue(cam.ChannelNumber, out var online))
                cam.IsOnline = online;

            // En puertos PoE integrados sin señal ni metadatos de hardware y con nombre de fábrica,
            // verificar existencia de grabaciones recientes antes de clasificar el canal como puerto vacío.
            bool looksLikeEmptyPoeSlot = !cam.IsOnline &&
                                         string.IsNullOrWhiteSpace(cam.SerialNumber) &&
                                         string.IsNullOrWhiteSpace(cam.Model) &&
                                         HikvisionXmlParser.IsDefaultChannelName(cam.Name, cam.ChannelNumber);

            if (looksLikeEmptyPoeSlot)
            {
                var (hasDiskVideo, _) = await _searchService.HasRecordingsInRangeAsync(
                    client, cam.ChannelNumber * 100 + 1, probeNow.AddDays(-90), probeNow, cancellationToken);
                if (!hasDiskVideo)
                {
                    continue; // Puerto PoE realmente vacío (sin cámara ni grabaciones)
                }
            }

            ipByChannel[cam.ChannelNumber] = cam;
        }

        // 2. Enumeración de canales + nombres + mapa de "NO VIDEO" (sin señal).
        var tracks = await GetMainVideoTracksAsync(client, cancellationToken);
        var (noVideoByChannel, names) = await GetVideoChannelInfoAsync(client, includeDisabled: true, cancellationToken);

        // Unir tracks reportados con todos los canales físicos presentes en VideoInputChannelList
        // (para que un canal analógico caído cuyo <resDesc> desapareció no quede invisible si GetMainVideoTracks usó inputs/channels).
        var candidateChannels = tracks
            .Select(t => t / 100)
            .Concat(noVideoByChannel.Keys)
            .Where(ch => ch > 0)
            .Distinct()
            .OrderBy(ch => ch)
            .ToList();

        var result = new List<CameraDescriptor>();
        var seenChannels = new HashSet<int>();

        foreach (var channelNumber in candidateChannels)
        {
            if (!seenChannels.Add(channelNumber))
                continue;

            if (ipByChannel.TryGetValue(channelNumber, out var ipCam))
            {
                if (string.IsNullOrWhiteSpace(ipCam.Name) && names.TryGetValue(channelNumber, out var ipName))
                    ipCam.Name = ipName;
                result.Add(ipCam);
            }
            else
            {
                // Si el dispositivo tiene cámaras IP y no reporta entradas analógicas (NVR puro), omitir tracks virtuales vacíos.
                if (ipCameras.Count > 0 && noVideoByChannel.Count == 0)
                {
                    continue;
                }

                var noVideo = noVideoByChannel.TryGetValue(channelNumber, out var nv) && nv;
                var hasCustomName = names.TryGetValue(channelNumber, out var customName) &&
                                    !HikvisionXmlParser.IsDefaultChannelName(customName, channelNumber);

                // En canales analógicos sin señal actual ni nombre personalizado, verificar grabaciones en disco
                // para distinguir una cámara desconectada de un puerto BNC sin uso.
                if (noVideo && !hasCustomName)
                {
                    var (hasDiskVideo, _) = await _searchService.HasRecordingsInRangeAsync(
                        client, channelNumber * 100 + 1, probeNow.AddDays(-90), probeNow, cancellationToken);
                    if (!hasDiskVideo)
                    {
                        continue;
                    }
                }

                result.Add(new CameraDescriptor
                {
                    ChannelNumber = channelNumber,
                    CameraType = "Analog",
                    Name = hasCustomName && !string.IsNullOrWhiteSpace(customName)
                        ? customName
                        : (names.TryGetValue(channelNumber, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"Canal {channelNumber}"),
                    IsOnline = !noVideo
                });
            }
        }

        foreach (var ipCam in ipByChannel.Values)
        {
            if (seenChannels.Add(ipCam.ChannelNumber))
                result.Add(ipCam);
        }

        return result.OrderBy(c => c.ChannelNumber).ToList();
    }

    #endregion

    #region Private Helper Methods

    /// <summary>
    /// Ejecuta un diagnóstico secuencial de conectividad y endpoints ISAPI de sesiones sobre una tienda.
    /// </summary>
    public async Task<string> DiagnoseSessionConnectivityAsync(StoreEntity store)
    {
        var report = new System.Text.StringBuilder();
        report.AppendLine($"Diagnóstico para {store.Name} ({store.Ip}):");

        try
        {
            var config = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = CreateAuthenticatedClient(config);
            report.AppendLine("- Cliente HTTP creado.");

            // 1. Conexión básica: si ni siquiera responde, no seguimos.
            report.Append("- Verificando conexión básica (/ISAPI/System/deviceInfo)... ");
            var basic = await ProbeEndpointForReportAsync(client, "ISAPI/System/deviceInfo", report, parseSessions: false);
            if (!basic) return report.ToString();

            // 2-6. Endpoints de sesiones y estado. Se sondean con el mismo helper
            //      para evitar la duplicación de bloques try/catch idénticos.
            await ProbeEndpointForReportAsync(client, "ISAPI/Security/sessionInformation/sessions", report, parseSessions: true);
            await ProbeEndpointForReportAsync(client, "ISAPI/Security/sessions", report, parseSessions: true);
            await ProbeEndpointForReportAsync(client, "ISAPI/Security/loginLinkNum", report, parseSessions: false);
            await ProbeEndpointForReportAsync(client, "ISAPI/System/status", report, parseSessions: false);
            await ProbeEndpointForReportAsync(client, "ISAPI/Security/onlineUser", report, parseSessions: true);
        }
        catch (Exception ex)
        {
            report.AppendLine($"Error General: {GetRootMessage(ex)}");
        }

        return report.ToString();
    }

    /// <summary>
    /// Sondea un endpoint para el reporte de diagnóstico: registra el código de estado y,
    /// opcionalmente, el contenido y el número de sesiones parseadas. Devuelve true si la
    /// respuesta fue exitosa.
    /// </summary>
    private async Task<bool> ProbeEndpointForReportAsync(
        HttpClient client, string endpoint, System.Text.StringBuilder report, bool parseSessions)
    {
        report.Append($"- {endpoint}: ");
        try
        {
            using var response = await client.GetAsync(endpoint);
            report.AppendLine($"{response.StatusCode}");

            if (!response.IsSuccessStatusCode)
                return false;

            var content = await response.Content.ReadAsStringAsync();
            report.AppendLine($"  > Longitud respuesta: {content.Length} chars");
            if (content.Length < 500) report.AppendLine($"  > Contenido: {content}");

            if (parseSessions)
            {
                var count = _xmlParser.ParseSessions(content).Count;
                report.AppendLine($"  > Sesiones parseadas: {count}");
            }

            return true;
        }
        catch (Exception ex)
        {
            report.AppendLine($"Error: {GetRootMessage(ex)}");
            return false;
        }
    }

    /// <summary>
    /// Resultado del sondeo inicial de conectividad, distinguiendo entre autenticado,
    /// alcanzable sin autenticar (401) e inalcanzable.
    /// </summary>
    private enum ConnectivityResult
    {
        Unreachable,
        Unauthorized,
        FallbackNeeded,
        Authenticated
    }

    private async Task<ConnectivityResult> TestBasicConnectivity(HttpClient client, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await client.GetAsync("ISAPI/System/deviceInfo", cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return ConnectivityResult.Authenticated;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return ConnectivityResult.Unauthorized;
            }

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.NotImplemented)
            {
                return ConnectivityResult.FallbackNeeded;
            }

            _logger.LogWarning("Conectividad fallida: {statusCode}", response.StatusCode);
            return ConnectivityResult.Unreachable;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelación real del usuario: propagar.
            throw;
        }
        catch (Exception ex) when (IsExpectedConnectionFailure(ex))
        {
            // NVR apagado / IP incorrecta / fuera de red: condición esperada.
            // Registramos un aviso conciso, sin volcar el stack trace completo.
            _logger.LogWarning("NVR no accesible en {baseUri}: {reason}", client.BaseAddress, GetRootMessage(ex));
            return ConnectivityResult.Unreachable;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado de conectividad a {baseUri}", client.BaseAddress);
            return ConnectivityResult.Unreachable;
        }
    }

    /// <summary>
    /// Indica si la excepción corresponde a un fallo de conectividad esperado
    /// (host caído, timeout, DNS, red) que no amerita registrar un stack trace.
    /// </summary>
    private static bool IsExpectedConnectionFailure(Exception ex) =>
        ex is System.Net.Http.HttpRequestException
           or System.Net.Sockets.SocketException
           or TaskCanceledException
           or TimeoutException;

    /// <summary>
    /// Obtiene el mensaje de la excepción raíz para un log conciso y legible.
    /// </summary>
    private static string GetRootMessage(Exception ex)
    {
        var current = ex;
        while (current.InnerException != null)
            current = current.InnerException;
        return current.Message;
    }

    private static void ValidateNvrConfig(NvrConfig nvr)
    {
        if (string.IsNullOrWhiteSpace(nvr.Ip))
            throw new ArgumentException("La dirección IP del NVR es requerida", nameof(nvr.Ip));

        if (string.IsNullOrWhiteSpace(nvr.Username))
            throw new ArgumentException("El nombre de usuario del NVR es requerido", nameof(nvr.Username));

        if (string.IsNullOrWhiteSpace(nvr.Password))
            throw new ArgumentException("La contraseña del NVR es requerida", nameof(nvr.Password));
    }

    private static CredentialCache CreateCredentials(Uri baseUri, string username, string password)
    {
        var credentialCache = new CredentialCache();
        var networkCred = new NetworkCredential(username, password);
        credentialCache.Add(baseUri, "Digest", networkCred);
        if (string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            credentialCache.Add(baseUri, "Basic", networkCred);
        }
        return credentialCache;
    }

    private async Task<HttpResponseMessage?> SendRequestWithRetryAsync(Func<Task<HttpResponseMessage>> requestFactory, CancellationToken cancellationToken = default)
    {
        return await HttpRetryHelper.SendRequestWithRetryAsync(requestFactory, _appSettings.MaxRetries, _logger, cancellationToken);
    }

    /// <summary>
    /// Consulta una lista de endpoints candidatos devolviendo el primer resultado válido,
    /// pero recordando por NVR cuál funcionó: en llamadas posteriores va directo a él y
    /// solo re-sondea si el endpoint recordado deja de responder. Elimina la duplicación
    /// del patrón "probar endpoints en orden" repartido por el servicio.
    /// </summary>
    private Task<T> QueryWithEndpointCacheAsync<T>(
        HttpClient client,
        string operation,
        IReadOnlyList<string> endpoints,
        Func<string, string, T> parse,
        Func<T, bool> isValid,
        T empty,
        CancellationToken cancellationToken)
        => QueryWithEndpointCacheAsync(client, operation, endpoints, parse, (res, _) => isValid(res), empty, cancellationToken);

    private enum EndpointProbeStatus
    {
        Success,
        HttpRejected,
        ConnectionOrAuthFailure
    }

    private async Task<T> QueryWithEndpointCacheAsync<T>(
        HttpClient client,
        string operation,
        IReadOnlyList<string> endpoints,
        Func<string, string, T> parse,
        Func<T, string, bool> isValid,
        T empty,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{operation}|{client.BaseAddress}";

        if (_endpointCache.TryGetValue(cacheKey, out var cachedEndpoint))
        {
            if (cachedEndpoint == UnsupportedEndpoint)
                return empty;

            var (ok, status, result) = await TryEndpointAsync(client, cachedEndpoint, parse, isValid, cancellationToken);
            if (ok)
                return result;

            // Si el fallo fue por red/timeout/autenticación (microcorte o NVR apagado),
            // conservamos el endpoint conocido en caché y salimos sin re-sondear ni envenenar el caché.
            if (status == EndpointProbeStatus.ConnectionOrAuthFailure)
                return empty;

            // El endpoint recordado fue rechazado por el firmware (404/400): lo descartamos y re-sondeamos.
            _endpointCache.TryRemove(cacheKey, out _);
        }

        bool allRejectedByFirmware = endpoints.Count > 0;

        foreach (var endpoint in endpoints)
        {
            var (ok, status, result) = await TryEndpointAsync(client, endpoint, parse, isValid, cancellationToken);
            if (ok)
            {
                _endpointCache[cacheKey] = endpoint;
                _logger.LogDebug("{Operation}: endpoint '{Endpoint}' OK para {BaseUri}", operation, endpoint, client.BaseAddress);
                return result;
            }

            if (status == EndpointProbeStatus.ConnectionOrAuthFailure)
            {
                // NVR inaccesible o credenciales inválidas: no marcar como no soportado
                // ni seguir golpeando endpoints alternativos sobre un host caído.
                allRejectedByFirmware = false;
                break;
            }
        }

        // Solo marcamos como no soportado cuando el NVR está en línea y rechazó explícitamente
        // todos los endpoints candidatos (ej. 404/400/501 en firmware heredado).
        if (allRejectedByFirmware)
        {
            _endpointCache[cacheKey] = UnsupportedEndpoint;
            _logger.LogInformation("{Operation}: característica no disponible en {BaseUri} (firmware heredado o endpoint no implementado). Se omitirán sondeos en ciclos posteriores.", operation, client.BaseAddress);
        }

        return empty;
    }

    /// <summary>
    /// Ejecuta un GET sobre un endpoint, parsea la respuesta y valida el resultado.
    /// </summary>
    private async Task<(bool ok, EndpointProbeStatus status, T result)> TryEndpointAsync<T>(
        HttpClient client,
        string endpoint,
        Func<string, string, T> parse,
        Func<T, string, bool> isValid,
        CancellationToken cancellationToken)
    {
        var (status, xml) = await TryFetchXmlWithStatusAsync(client, endpoint, cancellationToken);
        if (status != EndpointProbeStatus.Success)
            return (false, status, default!);

        var parsed = parse(endpoint, xml);
        bool valid = isValid(parsed, xml);
        return (valid, valid ? EndpointProbeStatus.Success : EndpointProbeStatus.HttpRejected, parsed);
    }

    /// <summary>
    /// Realiza un GET con reintentos y devuelve el cuerpo como texto, tratando los fallos
    /// de conectividad esperados como avisos concisos (sin volcar el stack trace).
    /// </summary>
    private async Task<(bool ok, string xml)> TryFetchXmlAsync(HttpClient client, string endpoint, CancellationToken cancellationToken)
    {
        var (status, xml) = await TryFetchXmlWithStatusAsync(client, endpoint, cancellationToken);
        return (status == EndpointProbeStatus.Success, xml);
    }

    private async Task<(EndpointProbeStatus status, string xml)> TryFetchXmlWithStatusAsync(
        HttpClient client,
        string endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendRequestWithRetryAsync(
                () => client.GetAsync(endpoint, cancellationToken), cancellationToken);

            if (response == null)
                return (EndpointProbeStatus.ConnectionOrAuthFailure, string.Empty);

            if (response.IsSuccessStatusCode)
                return (EndpointProbeStatus.Success, await response.Content.ReadAsStringAsync(cancellationToken));

            // 401 (credenciales) o 5xx transitorios (excepto 501 NotImplemented) no deben marcar el firmware como incompatible
            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                response.StatusCode == HttpStatusCode.RequestTimeout ||
                ((int)response.StatusCode >= 500 && response.StatusCode != HttpStatusCode.NotImplemented))
            {
                return (EndpointProbeStatus.ConnectionOrAuthFailure, string.Empty);
            }

            return (EndpointProbeStatus.HttpRejected, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedConnectionFailure(ex))
        {
            _logger.LogDebug("Endpoint {Endpoint} no accesible: {Reason}", endpoint, GetRootMessage(ex));
            return (EndpointProbeStatus.ConnectionOrAuthFailure, string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error consultando endpoint {Endpoint}", endpoint);
            return (EndpointProbeStatus.ConnectionOrAuthFailure, string.Empty);
        }
    }

    #endregion
}

