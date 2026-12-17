using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// Elemento de bitácora que representa una sesión o evento de operación registrado por un usuario en el grabador.
/// </summary>
public class UserConnectionLogItemViewModel
{
    public DateTime Timestamp { get; set; }
    public string FormattedTimestamp => Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
    public string IpAddress { get; set; } = string.Empty;
    public string EventType { get; set; } = "Inicio de Sesión";
    public string Details { get; set; } = string.Empty;
}

/// <summary>
/// Representa los permisos efectivos de visualización en vivo y reproducción de una cuenta sobre un canal específico.
/// </summary>
public class UserCameraAccessItemViewModel
{
    public int ChannelNumber { get; set; }
    public string ChannelDisplay => $"CH {ChannelNumber:D2}";
    public string ChannelName { get; set; } = string.Empty;
    public string CameraType { get; set; } = "IP";
    public bool IsOnline { get; set; } = true;
    public bool HasAccess { get; set; }
    public bool CanLive { get; set; }
    public bool CanPlayback { get; set; }

    public string AccessStatusText
    {
        get
        {
            if (!HasAccess) return "Sin Acceso";
            if (CanLive && CanPlayback) return "Acceso Total";
            if (CanLive) return "Solo En Vivo";
            if (CanPlayback) return "Solo Playback";
            return "Denegado";
        }
    }

    public Brush AccessBadgeBackground
    {
        get
        {
            if (!HasAccess || (!CanLive && !CanPlayback)) return DeniedBg;
            if (CanLive && CanPlayback) return AllowedBg;
            return PartialBg;
        }
    }

    public Brush AccessBadgeForeground
    {
        get
        {
            if (!HasAccess || (!CanLive && !CanPlayback)) return DeniedFg;
            if (CanLive && CanPlayback) return AllowedFg;
            return PartialFg;
        }
    }

    public string OnlineStatusText => IsOnline ? "Online" : "Offline";
    public Brush OnlineBadgeBackground => IsOnline ? OnlineBg : OfflineBg;
    public Brush OnlineBadgeForeground => IsOnline ? OnlineFg : OfflineFg;

    private static readonly SolidColorBrush AllowedBg = CreateFrozenBrush("#DCFCE7");
    private static readonly SolidColorBrush AllowedFg = CreateFrozenBrush("#15803D");
    private static readonly SolidColorBrush PartialBg = CreateFrozenBrush("#FEF3C7");
    private static readonly SolidColorBrush PartialFg = CreateFrozenBrush("#92400E");
    private static readonly SolidColorBrush DeniedBg = CreateFrozenBrush("#FEE2E2");
    private static readonly SolidColorBrush DeniedFg = CreateFrozenBrush("#B91C1C");
    private static readonly SolidColorBrush OnlineBg = CreateFrozenBrush("#F0FDF4");
    private static readonly SolidColorBrush OnlineFg = CreateFrozenBrush("#16A34A");
    private static readonly SolidColorBrush OfflineBg = CreateFrozenBrush("#F3F4F6");
    private static readonly SolidColorBrush OfflineFg = CreateFrozenBrush("#6B7280");

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// ViewModel de la ventana de detalle forense de una cuenta NVR, incluyendo permisos por cámara e historial de sesiones.
/// </summary>
public partial class NvrUserDetailViewModel : ObservableObject, IDisposable
{
    private static readonly SolidColorBrush RoleAdminBrush = CreateRoleFrozenBrush("#EF4444");
    private static readonly SolidColorBrush RoleOperatorBrush = CreateRoleFrozenBrush("#3B82F6");
    private static readonly SolidColorBrush RoleUserBrush = CreateRoleFrozenBrush("#10B981");
    private static readonly SolidColorBrush RoleDefaultBrush = CreateRoleFrozenBrush("#6B7280");

    private static SolidColorBrush CreateRoleFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly INvrUserManagementService _userService;
    private readonly IHikvisionApiService _apiService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<NvrUserDetailViewModel> _logger;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private bool _disposed;

    public NvrUserAccountItemViewModel UserItem { get; }

