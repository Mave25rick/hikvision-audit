using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// Representa una fila de cuenta de usuario NVR en la tabla principal de gobernanza de identidades.
/// </summary>
public partial class NvrUserAccountItemViewModel : ObservableObject
{
    public NvrUserAccountEntity Entity { get; }

    [ObservableProperty]
    private bool _isSelected;

    public NvrUserAccountItemViewModel(NvrUserAccountEntity entity)
    {
        Entity = entity ?? throw new ArgumentNullException(nameof(entity));
    }

    public string StoreId => Entity.StoreId;
    public string StoreName => Entity.Store?.Name ?? "Sucursal";
    public string StoreIp => Entity.Store?.Ip ?? "";
    public int NvrUserId => Entity.NvrUserId;
    public string UserName => Entity.UserName;
    public string UserLevel => Entity.UserLevel;
    public string Priority => Entity.Priority;
    public string AllowedChannels => Entity.AllowedChannels;
    public bool AllowLive => Entity.AllowLive;
    public bool AllowPlayback => Entity.AllowPlayback;
    public bool AllowLogSearch => Entity.AllowLogSearch;
    public bool IsAuthorized => Entity.IsAuthorized;
    public bool IsRetired => Entity.IsRetired;
    public DateTime FirstDetectedAt => Entity.FirstDetectedAt;
    public DateTime LastSeenAt => Entity.LastSeenAt;
    public DateTime? CreatedAtOnDevice => Entity.CreatedAtOnDevice;
    public string CreatedByDeviceUser => string.IsNullOrWhiteSpace(Entity.CreatedByDeviceUser) ? "-" : Entity.CreatedByDeviceUser;
    public string CreatedFromIp => string.IsNullOrWhiteSpace(Entity.CreatedFromIp) ? "-" : Entity.CreatedFromIp;
    public bool CanDelete =>
        !IsRetired &&
        !IsFactoryAdmin &&
        !string.Equals(UserName, Entity.Store?.Username, StringComparison.OrdinalIgnoreCase);
    public bool CanAuthorize => !IsAuthorized && !IsRetired;
    public bool CanSelect => !IsRetired && (CanDelete || CanAuthorize);

