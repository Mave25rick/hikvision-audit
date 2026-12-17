using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.NvrStatus;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del shell principal. Controla la navegación mediante Sidebar corporativo,
/// administra la barra de estado superior y sincroniza los badges métricos en tiempo real.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ILogger<MainViewModel> _logger;
    private readonly NavigationService _navigationService;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private string _title = "VideoRetention Pro";

    [ObservableProperty]
    private string _currentViewTitle = "Gestión de Grabadores y Tiendas";

    [ObservableProperty]
    private string _currentViewSubtitle = "Monitoreo en tiempo real de conectividad y administración de grabadores NVR";

    [ObservableProperty]
    private int _totalStores;

    [ObservableProperty]
    private int _onlineStores;

    [ObservableProperty]
    private int _offlineStores;

    [ObservableProperty]
    private bool _hasOfflineStores;

    [ObservableProperty]
    private int _pendingReviewsCount;

    [ObservableProperty]
    private bool _hasPendingReviews;

    [ObservableProperty]
    private int _alertsCount;

    [ObservableProperty]
    private bool _hasAlerts;

    [ObservableProperty]
    private bool _hasHighAlerts;

    [ObservableProperty]
    private string _networkStatusSummary = "Monitoreando red...";

    [ObservableProperty]
    private string _databaseStatusText = "SQL Server Conectado";

    public StoreManagementViewModel StoreManagementVM { get; }
    public AnalysisViewModel AnalysisVM { get; }
    public AnalysisReviewViewModel AnalysisReviewVM { get; }
    public ConsolidatedReportsViewModel ConsolidatedReportsVM { get; }
    public InventoryViewModel InventoryVM { get; }
    public HealthViewModel HealthVM { get; }
    public NvrUsersViewModel NvrUsersVM { get; }
    public SettingsViewModel SettingsVM { get; }

    public MainViewModel(
        StoreManagementViewModel storeManagementVM,
        AnalysisViewModel analysisVM,
        AnalysisReviewViewModel analysisReviewVM,
        ConsolidatedReportsViewModel consolidatedReportsVM,
        InventoryViewModel inventoryVM,
        HealthViewModel healthVM,
        NvrUsersViewModel nvrUsersVM,
        SettingsViewModel settingsVM,
        NavigationService navigationService,
        NetworkMonitorBackgroundService backgroundMonitor,
        ILogger<MainViewModel> logger,
        VideoRetentionPro.Application.Common.IEventAggregator? eventAggregator = null)
    {
        StoreManagementVM = storeManagementVM;
        AnalysisVM = analysisVM;
        AnalysisReviewVM = analysisReviewVM;
        ConsolidatedReportsVM = consolidatedReportsVM;
        InventoryVM = inventoryVM;
        HealthVM = healthVM;
        NvrUsersVM = nvrUsersVM;
        SettingsVM = settingsVM;
        _navigationService = navigationService;
        _logger = logger;

        // Registrar navegación para que los ViewModels hijos puedan cambiar de pestaña
        _navigationService.Register("Stores", () => SelectedTabIndex = 0);
        _navigationService.Register("Analysis", () => SelectedTabIndex = 1);
        _navigationService.Register("Review", () => SelectedTabIndex = 2);
        _navigationService.Register("Consolidated", () => SelectedTabIndex = 3);
        _navigationService.Register("Inventory", () => SelectedTabIndex = 4);
        _navigationService.Register("Health", () => SelectedTabIndex = 5);
        _navigationService.Register("Users", () => SelectedTabIndex = 6);
        _navigationService.Register("Settings", () => SelectedTabIndex = 7);

        _navigationService.RegisterViewModel<StoreManagementViewModel>("Stores");
        _navigationService.RegisterViewModel<AnalysisViewModel>("Analysis");
        _navigationService.RegisterViewModel<AnalysisReviewViewModel>("Review");
        _navigationService.RegisterViewModel<ConsolidatedReportsViewModel>("Consolidated");
        _navigationService.RegisterViewModel<InventoryViewModel>("Inventory");
        _navigationService.RegisterViewModel<HealthViewModel>("Health");
        _navigationService.RegisterViewModel<NvrUsersViewModel>("Users");
        _navigationService.RegisterViewModel<SettingsViewModel>("Settings");

        // Escuchar contadores agregados en el hilo UI desde StoreManagementVM
        StoreManagementVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(StoreManagementVM.AllStores) or 
                nameof(StoreManagementVM.TotalStoresCount) or 
                nameof(StoreManagementVM.OnlineStoresCount) or 
                nameof(StoreManagementVM.OfflineStoresCount))
            {
                UpdateMetricsFromStores();
            }
        };

        // Escuchar cambios en revisiones pendientes
        AnalysisReviewVM.PendingAnalyses.CollectionChanged += (s, e) =>
        {
            UpdatePendingReviewsCount();
        };

        // Escuchar cambios en alertas de salud
        HealthVM.Alerts.CollectionChanged += (s, e) =>
        {
            UpdateHealthAlertsCount();
        };

        eventAggregator?.Subscribe<VideoRetentionPro.Presentation.Events.DatabaseChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () =>
            {
                try
                {
                    var (provider, _) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings();
                    DatabaseStatusText = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.GetDisplayLabel(
                        provider,
                        VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.IsDemoMode);

                    using (var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(App.ServiceProvider))
                    {
                        var db = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(scope.ServiceProvider);
                        await VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.InitializeDatabaseAsync(db, provider);
                    }

                    await StoreManagementVM.LoadStoresCommand.ExecuteAsync(null);
                    await AnalysisReviewVM.LoadPendingAnalysesAsync();
                    await ConsolidatedReportsVM.LoadReportsAsync();
                    await InventoryVM.LoadStoresAsync();
                    await HealthVM.RefreshAlertsAsync();
                    await NvrUsersVM.LoadInitialDataAsync();
                    backgroundMonitor.TriggerImmediateCheck();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error al recargar módulos tras cambio de base de datos");
                }
            });
        });

        var (dbProvider, _) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings();
        DatabaseStatusText = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.GetDisplayLabel(
            dbProvider,
            VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.IsDemoMode);

        if (VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.IsDemoMode)
        {
            Title = "VideoRetention Pro (Demo)";
            NetworkStatusSummary = "Entorno de demostración (datos locales)";
        }

        UpdateViewHeader(0);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        UpdateViewHeader(value);
    }

    private void UpdateViewHeader(int tabIndex)
    {
        switch (tabIndex)
        {
            case 0:
                CurrentViewTitle = "Gestión de Grabadores y Tiendas";
                CurrentViewSubtitle = "Monitoreo en tiempo real de conectividad y administración de grabadores NVR";
                break;
            case 1:
                CurrentViewTitle = "Análisis de Retención";
                CurrentViewSubtitle = "Auditoría automatizada y cálculo de días de grabación por sucursal";
                break;
            case 2:
                CurrentViewTitle = "Revisión y Aprobación de Auditorías";
                CurrentViewSubtitle = "Validación técnica de grabaciones, edición manual de canales y aprobación";
                break;
            case 3:
                CurrentViewTitle = "Históricos y Reportes Consolidados";
                CurrentViewSubtitle = "Generación de reportes periódicos consolidados y exportación a Excel";
                break;
            case 4:
                CurrentViewTitle = "Inventario de Dispositivos";
                CurrentViewSubtitle = "Censo técnico de grabadores NVR, cámaras IP conectadas y discos duros HDD";
                break;
            case 5:
                CurrentViewTitle = "Diagnóstico de Salud y Alertas";
                CurrentViewSubtitle = "Detección temprana de cámaras caídas, anomalías en discos duros y desconexiones";
                break;
            case 6:
                CurrentViewTitle = "Usuarios y Accesos NVR";
                CurrentViewSubtitle = "Aprovisionamiento por cámara, borrado masivo seguro y auditoría forense de cuentas";
                break;
            case 7:
                CurrentViewTitle = "Configuración del Sistema";
                CurrentViewSubtitle = "Ajustes de timeouts, concurrencia, reintentos de red y parámetros globales";
                break;
        }
    }

    private void UpdateMetricsFromStores()
    {
        var all = StoreManagementVM.AllStores;
        var total = all.Count;
        var online = 0;
        var offline = 0;

        foreach (var s in all)
        {
            if (s.IsOnline) online++;
            else offline++;
        }

        TotalStores = total;
        OnlineStores = online;
        OfflineStores = offline;
        HasOfflineStores = offline > 0;

        NetworkStatusSummary = total > 0
            ? $"{online}/{total} Grabadores En Línea"
            : "Sin grabadores configurados";
    }

    private void UpdatePendingReviewsCount()
    {
        PendingReviewsCount = AnalysisReviewVM.PendingAnalyses.Count;
        HasPendingReviews = PendingReviewsCount > 0;
    }

    private void UpdateHealthAlertsCount()
    {
        AlertsCount = HealthVM.Alerts.Count;
        HasAlerts = AlertsCount > 0;
        HasHighAlerts = HealthVM.HasHighAlerts;
    }

    [RelayCommand]
    private void NavigateTo(int index)
    {
        SelectedTabIndex = index;
    }
}