    public string StoreId => UserItem.StoreId;
    public string StoreName => UserItem.StoreName;
    public string StoreIp => UserItem.StoreIp;
    public string UserName => UserItem.UserName;
    public string UserLevel => UserItem.UserLevel;
    public string Priority => UserItem.Priority;
    public bool IsAuthorized => UserItem.IsAuthorized;
    public bool IsRetired => UserItem.IsRetired;
    public bool CanDelete => UserItem.CanDelete;
    public bool CanAuthorize => !IsAuthorized && !IsRetired;
    public string Notes => string.IsNullOrWhiteSpace(UserItem.Entity.Notes) ? "Sin observaciones registradas." : UserItem.Entity.Notes;

    public bool AllowLive => UserItem.AllowLive;
    public bool AllowPlayback => UserItem.AllowPlayback;
    public bool AllowLogSearch => UserItem.AllowLogSearch;

    public bool IsAdminOrAllChannels => 
        string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || 
        UserItem.AllowedChannels == "*";

    public string AllowedChannelsSummary => UserItem.FormattedChannelsDisplay;

    public string FormattedCreationDate => UserItem.CreatedAtOnDevice.HasValue
        ? UserItem.CreatedAtOnDevice.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss")
        : (UserItem.IsFactoryAdmin ? "Cuenta raíz de fábrica (preinstalada)" : "Sin registro en memoria de logs del NVR");

    public string CreatedByDeviceUser => UserItem.CreatedByDeviceUser;
    public string CreatedFromIp => UserItem.CreatedFromIp;
    public string FirstDetectedAt => UserItem.FirstDetectedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    public string LastSeenAt => UserItem.LastSeenAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");

    public string StatusDisplayText => UserItem.StatusDisplayText;
    public Brush StatusBadgeBackground => UserItem.StatusBadgeBackground;
    public Brush StatusBadgeForeground => UserItem.StatusBadgeForeground;

    public Brush RoleBadgeBackground => UserLevel.ToLowerInvariant() switch
    {
        "administrator" or "admin" => RoleAdminBrush,
        "operator" => RoleOperatorBrush,
        "user" => RoleUserBrush,
        _ => RoleDefaultBrush
    };

    public ObservableCollection<UserCameraAccessItemViewModel> CameraAccessList { get; } = new();
    public ObservableCollection<SecurityAlertEntity> RelatedAlerts { get; } = new();
    public ObservableCollection<UserConnectionLogItemViewModel> ConnectionLogs { get; } = new();

    [ObservableProperty]
    private bool _hasRelatedAlerts;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private int _accessibleCamerasCount;

    [ObservableProperty]
    private int _totalCamerasCount;

    [ObservableProperty]
    private int _totalConnectionsCount;

    [ObservableProperty]
    private string _lastConnectionText = "Consultando...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLoadingLogs))]
    private bool _isLoadingLogs;

    public bool IsNotLoadingLogs => !IsLoadingLogs;

    [ObservableProperty]
    private bool _hasConnectionLogs;

    public bool NoConnectionLogs => !HasConnectionLogs;

    partial void OnHasConnectionLogsChanged(bool value)
    {
        OnPropertyChanged(nameof(NoConnectionLogs));
    }

    [ObservableProperty]
    private string _logsStatusMessage = "Consultando historial de conexiones...";

    public event Action? RequestClose;
    public bool WasDeleted { get; private set; }
    public bool HasStateChanged { get; private set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lifetimeCts.Cancel(); } catch { }
        _lifetimeCts.Dispose();
    }