    public bool IsFactoryAdmin =>
        Entity.NvrUserId == 1 ||
        string.Equals(UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(UserName, "administrator", StringComparison.OrdinalIgnoreCase);

    public void RefreshState()
    {
        OnPropertyChanged(nameof(IsAuthorized));
        OnPropertyChanged(nameof(IsRetired));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanAuthorize));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(StatusDisplayText));
        OnPropertyChanged(nameof(StatusBadgeBackground));
        OnPropertyChanged(nameof(StatusBadgeForeground));
        OnPropertyChanged(nameof(CreatedAtOnDevice));
        OnPropertyChanged(nameof(CreatedByDeviceUser));
        OnPropertyChanged(nameof(CreatedFromIp));
        OnPropertyChanged(nameof(FormattedDate));
        OnPropertyChanged(nameof(FormattedDetectedDate));
        OnPropertyChanged(nameof(CreationDateForeground));
        OnPropertyChanged(nameof(CreationDateToolTip));
    }

    private static readonly SolidColorBrush PrimaryDateFg = CreateFrozenBrush("#111827");
    private static readonly SolidColorBrush RetiredBg = CreateFrozenBrush("#F3F4F6");
    private static readonly SolidColorBrush RetiredFg = CreateFrozenBrush("#6B7280");
    private static readonly SolidColorBrush AuthorizedBg = CreateFrozenBrush("#DCFCE7");
    private static readonly SolidColorBrush AuthorizedFg = CreateFrozenBrush("#15803D");
    private static readonly SolidColorBrush SuspiciousBg = CreateFrozenBrush("#FEE2E2");
    private static readonly SolidColorBrush SuspiciousFg = CreateFrozenBrush("#B91C1C");

    private static readonly SolidColorBrush AllChannelsBg = CreateFrozenBrush("#EEF2FF");
    private static readonly SolidColorBrush AllChannelsFg = CreateFrozenBrush("#4338CA");
    private static readonly SolidColorBrush SpecificChannelsBg = CreateFrozenBrush("#ECFDF5");
    private static readonly SolidColorBrush SpecificChannelsFg = CreateFrozenBrush("#065F46");
    private static readonly SolidColorBrush NoChannelsBg = CreateFrozenBrush("#FEF3C7");
    private static readonly SolidColorBrush NoChannelsFg = CreateFrozenBrush("#92400E");

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public string FormattedChannelsDisplay
    {
        get
        {
            if (string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || AllowedChannels == "*")
            {
                return "Todas (*)";
            }

            if (string.IsNullOrWhiteSpace(AllowedChannels) || AllowedChannels == "0" || AllowedChannels.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return "Sin cámaras";
            }

            var parts = AllowedChannels.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "Sin cámaras";
            if (parts.Length == 1)
            {
                return int.TryParse(parts[0], out var c) ? $"CH {c:D2}" : $"CH {parts[0]}";
            }
            if (parts.Length <= 3)
            {
                var formatted = parts.Select(ch => int.TryParse(ch, out var n) ? $"CH {n:D2}" : ch);
                return string.Join(", ", formatted);
            }

            return $"{parts.Length} canales ({parts.Length} cams)";
        }
    }

    public Brush ChannelsBadgeBackground
    {
        get
        {
            if (string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || AllowedChannels == "*")
            {
                return AllChannelsBg;
            }
            if (string.IsNullOrWhiteSpace(AllowedChannels) || AllowedChannels == "0" || AllowedChannels.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return NoChannelsBg;
            }
            return SpecificChannelsBg;
        }
    }

    public Brush ChannelsBadgeForeground
    {
        get
        {
            if (string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || AllowedChannels == "*")
            {
                return AllChannelsFg;
            }
            if (string.IsNullOrWhiteSpace(AllowedChannels) || AllowedChannels == "0" || AllowedChannels.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return NoChannelsFg;
            }
            return SpecificChannelsFg;
        }
    }

    public string ChannelsToolTip
    {
        get
        {
            if (string.Equals(UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || AllowedChannels == "*")
            {
                return "Acceso completo a todas las cámaras de esta sucursal (Rol Administrador / Acceso global).\nHaga doble clic o pulse 'Detalle' para ver la lista completa de cámaras.";
            }

            if (string.IsNullOrWhiteSpace(AllowedChannels) || AllowedChannels == "0" || AllowedChannels.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return "El usuario no tiene canales asignados en este grabador.";
            }

            return $"Canales con acceso permitido: {AllowedChannels}.\nHaga doble clic o pulse 'Detalle' para ver las cámaras y permisos específicos.";
        }
    }

    public string StatusDisplayText
    {
        get
        {
            if (IsRetired) return "Retirado / Borrado";
            return IsAuthorized ? "Autorizado" : "Usuario Temporal";
        }
    }

    public Brush StatusBadgeBackground
    {
        get
        {
            if (IsRetired) return RetiredBg;
            return IsAuthorized ? AuthorizedBg : SuspiciousBg;
        }
    }

    public Brush StatusBadgeForeground
    {
        get
        {
            if (IsRetired) return RetiredFg;
            return IsAuthorized ? AuthorizedFg : SuspiciousFg;
        }
    }

    public string FormattedDate => CreatedAtOnDevice.HasValue
        ? CreatedAtOnDevice.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm")
        : (IsFactoryAdmin ? "Cuenta de fábrica" : "Sin log en NVR");

    public string FormattedDetectedDate => FirstDetectedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");

    public Brush CreationDateForeground => CreatedAtOnDevice.HasValue ? PrimaryDateFg : RetiredFg;

    public string CreationDateToolTip => CreatedAtOnDevice.HasValue
        ? $"Fecha exacta de alta registrada en el grabador: {CreatedAtOnDevice.Value.ToLocalTime():dd/MM/yyyy HH:mm:ss}\nDetectado por primera vez en auditoría: {FirstDetectedAt.ToLocalTime():dd/MM/yyyy HH:mm:ss}"
        : (IsFactoryAdmin
            ? $"Cuenta administrativa raíz preinstalada de fábrica en el firmware del grabador.\nRegistrada en inventario central desde: {FirstDetectedAt.ToLocalTime():dd/MM/yyyy HH:mm}"
            : $"La memoria circular de logs del grabador ya no conserva el evento original de creación de esta cuenta.\nDetectada por primera vez durante la auditoría el: {FirstDetectedAt.ToLocalTime():dd/MM/yyyy HH:mm}");
}

/// <summary>
/// ViewModel del módulo de gestión centralizada de usuarios NVR, homologación de cuentas temporales y alertas forenses.
/// </summary>
public partial class NvrUsersViewModel : ObservableObject
{
    private readonly INvrUserManagementService _userService;
    private readonly INvrUserExportService _exportService;
    private readonly IStoreService _storeService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<NvrUsersViewModel> _logger;
    private readonly IServiceProvider _serviceProvider;

    private List<NvrUserAccountItemViewModel> _allUsers = new();

    public ObservableCollection<NvrUserAccountItemViewModel> FilteredUsers { get; } = new();
    public ObservableCollection<SecurityAlertEntity> Alerts { get; } = new();
    public ObservableCollection<StoreEntity> Stores { get; } = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = "Listo";

    [ObservableProperty]
    private int _totalAccounts;