    public NvrUserDetailViewModel(
        NvrUserAccountItemViewModel userItem,
        IServiceScopeFactory scopeFactory,
        INvrUserManagementService userService,
        IHikvisionApiService apiService,
        IDialogService dialogService,
        ILogger<NvrUserDetailViewModel> logger)
    {
        UserItem = userItem ?? throw new ArgumentNullException(nameof(userItem));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _apiService = apiService ?? throw new ArgumentNullException(nameof(apiService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _ = LoadDetailDataAsync();
    }

    private static void RunOnUi(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    [RelayCommand]
    public async Task LoadDetailDataAsync()
    {
        RunOnUi(() =>
        {
            IsLoading = true;
            StatusMessage = "Cargando inventario de cámaras y alertas...";
        });

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            // 1. Cargar cámaras de la tienda
            var cameras = await context.CameraInventory
                .AsNoTracking()
                .Where(c => c.StoreId == StoreId && !c.IsRetired)
                .OrderBy(c => c.ChannelNumber)
                .ToListAsync();

            // Deserializar canales permitidos
            var allowedSet = new HashSet<int>();
            if (!IsAdminOrAllChannels && !string.IsNullOrWhiteSpace(UserItem.AllowedChannels))
            {
                var split = UserItem.AllowedChannels.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var s in split)
                {
                    if (int.TryParse(s, out var num)) allowedSet.Add(num);
                }
            }

            var camerasToAdd = new List<UserCameraAccessItemViewModel>();
            if (cameras.Count > 0)
            {
                foreach (var cam in cameras)
                {
                    bool hasAccess = IsAdminOrAllChannels || allowedSet.Contains(cam.ChannelNumber);
                    camerasToAdd.Add(new UserCameraAccessItemViewModel
                    {
                        ChannelNumber = cam.ChannelNumber,
                        ChannelName = string.IsNullOrWhiteSpace(cam.ChannelName) ? $"Cámara {cam.ChannelNumber:D2}" : cam.ChannelName,
                        CameraType = cam.CameraType,
                        IsOnline = cam.IsOnline,
                        HasAccess = hasAccess,
                        CanLive = hasAccess && AllowLive,
                        CanPlayback = hasAccess && AllowPlayback
                    });
                }
            }
            else
            {
                // Fallback a 16 canales base si aún no se ha escaneado el inventario
                for (int i = 1; i <= 16; i++)
                {
                    bool hasAccess = IsAdminOrAllChannels || allowedSet.Contains(i);
                    camerasToAdd.Add(new UserCameraAccessItemViewModel
                    {
                        ChannelNumber = i,
                        ChannelName = $"Canal {i:D2}",
                        CameraType = "Canal Genérico",
                        IsOnline = true,
                        HasAccess = hasAccess,
                        CanLive = hasAccess && AllowLive,
                        CanPlayback = hasAccess && AllowPlayback
                    });
                }
            }

            // 2. Cargar alertas relacionadas con este usuario
            var alerts = await context.SecurityAlerts
                .AsNoTracking()
                .Where(a => a.StoreId == StoreId && !a.IsResolved && 
                            (a.Title.Contains(UserName) || a.Description.Contains(UserName)))
                .OrderByDescending(a => a.DetectedAt)
                .ToListAsync();

            RunOnUi(() =>
            {
                CameraAccessList.Clear();
                foreach (var c in camerasToAdd) CameraAccessList.Add(c);

                TotalCamerasCount = CameraAccessList.Count;
                AccessibleCamerasCount = CameraAccessList.Count(c => c.HasAccess);

                RelatedAlerts.Clear();
                foreach (var a in alerts) RelatedAlerts.Add(a);
                HasRelatedAlerts = RelatedAlerts.Count > 0;

                StatusMessage = $"Listo. {AccessibleCamerasCount} de {TotalCamerasCount} cámaras autorizadas.";
            });

            // 3. Consultar en segundo plano los logs de conexiones del NVR
            _ = LoadConnectionLogsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando detalle de usuario {user}", UserName);
            RunOnUi(() => StatusMessage = $"Error al cargar datos: {ex.Message}");
        }
        finally
        {
            RunOnUi(() => IsLoading = false);
        }
    }

    [RelayCommand]
    public async Task LoadConnectionLogsAsync()
    {
        RunOnUi(() =>
        {
            IsLoadingLogs = true;
            LogsStatusMessage = "Cargando historial de auditoría...";
        });

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var logItems = new List<UserConnectionLogItemViewModel>();

            // 1. Cargar historial inmutable directamente desde la base de datos central (como consumidor SQL)
            var dbHistory = await context.NvrUserSessions
                .AsNoTracking()
                .Where(s => s.StoreId == StoreId && s.UserName == UserName)
                .OrderByDescending(s => s.LoginTime)
                .Take(250)
                .ToListAsync();

            foreach (var s in dbHistory)
            {
                string eventType = s.IsActive
                    ? "Conectado Ahora (Sesión Activa)"
                    : "Conexión Registrada";

                string details = s.IsActive
                    ? $"Conectado desde las {s.LoginTime.ToLocalTime():HH:mm:ss} ({s.DurationMinutes ?? 1} min) [Origen: {s.CaptureSource}]"
                    : $"Sesión cerrada a las {(s.LogoutTime?.ToLocalTime().ToString("HH:mm:ss") ?? "desconocido")} (Duración: {s.DurationMinutes ?? 1} min) [Origen: {s.CaptureSource}]";

                logItems.Add(new UserConnectionLogItemViewModel
                {
                    Timestamp = s.LoginTime.ToLocalTime(),
                    IpAddress = string.IsNullOrWhiteSpace(s.RemoteIp) ? "Red Local / Consola" : s.RemoteIp,
                    EventType = eventType,
                    Details = details
                });
            }

            // Mostrar inicialmente las sesiones almacenadas en base de datos mientras se consulta el grabador en segundo plano
            RunOnUi(() =>
            {
                ConnectionLogs.Clear();
                foreach (var item in logItems.OrderByDescending(x => x.Timestamp))
                {
                    ConnectionLogs.Add(item);
                }

                TotalConnectionsCount = ConnectionLogs.Count;
                HasConnectionLogs = TotalConnectionsCount > 0;

                if (HasConnectionLogs)
                {
                    var first = ConnectionLogs.First();
                    LastConnectionText = first.EventType.Contains("Conectado Ahora")
                        ? $"En línea ahora (IP: {first.IpAddress})"
                        : $"{first.FormattedTimestamp} (IP: {first.IpAddress})";
                    LogsStatusMessage = $"{TotalConnectionsCount} sesión(es) históricas cargadas de auditoría central.";
                }
                else
                {
                    LastConnectionText = "Sin sesiones previas";
                    LogsStatusMessage = "No se encontraron sesiones registradas en la base de datos.";
                }
            });

            var store = await context.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == StoreId);
            if (store == null)
            {
                return;
            }

            var nvrConfig = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);