    [ObservableProperty]
    private int _securityAlertsCount;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private NvrUserAccountItemViewModel? _selectedUser;

    public event Action<NvrUserAccountItemViewModel>? RequestOpenUserDetail;
    public event Action? RequestOpenExportHistory;

    public bool CanViewDetail => SelectedUser != null;
    public bool CanAuthorizeSelectedUser => SelectedUser != null && !SelectedUser.IsAuthorized && !SelectedUser.IsRetired;
    public int SelectedAuthorizableCount => _allUsers.Count(u => u.IsSelected && !u.IsAuthorized && !u.IsRetired);

    public bool CanExecuteAuthorizeAction => 
        SelectedAuthorizableCount > 0 || 
        (SelectedCount == 0 && SelectedUser != null && !SelectedUser.IsAuthorized && !SelectedUser.IsRetired);

    public string AuthorizeActionText
    {
        get
        {
            if (SelectedAuthorizableCount > 1) return $"Autorizar Cuentas ({SelectedAuthorizableCount})";
            if (SelectedAuthorizableCount == 1) return "Autorizar Cuenta (1)";
            if (SelectedCount == 0 && SelectedUser != null && !SelectedUser.IsAuthorized && !SelectedUser.IsRetired)
                return $"Autorizar '{SelectedUser.UserName}'";
            return "Autorizar Cuentas";
        }
    }

    partial void OnSelectedUserChanged(NvrUserAccountItemViewModel? value)
    {
        OnPropertyChanged(nameof(CanViewDetail));
        OnPropertyChanged(nameof(CanExecuteDeleteAction));
        OnPropertyChanged(nameof(DeleteActionText));
        OnPropertyChanged(nameof(CanAuthorizeSelectedUser));
        OnPropertyChanged(nameof(CanExecuteAuthorizeAction));
        OnPropertyChanged(nameof(AuthorizeActionText));
    }

    [RelayCommand]
    public void ViewUserDetail(NvrUserAccountItemViewModel? user = null)
    {
        var target = user ?? SelectedUser;
        if (target == null)
        {
            _dialogService.ShowMessage("Por favor seleccione un usuario de la tabla para ver su detalle.", "Ninguna Cuenta Seleccionada");
            return;
        }

        RequestOpenUserDetail?.Invoke(target);
    }

    [ObservableProperty]
    private bool? _areAllUsersSelected = false;

    private bool _isUpdatingAllUsers;

    partial void OnAreAllUsersSelectedChanged(bool? value)
    {
        if (_isUpdatingAllUsers || !value.HasValue) return;
        ToggleAllUsersSelected(value.Value);
    }

    public bool HasSelectedUsers => SelectedCount > 0;

    public bool CanExecuteDeleteAction => HasSelectedUsers || (SelectedUser != null && SelectedUser.CanDelete);

    public string DeleteActionText
    {
        get
        {
            if (SelectedCount > 1) return $"Borrar Cuentas ({SelectedCount})";
            if (SelectedCount == 1) return "Borrar Cuenta (1)";
            if (SelectedUser != null && SelectedUser.CanDelete) return $"Borrar '{SelectedUser.UserName}'";
            return "Borrar Cuentas";
        }
    }