            // 2. Consultar sesiones activas en vivo (onlineUser) en el NVR (si la cuenta no está retirada)
            var activeSessions = new List<NvrSession>();
            if (!UserItem.IsRetired && !_lifetimeCts.IsCancellationRequested)
            {
                try
                {
                    using var activeCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                    activeCts.CancelAfter(TimeSpan.FromSeconds(5));
                    activeSessions = await _apiService.GetActiveSessionsAsync(client, activeCts.Token);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("No se pudieron consultar sesiones activas en vivo para {user}: {msg}", UserName, ex.Message);
                }
            }

            if (_lifetimeCts.IsCancellationRequested) return;

            // 3. Consultar logs de operación del NVR (incluso si el usuario fue retirado, pues el NVR conserva su rastro forense de 30 días)
            var userLogs = new List<SecurityLogEventDto>();
            var allDeviceLogs = new List<SecurityLogEventDto>();
            try
            {
                using var logsCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                logsCts.CancelAfter(TimeSpan.FromSeconds(20));
                allDeviceLogs = await _apiService.GetSecurityLogsAsync(client, DateTime.UtcNow.AddDays(-30), DateTime.UtcNow, logsCts.Token);

                bool isAdminUser = string.Equals(UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(UserName, "administrator", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(UserName, store.Username, StringComparison.OrdinalIgnoreCase);

                bool MatchesTargetUser(SecurityLogEventDto l)
                {
                    if (isAdminUser)
                    {
                        if (string.Equals(l.UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(l.UserName, "administrator", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(l.UserName, store.Username, StringComparison.OrdinalIgnoreCase) ||
                            l.Details.Contains("admin", StringComparison.OrdinalIgnoreCase) ||
                            l.Details.Contains("administrator", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (string.IsNullOrWhiteSpace(l.UserName) &&
                            (l.MinorType.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                             l.MinorType.Contains("0x4b", StringComparison.OrdinalIgnoreCase) ||
                             l.MinorType.Contains("0x49", StringComparison.OrdinalIgnoreCase) ||
                             l.Details.Contains("login", StringComparison.OrdinalIgnoreCase)))
                        {
                            return true;
                        }

                        return false;
                    }

                    return string.Equals(l.UserName, UserName, StringComparison.OrdinalIgnoreCase) ||
                           l.Details.Contains(UserName, StringComparison.OrdinalIgnoreCase);
                }

                userLogs = allDeviceLogs.Where(MatchesTargetUser).OrderByDescending(l => l.Timestamp).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogDebug("No se pudieron consultar logs de seguridad del NVR para {user}: {msg}", UserName, ex.Message);
            }

            // 4. Integrar sesiones activas en vivo (si no estaban ya)
            bool isAdmin = string.Equals(UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(UserName, "administrator", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(UserName, store.Username, StringComparison.OrdinalIgnoreCase);

            var matchingActive = activeSessions.Where(s => 
                string.Equals(s.UserName, UserName, StringComparison.OrdinalIgnoreCase) ||
                (isAdmin && (string.Equals(s.UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(s.UserName, store.Username, StringComparison.OrdinalIgnoreCase)))).ToList();

            foreach (var act in matchingActive)
            {
                var actTime = act.LoginTime ?? DateTime.UtcNow;
                bool alreadyInList = logItems.Any(i => i.EventType.Contains("Conectado Ahora") && 
                    string.Equals(i.IpAddress, act.IpAddress, StringComparison.OrdinalIgnoreCase));

                if (!alreadyInList)
                {
                    logItems.Insert(0, new UserConnectionLogItemViewModel
                    {
                        Timestamp = actTime.ToLocalTime(),
                        IpAddress = string.IsNullOrWhiteSpace(act.IpAddress) ? "Red Local / Consola" : act.IpAddress,
                        EventType = "Conectado Ahora (Sesión Activa)",
                        Details = "Usuario conectado en este momento al grabador"
                    });
                }
            }

            foreach (var l in userLogs)
            {
                string eventType;
                if (l.MinorType.Contains("Play", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Reproducción de Video (Playback)";
                }
                else if (l.MinorType.Contains("Backup", StringComparison.OrdinalIgnoreCase) ||
                         l.MinorType.Contains("Dump", StringComparison.OrdinalIgnoreCase) ||
                         l.MinorType.Contains("Download", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Descarga / Exportación";
                }
                else if (l.MinorType.Contains("CfgPara", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Cambio de Configuración";
                }
                else if (l.MinorType.Contains("PTZ", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Control Cámara PTZ";
                }
                else if (l.MinorType.Contains("localLogin", StringComparison.OrdinalIgnoreCase) ||
                         l.MinorType.Contains("0x49", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Inicio de Sesión Local";
                }
                else if (l.MinorType.Contains("Logout", StringComparison.OrdinalIgnoreCase) || 
                         l.MinorType.Contains("0x4c", StringComparison.OrdinalIgnoreCase) || 
                         l.Details.Contains("logout", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Cierre de Sesión";
                }
                else if (l.MinorType.Contains("Login", StringComparison.OrdinalIgnoreCase) || 
                         l.MinorType.Contains("0x4b", StringComparison.OrdinalIgnoreCase) || 
                         l.Details.Contains("login", StringComparison.OrdinalIgnoreCase))
                {
                    eventType = "Inicio de Sesión Remoto";
                }
                else if (!string.IsNullOrWhiteSpace(l.Details) && l.Details != "-")
                {
                    eventType = l.Details;
                }
                else if (!string.IsNullOrWhiteSpace(l.MinorType))
                {
                    eventType = $"Operación ({l.MinorType})";
                }
                else
                {
                    eventType = "Actividad en Grabador";
                }

                // Deduplicar solo si coincide el mismo tipo de evento, misma IP y mismo minuto
                bool exists = logItems.Any(i => 
                    Math.Abs((i.Timestamp - l.Timestamp.ToLocalTime()).TotalMinutes) < 1 &&
                    string.Equals(i.IpAddress, l.RemoteIp, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(i.EventType, eventType, StringComparison.OrdinalIgnoreCase));

                if (!exists)
                {
                    logItems.Add(new UserConnectionLogItemViewModel
                    {
                        Timestamp = l.Timestamp.ToLocalTime(),
                        IpAddress = string.IsNullOrWhiteSpace(l.RemoteIp) ? "Consola Local / NVR" : l.RemoteIp,
                        EventType = eventType,
                        Details = string.IsNullOrWhiteSpace(l.Details) ? "-" : l.Details
                    });
                }
            }

            // Registrar en base de datos los inicios de sesión remotos detectados en los logs del grabador
            if (!isAdmin && userLogs.Count > 0)
            {
                bool sessionsAdded = false;
                foreach (var l in userLogs.Where(x => x.MinorType.Contains("Login", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.RemoteIp)))
                {
                    var logUtc = l.Timestamp.ToUniversalTime();
                    var logIp = l.RemoteIp.Trim();

                    bool existsInDb = dbHistory.Any(d =>
                        string.Equals(d.RemoteIp, logIp, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs((d.LoginTime - logUtc).TotalMinutes) <= 5) ||
                        context.NvrUserSessions.Local.Any(d =>
                        d.StoreId == StoreId &&
                        string.Equals(d.UserName, UserName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.RemoteIp, logIp, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs((d.LoginTime - logUtc).TotalMinutes) <= 5);

                    if (!existsInDb)
                    {
                        context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
                        {
                            Id = Guid.NewGuid().ToString(),
                            StoreId = StoreId,
                            UserName = UserName,
                            UserLevel = UserLevel,
                            RemoteIp = logIp,
                            LoginTime = logUtc,
                            LogoutTime = logUtc.AddMinutes(1),
                            LastHeartbeatAt = DateTime.UtcNow,
                            DurationMinutes = 1,
                            IsActive = false,
                            CaptureSource = "NvrLogSearch",
                            CreatedAt = DateTime.UtcNow
                        });
                        sessionsAdded = true;
                    }
                }

                if (sessionsAdded && !_lifetimeCts.IsCancellationRequested)
                {
                    await context.SaveChangesAsync();
                }
            }

            if (_lifetimeCts.IsCancellationRequested) return;

            // Completar metadatos de creación e IP de origen si aún no estaban registrados en la ficha
            if (!isAdmin && (string.IsNullOrWhiteSpace(UserItem.Entity.CreatedFromIp) || UserItem.Entity.CreatedAtOnDevice == null))
            {
                var siblingUsers = await context.NvrUsers
                    .AsNoTracking()
                    .Where(u => u.StoreId == StoreId && u.Id != UserItem.Entity.Id)
                    .ToListAsync();

                var priorAuditMarks = siblingUsers
                    .SelectMany(o => new[] { o.FirstDetectedAt, o.LastSeenAt })
                    .Where(t => t < UserItem.Entity.FirstDetectedAt.AddMinutes(-2))
                    .ToList();

                DateTime? minCreationUtc = priorAuditMarks.Count > 0 ? priorAuditMarks.Max().AddSeconds(10) : null;
                var claimedSeconds = siblingUsers
                    .Where(o => o.CreatedAtOnDevice.HasValue)
                    .Select(o => o.CreatedAtOnDevice!.Value.Ticks / TimeSpan.TicksPerSecond)
                    .ToHashSet();

                var (bestDate, bestCreator, bestIp) = VideoRetentionPro.Application.Security.NvrUserManagementService.ResolveUserForensicTrace(
                    allDeviceLogs,
                    matchingActive,
                    UserName,
                    UserItem.Entity.NvrUserId,
                    minCreationUtc,
                    UserItem.Entity.FirstDetectedAt,
                    claimedSeconds);

                if ((!string.IsNullOrWhiteSpace(bestIp) || bestDate.HasValue) && !_lifetimeCts.IsCancellationRequested)
                {
                    var dbAccount = await context.NvrUsers.FirstOrDefaultAsync(u => u.Id == UserItem.Entity.Id);
                    if (dbAccount != null)
                    {
                        if (string.IsNullOrWhiteSpace(dbAccount.CreatedFromIp) && !string.IsNullOrWhiteSpace(bestIp))
                        {
                            dbAccount.CreatedFromIp = bestIp;
                            UserItem.Entity.CreatedFromIp = bestIp;
                        }
                        if (string.IsNullOrWhiteSpace(dbAccount.CreatedByDeviceUser) && !string.IsNullOrWhiteSpace(bestCreator))
                        {
                            dbAccount.CreatedByDeviceUser = bestCreator;
                            UserItem.Entity.CreatedByDeviceUser = bestCreator;
                        }
                        if (dbAccount.CreatedAtOnDevice == null && bestDate.HasValue)
                        {
                            dbAccount.CreatedAtOnDevice = bestDate;
                            UserItem.Entity.CreatedAtOnDevice = bestDate;
                        }
                        await context.SaveChangesAsync();

                        RunOnUi(() =>
                        {
                            UserItem.RefreshState();
                            OnPropertyChanged(nameof(CreatedFromIp));
                            OnPropertyChanged(nameof(CreatedByDeviceUser));
                            OnPropertyChanged(nameof(FormattedCreationDate));
                        });
                    }
                }
            }

            // 6. Actualizar la colección en UI combinando central y NVR
            RunOnUi(() =>
            {
                ConnectionLogs.Clear();
                foreach (var item in logItems.OrderByDescending(x => x.Timestamp))
                {
                    ConnectionLogs.Add(item);
                }

                TotalConnectionsCount = ConnectionLogs.Count;
                HasConnectionLogs = TotalConnectionsCount > 0;

                if (HasConnectionLogs)
                {
                    var first = ConnectionLogs.First();
                    if (first.EventType.Contains("Conectado Ahora"))
                    {
                        LastConnectionText = $"En línea ahora (IP: {first.IpAddress})";
                    }
                    else
                    {
                        LastConnectionText = $"{first.FormattedTimestamp} (IP: {first.IpAddress})";
                    }
                    LogsStatusMessage = $"{TotalConnectionsCount} evento(s) de acceso y actividad registrados en auditoría central y NVR.";
                }
                else
                {
                    LastConnectionText = "Sin accesos registrados en los últimos 30 días";
                    LogsStatusMessage = UserItem.IsRetired
                        ? "Cuenta retirada del grabador. No se hallaron inicios de sesión en la memoria del NVR ni en base de datos."
                        : "Esta cuenta aún no registra inicios de sesión ni actividad en el grabador.";
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error al cargar logs de conexión para usuario {user}", UserName);
            RunOnUi(() =>
            {
                if (!HasConnectionLogs)
                {
                    LogsStatusMessage = $"No se pudo consultar el grabador: {ex.Message}";
                    LastConnectionText = "No disponible";
                }
                else
                {
                    LogsStatusMessage = $"Historial central conservado ({TotalConnectionsCount} sesiones). Grabador no disponible.";
                }
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                IsLoadingLogs = false;
            });
        }
    }

    [RelayCommand]
    public async Task SyncLiveNvrAsync()
    {
        IsLoading = true;
        StatusMessage = "Consultando grabador en tiempo real...";

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var store = await context.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == StoreId);

            if (store == null)
            {
                _dialogService.ShowError("No se encontró la configuración de la tienda.", "Error");
                return;
            }

            var nvrConfig = new NvrConfig
            {
                Ip = store.Ip,
                Port = store.Port,
                Username = store.Username,
                Password = store.Password,
                Protocol = store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvrConfig);

            // Consultar sesiones activas para verificar si el usuario está conectado en este instante
            var sessions = await _apiService.GetActiveSessionsAsync(client);
            var userSession = sessions.FirstOrDefault(s => string.Equals(s.UserName, UserName, StringComparison.OrdinalIgnoreCase));

            string sessionInfo = userSession != null
                ? $"El usuario está actualmente conectado desde la IP {userSession.IpAddress} (Sesión ID: {userSession.Id})."
                : "El usuario no tiene sesiones activas en este momento en el grabador.";

            _dialogService.ShowMessage(
                $"Comprobación en vivo en {StoreName} ({store.Ip}):\n\n{sessionInfo}",
                "Estado en Tiempo Real");

            // Recargar también los logs
            await LoadConnectionLogsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en comprobación en vivo de usuario {user}", UserName);
            _dialogService.ShowError($"No se pudo conectar con el grabador: {ex.Message}", "Error de Conexión");
        }
        finally
        {
            IsLoading = false;
            StatusMessage = "Listo";
        }
    }

    [RelayCommand]
    public async Task DeleteUserAsync()
    {
        if (!CanDelete)
        {
            _dialogService.ShowMessage("Esta cuenta está protegida contra eliminación.", "Operación Denegada");
            return;
        }

        bool confirm = _dialogService.Confirm(
            $"¿Está seguro de eliminar permanentemente la cuenta '{UserName}' del grabador en {StoreName}?\n\nEsta acción revocará las credenciales en el NVR inmediatamente.",
            "Confirmar Eliminación");

        if (!confirm) return;

        try { _lifetimeCts.Cancel(); } catch { }
        IsLoading = true;
        StatusMessage = $"Eliminando '{UserName}' del grabador...";

        try
        {
            var (success, msg) = await _userService.DeleteUserAsync(StoreId, UserName);
            if (success)
            {
                WasDeleted = true;
                HasStateChanged = true;
                _dialogService.ShowMessage(msg, "Cuenta Eliminada");
                RequestClose?.Invoke();
            }
            else
            {
                _dialogService.ShowError(msg, "Error al Eliminar");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al eliminar usuario {user}", UserName);
            _dialogService.ShowError(ex.Message, "Error");
        }
        finally
        {
            IsLoading = false;
            StatusMessage = "Listo";
        }
    }

    [RelayCommand]
    public async Task ResolveAlertAsync(SecurityAlertEntity alert)
    {
        if (alert == null) return;

        bool confirm = _dialogService.Confirm(
            $"¿Desea marcar como resuelta la alerta:\n\"{alert.Title}\"?",
            "Resolver Alerta");

        if (!confirm) return;

        bool success = await _userService.ResolveAlertAsync(alert.Id, "Consola Central", "Resuelta desde ventana de detalle de usuario.");
        if (success)
        {
            HasStateChanged = true;
            RelatedAlerts.Remove(alert);
            HasRelatedAlerts = RelatedAlerts.Count > 0;
            _dialogService.ShowMessage("Alerta marcada como resuelta.", "Éxito");
        }
    }

    [RelayCommand]
    public async Task AuthorizeUserAsync()
    {
        if (!CanAuthorize) return;

        bool confirm = _dialogService.Confirm(
            $"¿Desea homologar y autorizar la cuenta '{UserName}' en el grabador de {StoreName}?\n\n" +
            "Esta acción pasará la cuenta a la lista blanca oficial de la empresa y resolverá automáticamente cualquier alerta de seguridad vinculada a ella.",
            "Confirmar Autorización de Cuenta");

        if (!confirm) return;

        IsLoading = true;
        StatusMessage = $"Autorizando cuenta '{UserName}'...";

        try
        {
            var (success, msg) = await _userService.AuthorizeUserAsync(StoreId, UserName, "Administrador Central", "Homologada y autorizada desde la consola central.");
            if (success)
            {
                HasStateChanged = true;
                UserItem.Entity.IsAuthorized = true;
                UserItem.RefreshState();

                OnPropertyChanged(nameof(IsAuthorized));
                OnPropertyChanged(nameof(CanAuthorize));
                OnPropertyChanged(nameof(StatusDisplayText));
                OnPropertyChanged(nameof(StatusBadgeBackground));
                OnPropertyChanged(nameof(StatusBadgeForeground));
                OnPropertyChanged(nameof(Notes));

                RelatedAlerts.Clear();
                HasRelatedAlerts = false;

                _dialogService.ShowMessage(msg, "Cuenta Autorizada");
                StatusMessage = "Cuenta autorizada formalmente.";
            }
            else
            {
                _dialogService.ShowError(msg, "Error al Autorizar");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al autorizar usuario {user}", UserName);
            _dialogService.ShowError(ex.Message, "Error");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void Close()
    {
        RequestClose?.Invoke();
    }
}