    partial void OnSelectedCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelectedUsers));
        OnPropertyChanged(nameof(CanExecuteDeleteAction));
        OnPropertyChanged(nameof(DeleteActionText));
        OnPropertyChanged(nameof(SelectedAuthorizableCount));
        OnPropertyChanged(nameof(CanExecuteAuthorizeAction));
        OnPropertyChanged(nameof(AuthorizeActionText));
    }

    [ObservableProperty]
    private bool _hasAlerts;

    [ObservableProperty]
    private SecurityAlertEntity? _featuredAlert;

    [ObservableProperty]
    private int _currentAlertIndex = 0;

    public string AlertIndexDisplay => Alerts.Count > 0 ? $"{CurrentAlertIndex + 1} de {Alerts.Count}" : "0";

    public bool CanNavigateAlerts => Alerts.Count > 1;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedRoleFilter = "Todos";

    [ObservableProperty]
    private string _selectedStatusFilter = "Todas las Cuentas Activas";

    [ObservableProperty]
    private StoreEntity? _selectedStoreFilter;

    [ObservableProperty]
    private int _filteredCount;

    [ObservableProperty]
    private bool _isForensicWorkerActive;

    [ObservableProperty]
    private string _forensicWorkerStateText = "● Verificando...";

    [ObservableProperty]
    private string _forensicWorkerDetailText = "Comprobando estado del servicio 24/7...";

    [ObservableProperty]
    private bool _hasLastBulkReport;

    private void RefreshBulkReportState()
    {
        var path = _userService.LastBulkReportFilePath;
        HasLastBulkReport = !string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path);
    }

    public List<string> RoleFilters { get; } = new() { "Todos", "Administrator", "Operator", "User" };
    public List<string> StatusFilters { get; } = new() { "Todas las Cuentas Activas", "Solo Usuarios Temporales", "Solo Autorizados", "Historial de Retirados" };

    public NvrUsersViewModel(
        INvrUserManagementService userService,
        INvrUserExportService exportService,
        IStoreService storeService,
        IDialogService dialogService,
        IServiceProvider serviceProvider,
        ILogger<NvrUsersViewModel> logger,
        VideoRetentionPro.Application.Common.IEventAggregator? eventAggregator = null)
    {
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _storeService = storeService ?? throw new ArgumentNullException(nameof(storeService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        eventAggregator?.Subscribe<VideoRetentionPro.Presentation.Events.ConfigurationChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () => await ReloadStoresFilterAsync());
        });

        _ = LoadInitialDataAsync();
    }

    private async Task ReloadStoresFilterAsync()
    {
        try
        {
            var prevStoreId = SelectedStoreFilter?.Id ?? "";
            var storesList = await _storeService.GetAllStoresAsync();
            Stores.Clear();
            Stores.Add(new StoreEntity { Id = "", Name = "Todas las tiendas" });
            foreach (var s in storesList.OrderBy(s => s.Name))
            {
                Stores.Add(s);
            }
            SelectedStoreFilter = Stores.FirstOrDefault(s => s.Id == prevStoreId) ?? Stores.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error refrescando filtro de tiendas en usuarios");
        }
    }

    [RelayCommand]
    public async Task LoadInitialDataAsync()
    {
        IsLoading = true;
        StatusMessage = "Cargando cuentas de usuarios y alertas...";

        try
        {
            // 1. Cargar tiendas para el filtro
            var storesList = await _storeService.GetAllStoresAsync();
            Stores.Clear();
            Stores.Add(new StoreEntity { Id = "", Name = "Todas las tiendas" });
            foreach (var s in storesList.OrderBy(s => s.Name))
            {
                Stores.Add(s);
            }
            SelectedStoreFilter = Stores.FirstOrDefault();

            // 2. Cargar usuarios de BD
            await RefreshUsersListAsync();

            // 3. Cargar alertas
            await RefreshAlertsListAsync();

            // 4. Verificar estado real del servicio de monitoreo forense 24/7
            await RefreshForensicWorkerStatusAsync();
            RefreshBulkReportState();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando datos iniciales de usuarios");
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void OnUserItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NvrUserAccountItemViewModel.IsSelected))
        {
            UpdateSelectedCount();
            UpdateAreAllUsersSelectedState();
        }
    }

    [RelayCommand]
    public async Task RefreshUsersListAsync()
    {
        try
        {
            var rawUsers = await _userService.GetAllUsersAsync(includeRetired: true);
            foreach (var old in _allUsers)
            {
                old.PropertyChanged -= OnUserItemPropertyChanged;
            }

            _allUsers = rawUsers.Select(u => new NvrUserAccountItemViewModel(u)).ToList();

            foreach (var u in _allUsers)
            {
                u.PropertyChanged += OnUserItemPropertyChanged;
            }

            TotalAccounts = _allUsers.Count(u => !u.IsRetired);
            ApplyFilters();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refrescando lista de cuentas NVR");
            StatusMessage = $"Error al cargar cuentas: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RefreshAlertsListAsync()
    {
        try
        {
            var alerts = await _userService.GetSecurityAlertsAsync(onlyUnresolved: true);
            Alerts.Clear();
            foreach (var a in alerts) Alerts.Add(a);

            SecurityAlertsCount = Alerts.Count;
            HasAlerts = SecurityAlertsCount > 0;

            if (CurrentAlertIndex >= Alerts.Count)
            {
                CurrentAlertIndex = Math.Max(0, Alerts.Count - 1);
            }

            FeaturedAlert = Alerts.Count > 0 ? Alerts[CurrentAlertIndex] : null;
            OnPropertyChanged(nameof(AlertIndexDisplay));
            OnPropertyChanged(nameof(CanNavigateAlerts));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refrescando alertas de seguridad");
            StatusMessage = $"Error al cargar alertas: {ex.Message}";
        }
    }

    [RelayCommand]
    public void NextAlert()
    {
        if (Alerts.Count == 0) return;
        CurrentAlertIndex = (CurrentAlertIndex + 1) % Alerts.Count;
        FeaturedAlert = Alerts[CurrentAlertIndex];
        OnPropertyChanged(nameof(AlertIndexDisplay));
    }

    [RelayCommand]
    public void PreviousAlert()
    {
        if (Alerts.Count == 0) return;
        CurrentAlertIndex = (CurrentAlertIndex - 1 + Alerts.Count) % Alerts.Count;
        FeaturedAlert = Alerts[CurrentAlertIndex];
        OnPropertyChanged(nameof(AlertIndexDisplay));
    }

    [RelayCommand]
    public void FilterToTemporaryUsers()
    {
        if (SelectedStatusFilter == "Solo Usuarios Temporales")
        {
            SelectedStatusFilter = "Todas las Cuentas Activas";
        }
        else
        {
            SelectedStatusFilter = "Solo Usuarios Temporales";
        }
    }

    public NvrUserAccountItemViewModel? GetFeaturedUserAccount()
    {
        if (FeaturedAlert == null) return null;

        string? candidateUser = null;
        var match = System.Text.RegularExpressions.Regex.Match(FeaturedAlert.Title, @"'([^']+)'|:\s*([^\s]+)");
        if (match.Success)
        {
            candidateUser = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        }

        if (!string.IsNullOrWhiteSpace(candidateUser))
        {
            var matchUser = _allUsers.FirstOrDefault(u =>
                u.StoreId == FeaturedAlert.StoreId &&
                string.Equals(u.UserName, candidateUser, StringComparison.OrdinalIgnoreCase) &&
                !u.IsRetired);
            if (matchUser != null) return matchUser;
        }

        // Si no se encontró por nombre exacto en el título, buscar cualquier usuario temporal de esa tienda
        return _allUsers.FirstOrDefault(u =>
            u.StoreId == FeaturedAlert.StoreId &&
            !u.IsAuthorized &&
            !u.IsRetired);
    }

    [RelayCommand]
    public async Task AuthorizeFeaturedUserAsync()
    {
        var target = GetFeaturedUserAccount();
        if (target != null)
        {
            await AuthorizeUserAsync(target);
        }
        else if (FeaturedAlert != null)
        {
            await ResolveAlertAsync(FeaturedAlert);
        }
    }

    [RelayCommand]
    public async Task DeleteFeaturedUserAsync()
    {
        var target = GetFeaturedUserAccount();
        if (target != null)
        {
            await DeleteSingleUserAsync(target);
            if (FeaturedAlert != null)
            {
                await _userService.ResolveAlertAsync(FeaturedAlert.Id, "Consola Central", "Remediado mediante eliminación de cuenta.");
                await RefreshAlertsListAsync();
            }
        }
        else if (FeaturedAlert != null)
        {
            await ResolveAlertAsync(FeaturedAlert);
        }
    }

    [RelayCommand]
    public void ViewFeaturedUserDetail()
    {
        var target = GetFeaturedUserAccount();
        if (target != null)
        {
            ViewUserDetail(target);
        }
        else
        {
            _dialogService.ShowMessage("No se encontró el registro local de la cuenta vinculada a esta notificación.", "Usuario No Encontrado");
        }
    }

    [RelayCommand]
    public async Task RefreshForensicWorkerStatusAsync()
    {
        try
        {
            var (isActive, label, detail) = await _userService.GetForensicWorkerStatusAsync();
            IsForensicWorkerActive = isActive;
            ForensicWorkerStateText = label;
            ForensicWorkerDetailText = detail;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo consultar el estado del AuditWorker");
            IsForensicWorkerActive = false;
            ForensicWorkerStateText = "● Solo Manual";
            ForensicWorkerDetailText = "Auditoría bajo demanda";
        }
    }

    [RelayCommand]
    public void OpenLastBulkReport()
    {
        var path = _userService.LastBulkReportFilePath;
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            _dialogService.ShowMessage("Aún no se ha generado ninguna bitácora de operación masiva en este equipo.", "Bitácora de Lotes");
            OnPropertyChanged(nameof(HasLastBulkReport));
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo abrir la bitácora {Path}", path);
            _dialogService.ShowMessage($"Bitácora guardada en:\n{path}", "Ruta de Bitácora");
        }
    }

    [RelayCommand]
    public async Task AuditAllNvrUsersAsync()
    {
        IsLoading = true;
        StatusMessage = "Iniciando escaneo y auditoría en todos los grabadores...";

        try
        {
            IProgress<string> uiProgress = new Progress<string>(msg => StatusMessage = msg);
            var result = await _userService.SyncAndAuditAllStoresAsync((done, total, msg) =>
            {
                uiProgress.Report($"Auditando grabadores ({done}/{total}): {msg}");
            });

            await RefreshUsersListAsync();
            await RefreshAlertsListAsync();
            await RefreshForensicWorkerStatusAsync();
            RefreshBulkReportState();

            StatusMessage = $"Auditoría completada: {result.SucceededCount} OK, {result.FailedCount} sin respuesta.";

            var failedPreview = result.Details
                .Where(d => !d.Success)
                .Take(6)
                .Select(d => $"  - {d.StoreName} ({d.UserName})")
                .ToList();

            string failDetailsBlock = result.FailedCount > 0
                ? $"\n\nTiendas sin respuesta o con error ({result.FailedCount}):\n" +
                  string.Join("\n", failedPreview) +
                  (result.FailedCount > 6 ? $"\n  ... y {result.FailedCount - 6} más (use 'Bitácora Lote' para ver el CSV completo)." : "\n(Detalle técnico guardado en 'Bitácora Lote').")
                : string.Empty;

            _dialogService.ShowMessage(
                $"Auditoría finalizada sobre {result.TotalTargeted} grabadores habilitados:\n\n" +
                $"- Grabadores sincronizados: {result.SucceededCount}\n" +
                $"- Grabadores sin respuesta / error: {result.FailedCount}\n" +
                $"- Total cuentas activas en BD: {TotalAccounts}\n" +
                $"- Alertas activas de seguridad: {SecurityAlertsCount}" +
                failDetailsBlock,
                "Auditoría Finalizada");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en auditoría masiva de usuarios");
            _dialogService.ShowError(ex.Message, "Error de Auditoría");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ResolveAlertAsync(SecurityAlertEntity alert)
    {
        if (alert == null) return;

        bool confirm = _dialogService.Confirm(
            $"¿Desea marcar como resuelta la alerta:\n\"{alert.Title}\"?",
            "Resolver Alerta de Seguridad");

        if (!confirm) return;

        try
        {
            bool success = await _userService.ResolveAlertAsync(alert.Id, "Administrador Central", "Marcada como resuelta desde la consola.");
            if (success)
            {
                await RefreshAlertsListAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolviendo alerta {AlertId}", alert.Id);
            _dialogService.ShowError($"Error al resolver la alerta: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    public async Task AuthorizeUserAsync(NvrUserAccountItemViewModel? user = null)
    {
        // 1. Si no se pasó un usuario específico y hay cuentas seleccionadas con casillas
        var selectedAuthorizable = _allUsers.Where(u => u.IsSelected && !u.IsAuthorized && !u.IsRetired).ToList();

        if (user == null && selectedAuthorizable.Count > 0)
        {
            // ACCIÓN EN BLOQUE
            bool confirm = _dialogService.Confirm(
                $"¿Desea homologar y autorizar formalmente {selectedAuthorizable.Count} cuenta(s) seleccionada(s)?\n\n" +
                "Esta acción las integrará a la lista blanca oficial de la empresa y resolverá automáticamente cualquier alerta de seguridad vinculada a cada una de ellas.",
                "Confirmar Autorización Masiva");

            if (!confirm) return;

            IsLoading = true;
            StatusMessage = $"Autorizando {selectedAuthorizable.Count} cuentas en bloque...";

            try
            {
                var targets = selectedAuthorizable.Select(u => (u.StoreId, u.UserName)).ToList();
                var result = await _userService.BulkAuthorizeUsersAsync(targets, "Administrador Central");

                foreach (var item in selectedAuthorizable)
                {
                    item.Entity.IsAuthorized = true;
                    item.IsSelected = false; // Desmarcar tras autorizar
                    item.RefreshState();
                }

                UpdateSelectedCount();
                UpdateAreAllUsersSelectedState();
                OnPropertyChanged(nameof(CanAuthorizeSelectedUser));
                OnPropertyChanged(nameof(CanExecuteAuthorizeAction));
                OnPropertyChanged(nameof(AuthorizeActionText));

                await RefreshAlertsListAsync();
                OnPropertyChanged(nameof(HasLastBulkReport));

                _dialogService.ShowMessage(
                    $"Operación de autorización en bloque finalizada:\n\n" +
                    $"- Autorizadas con éxito: {result.SucceededCount}\n" +
                    $"- Fallos: {result.FailedCount}",
                    "Autorización Masiva Exitosa");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en autorización masiva de usuarios");
                _dialogService.ShowError(ex.Message, "Error al Autorizar en Bloque");
            }
            finally
            {
                IsLoading = false;
                StatusMessage = "Listo";
            }
            return;
        }

        // ACCIÓN INDIVIDUAL (fila seleccionada o parámetro explícito)
        var target = user ?? SelectedUser;
        if (target == null || target.IsAuthorized || target.IsRetired)
        {
            if (SelectedCount > 0 && selectedAuthorizable.Count == 0)
            {
                _dialogService.ShowMessage("Las cuentas seleccionadas con casilla ya se encuentran autorizadas o están retiradas.", "Aviso");
            }
            else
            {
                _dialogService.ShowMessage("Por favor seleccione una cuenta temporal o marque una o más casillas de verificación en la tabla.", "Ninguna Cuenta Seleccionada");
            }
            return;
        }

        bool confirmSingle = _dialogService.Confirm(
            $"¿Desea homologar y autorizar formalmente la cuenta '{target.UserName}' en {target.StoreName}?\n\n" +
            "Esta acción pasará la cuenta a la lista blanca oficial de la empresa y resolverá automáticamente cualquier alerta de seguridad vinculada.",
            "Confirmar Autorización de Cuenta");

        if (!confirmSingle) return;

        IsLoading = true;
        StatusMessage = $"Autorizando cuenta '{target.UserName}'...";

        try
        {
            var (success, msg) = await _userService.AuthorizeUserAsync(target.StoreId, target.UserName, "Administrador Central");
            if (success)
            {
                target.Entity.IsAuthorized = true;
                target.RefreshState();
                UpdateSelectedCount();
                OnPropertyChanged(nameof(CanAuthorizeSelectedUser));
                OnPropertyChanged(nameof(CanExecuteAuthorizeAction));
                OnPropertyChanged(nameof(AuthorizeActionText));
                await RefreshAlertsListAsync();
                _dialogService.ShowMessage(msg, "Cuenta Autorizada");
            }
            else
            {
                _dialogService.ShowError(msg, "Error al Autorizar");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al autorizar usuario {user}", target.UserName);
            _dialogService.ShowError(ex.Message, "Error");
        }
        finally
        {
            IsLoading = false;
            StatusMessage = "Listo";
        }
    }

    [RelayCommand]
    public async Task DeleteSingleUserAsync(NvrUserAccountItemViewModel item)
    {
        if (item == null) return;

        if (string.Equals(item.UserName, "admin", StringComparison.OrdinalIgnoreCase))
        {
            _dialogService.ShowMessage("La cuenta 'admin' está protegida por seguridad y no puede ser eliminada.", "Operación Denegada");
            return;
        }

        bool confirm = _dialogService.Confirm(
            $"¿Está seguro de eliminar el usuario '{item.UserName}' del grabador de {item.StoreName}?\n\nEsta acción revocará sus credenciales inmediatamente en el NVR físico.",
            "Confirmar Eliminación de Cuenta");

        if (!confirm) return;

        IsLoading = true;
        StatusMessage = $"Eliminando usuario '{item.UserName}' de {item.StoreName}...";

        try
        {
            var (success, msg) = await _userService.DeleteUserAsync(item.StoreId, item.UserName);
            if (success)
            {
                // Remover inmediatamente de las colecciones locales para respuesta visual instantánea
                _allUsers.Remove(item);
                FilteredUsers.Remove(item);
                TotalAccounts = _allUsers.Count(u => !u.IsRetired);
                UpdateSelectedCount();

                // Recargar estado persistente en segundo plano
                await RefreshUsersListAsync();
                await RefreshAlertsListAsync();
                _dialogService.ShowMessage(msg, "Usuario Eliminado");
            }
            else
            {
                _dialogService.ShowError(msg, "Error al Eliminar");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al eliminar usuario {user}", item.UserName);
            _dialogService.ShowError(ex.Message, "Error de Conexión");
        }
        finally
        {
            IsLoading = false;
            StatusMessage = "Listo";
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedUsersAsync()
    {
        var selected = _allUsers.Where(u => u.IsSelected).ToList();
        
        // Si no hay casillas marcadas, pero hay una fila activa seleccionada en la tabla, ejecutamos la acción sobre ella
        if (selected.Count == 0)
        {
            if (SelectedUser != null && SelectedUser.CanDelete)
            {
                await DeleteSingleUserAsync(SelectedUser);
                return;
            }

            _dialogService.ShowMessage("Por favor seleccione un usuario o marque una o más casillas de verificación en la tabla.", "Ninguna Cuenta Seleccionada");
            return;
        }

        var protectedAdmin = selected.FirstOrDefault(u => string.Equals(u.UserName, "admin", StringComparison.OrdinalIgnoreCase));
        if (protectedAdmin != null)
        {
            _dialogService.ShowMessage(
                "Ha seleccionado la cuenta 'admin'. Por seguridad, las cuentas de administrador no pueden ser eliminadas masivamente.",
                "Cuenta Protegida");
            return;
        }

        bool confirm = _dialogService.Confirm(
            $"¿Está seguro de eliminar {selected.Count} cuenta(s) en sus respectivos grabadores?\n\nEsta acción revocará el acceso inmediatamente en cada NVR.",
            "Confirmar Borrado Masivo");

        if (!confirm) return;

        IsLoading = true;
        StatusMessage = $"Eliminando {selected.Count} cuentas concurrentemente...";

        try
        {
            var req = new BulkDeleteUsersRequest
            {
                Targets = selected.Select(s => (s.StoreId, s.UserName)).ToList()
            };

            IProgress<string> uiProgress = new Progress<string>(msg => StatusMessage = msg);
            var result = await _userService.BulkDeleteUsersAsync(req, (done, total, msg) =>
            {
                uiProgress.Report($"Progreso de borrado ({done}/{total}): {msg}");
            });

            // Remover elementos de la vista de inmediato
            foreach (var user in selected)
            {
                user.PropertyChanged -= OnUserItemPropertyChanged;
                _allUsers.Remove(user);
                FilteredUsers.Remove(user);
            }
            TotalAccounts = _allUsers.Count(u => !u.IsRetired);
            UpdateSelectedCount();

            // Sincronizar estado completo desde la base de datos
            await RefreshUsersListAsync();
            await RefreshAlertsListAsync();
            RefreshBulkReportState();

            _dialogService.ShowMessage(
                $"Operación completada:\n\n" +
                $"- Eliminadas con éxito: {result.SucceededCount}\n" +
                $"- Fallos: {result.FailedCount}\n" +
                $"- Omitidas / Protegidas: {result.SkippedCount}",
                "Borrado Masivo Finalizado");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en borrado masivo de usuarios");
            _dialogService.ShowError(ex.Message, "Error en Operación Masiva");
        }
        finally
        {
            IsLoading = false;
            StatusMessage = "Listo";
        }
    }

    public void ToggleAllUsersSelected(bool selectAll)
    {
        if (_isUpdatingAllUsers) return;
        _isUpdatingAllUsers = true;
        try
        {
            foreach (var u in FilteredUsers)
            {
                if (u.CanSelect)
                {
                    u.IsSelected = selectAll;
                }
            }
            UpdateSelectedCount();
            UpdateAreAllUsersSelectedState();
        }
        finally
        {
            _isUpdatingAllUsers = false;
        }
    }

    public void UpdateAreAllUsersSelectedState()
    {
        if (_isUpdatingAllUsers) return;
        _isUpdatingAllUsers = true;
        try
        {
            var selectable = FilteredUsers.Where(u => u.CanSelect).ToList();
            if (selectable.Count == 0)
            {
                AreAllUsersSelected = false;
                return;
            }

            var selectedCount = selectable.Count(u => u.IsSelected);
            if (selectedCount == selectable.Count)
            {
                AreAllUsersSelected = true;
            }
            else if (selectedCount == 0)
            {
                AreAllUsersSelected = false;
            }
            else
            {
                AreAllUsersSelected = null;
            }
        }
        finally
        {
            _isUpdatingAllUsers = false;
        }
    }

    [RelayCommand]
    public void SelectAllUsers(object? parameter)
    {
        bool select = parameter is bool b ? b : (parameter is string s && bool.TryParse(s, out var parsed) ? parsed : true);
        ToggleAllUsersSelected(select);
    }

    private void UpdateSelectedCount()
    {
        SelectedCount = _allUsers.Count(u => u.IsSelected);
        OnPropertyChanged(nameof(SelectedAuthorizableCount));
        OnPropertyChanged(nameof(CanExecuteAuthorizeAction));
        OnPropertyChanged(nameof(AuthorizeActionText));
    }

    partial void OnSearchTextChanged(string value) => ApplyFilters();
    partial void OnSelectedRoleFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedStatusFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedStoreFilterChanged(StoreEntity? value) => ApplyFilters();

    private void ApplyFilters()
    {
        var query = _allUsers.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var text = SearchText.Trim();
            query = query.Where(u => 
                u.UserName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                u.StoreName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                u.CreatedFromIp.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SelectedRoleFilter) && SelectedRoleFilter != "Todos")
        {
            query = query.Where(u => u.UserLevel.Equals(SelectedRoleFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (SelectedStatusFilter == "Historial de Retirados")
        {
            query = query.Where(u => u.IsRetired);
        }
        else
        {
            query = query.Where(u => !u.IsRetired);

            if (!string.IsNullOrWhiteSpace(SelectedStatusFilter))
            {
                if (SelectedStatusFilter.Contains("Temporal", StringComparison.OrdinalIgnoreCase) ||
                    SelectedStatusFilter.Contains("Sospechosos", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(u => !u.IsAuthorized);
                }
                else if (SelectedStatusFilter.Contains("Autorizados", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(u => u.IsAuthorized);
                }
            }
        }

        if (SelectedStoreFilter != null && !string.IsNullOrWhiteSpace(SelectedStoreFilter.Id))
        {
            query = query.Where(u => u.StoreId == SelectedStoreFilter.Id);
        }

        FilteredUsers.Clear();
        foreach (var item in query)
        {
            FilteredUsers.Add(item);
        }

        FilteredCount = FilteredUsers.Count;
        UpdateAreAllUsersSelectedState();
    }

    [RelayCommand]
    public void OpenExportHistory()
    {
        RequestOpenExportHistory?.Invoke();
    }
}
