using System;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Services;
using VideoRetentionPro.Presentation.Views;

namespace VideoRetentionPro.Presentation.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsManager _settingsManager;
    private readonly IDialogService _dialogService;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<SettingsViewModel> _logger;

    // 1. Auditoría y Análisis de Retención
    [ObservableProperty]
    private int _monthsBack = 12;

    [ObservableProperty]
    private int _targetRetentionDays = 30;

    [ObservableProperty]
    private int _timeoutSeconds = 120;

    [ObservableProperty]
    private int _maxRetries = 2;

    [ObservableProperty]
    private int _interRequestDelayMs = 10;

    [ObservableProperty]
    private bool _skipNoVideo = true;

    // Validación de Integridad y Continuidad
    public System.Collections.ObjectModel.ObservableCollection<string> IntegrityModes { get; } = new()
    {
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity,
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayFast,
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayDeepAudit
    };

    [ObservableProperty]
    private string _selectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity;

    [ObservableProperty]
    private int _maxDeepAuditDays = 60;

    // 2. Rendimiento y Concurrencia
    [ObservableProperty]
    private int _maxParallelStores = 4;

    [ObservableProperty]
    private int _maxConnectionsPerServer = 2;

    // 3. Monitoreo de Red y Heartbeat
    [ObservableProperty]
    private bool _enableNetworkMonitor = true;

    [ObservableProperty]
    private int _networkCheckIntervalSeconds = 8;

    [ObservableProperty]
    private int _pingTimeoutMs = 3000;

    // 4. Valores Predeterminados para Nuevos Grabadores
    [ObservableProperty]
    private string _defaultNvrUsername = "admin";

    [ObservableProperty]
    private int _defaultNvrPort = 80;

    // 5. Rutas de Exportación
    [ObservableProperty]
    private string _defaultExportPath = string.Empty;

    // 6. Base de Datos
    [ObservableProperty]
    private string _databaseInfo = "Cargando información de base de datos...";

    private readonly VideoRetentionPro.Application.Common.IEventAggregator? _eventAggregator;

    public SettingsViewModel(
        AppSettingsManager settingsManager,
        IDialogService dialogService,
        ILoggerFactory loggerFactory,
        ILogger<SettingsViewModel> logger,
        VideoRetentionPro.Application.Common.IEventAggregator? eventAggregator = null)
    {
        _settingsManager = settingsManager;
        _dialogService = dialogService;
        _loggerFactory = loggerFactory;
        _logger = logger;
        _eventAggregator = eventAggregator;

        LoadSettings();
        LoadDatabaseInfo();
    }

    private void LoadSettings()
    {
        try
        {
            var s = _settingsManager.CurrentSettings;
            MonthsBack = s.MonthsBack;
            TargetRetentionDays = s.TargetRetentionDays;
            SkipNoVideo = s.SkipNoVideo;
            TimeoutSeconds = s.TimeoutSeconds;
            MaxRetries = s.MaxRetries;
            MaxParallelStores = s.MaxParallelStores;
            InterRequestDelayMs = s.InterRequestDelayMs;
            MaxConnectionsPerServer = s.MaxConnectionsPerServer;
            EnableNetworkMonitor = s.EnableNetworkMonitor;
            NetworkCheckIntervalSeconds = s.NetworkCheckIntervalSeconds;
            PingTimeoutMs = s.PingTimeoutMs;
            DefaultNvrUsername = s.DefaultNvrUsername;
            DefaultNvrPort = s.DefaultNvrPort;
            DefaultExportPath = s.DefaultExportPath;
            SelectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(s.AnalysisIntegrityMode);
            MaxDeepAuditDays = s.MaxDeepAuditDays;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar configuración");
        }
    }

    private void LoadDatabaseInfo()
    {
        try
        {
            var (provider, connStr) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings();
            if (string.IsNullOrWhiteSpace(connStr))
            {
                DatabaseInfo = "No se encontró cadena de conexión en appsettings.json";
                return;
            }

            if (string.Equals(provider, VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlite, StringComparison.OrdinalIgnoreCase))
            {
                var sqliteBuilder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connStr);
                DatabaseInfo = $"SQLite Local | Archivo: {sqliteBuilder.DataSource}";
                return;
            }

            var builder = new SqlConnectionStringBuilder(connStr);
            var auth = builder.IntegratedSecurity ? "Autenticación de Windows" : $"Usuario SQL: {builder.UserID}";
            DatabaseInfo = $"Servidor: {builder.DataSource} | Base de Datos: {builder.InitialCatalog} | {auth}";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo interpretar la cadena de conexión de la base de datos");
            DatabaseInfo = "Cadena de conexión configurada con formato personalizado";
        }
    }

    [RelayCommand]
    private void BrowseExportPath()
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Seleccionar Carpeta Predeterminada para Exportaciones",
                InitialDirectory = !string.IsNullOrWhiteSpace(DefaultExportPath) && Directory.Exists(DefaultExportPath)
                    ? DefaultExportPath
                    : null
            };

            if (dialog.ShowDialog() == true)
            {
                DefaultExportPath = dialog.FolderName;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo selector de carpeta");
            _dialogService.ShowError($"Error al seleccionar carpeta: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void OpenDatabaseConfig()
    {
        try
        {
            var vm = new DatabaseConfigViewModel(
                _dialogService,
                _loggerFactory.CreateLogger<DatabaseConfigViewModel>(),
                showCancel: true);

            var window = new DatabaseConfigWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            if (window.ShowDialog() == true)
            {
                LoadDatabaseInfo();
                _eventAggregator?.Publish(new VideoRetentionPro.Presentation.Events.DatabaseChangedEventArgs());
                _dialogService.ShowMessage("La configuración de base de datos se ha actualizado exitosamente.", "Base de Datos");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo ventana de configuración de base de datos");
            _dialogService.ShowError($"Error abriendo configuración de BD: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void SaveSettings()
    {
        try
        {
            var updated = new AppSettings
            {
                MonthsBack = MonthsBack,
                TargetRetentionDays = TargetRetentionDays,
                SkipNoVideo = SkipNoVideo,
                TimeoutSeconds = TimeoutSeconds,
                MaxRetries = MaxRetries,
                MaxParallelStores = MaxParallelStores,
                InterRequestDelayMs = InterRequestDelayMs,
                MaxConnectionsPerServer = MaxConnectionsPerServer,
                EnableNetworkMonitor = EnableNetworkMonitor,
                NetworkCheckIntervalSeconds = NetworkCheckIntervalSeconds,
                PingTimeoutMs = PingTimeoutMs,
                DefaultNvrUsername = DefaultNvrUsername,
                DefaultNvrPort = DefaultNvrPort,
                DefaultExportPath = DefaultExportPath,
                AnalysisIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.FromDisplay(SelectedIntegrityMode),
                MaxDeepAuditDays = MaxDeepAuditDays
            };

            _settingsManager.SaveSettings(updated);
            _dialogService.ShowMessage("Configuración guardada exitosamente.", "Guardado");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al guardar configuración");
            _dialogService.ShowError($"Error al guardar configuración: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        MonthsBack = 12;
        TargetRetentionDays = 30;
        SkipNoVideo = true;
        TimeoutSeconds = 120;
        MaxRetries = 2;
        MaxParallelStores = 4;
        InterRequestDelayMs = 10;
        MaxConnectionsPerServer = 2;
        EnableNetworkMonitor = true;
        NetworkCheckIntervalSeconds = 8;
        PingTimeoutMs = 3000;
        DefaultNvrUsername = "admin";
        DefaultNvrPort = 80;
        DefaultExportPath = string.Empty;
        SelectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity;
        MaxDeepAuditDays = 60;
    }

    [ObservableProperty]
    private int _selectedCategoryIndex = 0;

    /// <summary>
    /// Cambia la sección activa dentro del panel lateral de configuración.
    /// </summary>
    [RelayCommand]
    private void SelectCategory(string indexStr)
    {
        if (int.TryParse(indexStr, out var index))
        {
            SelectedCategoryIndex = index;
        }
    }

    public bool IsSmartContinuitySelected => SelectedIntegrityMode == VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity;
    public bool IsFastSelected => SelectedIntegrityMode == VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayFast;
    public bool IsDeepAuditSelected => SelectedIntegrityMode == VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayDeepAudit;

    partial void OnSelectedIntegrityModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsSmartContinuitySelected));
        OnPropertyChanged(nameof(IsFastSelected));
        OnPropertyChanged(nameof(IsDeepAuditSelected));
    }

    /// <summary>
    /// Establece el modo de verificación de continuidad de grabaciones.
    /// </summary>
    [RelayCommand]
    private void SetIntegrityMode(string mode)
    {
        SelectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(mode);
    }

    [RelayCommand]
    public void IncreaseMonthsBack() { if (MonthsBack < 60) MonthsBack++; }

    [RelayCommand]
    public void DecreaseMonthsBack() { if (MonthsBack > 1) MonthsBack--; }

    [RelayCommand]
    public void IncreaseTargetRetentionDays() { if (TargetRetentionDays < 365) TargetRetentionDays++; }

    [RelayCommand]
    public void DecreaseTargetRetentionDays() { if (TargetRetentionDays > 1) TargetRetentionDays--; }

    [RelayCommand]
    public void IncreaseTimeoutSeconds() { if (TimeoutSeconds < 300) TimeoutSeconds += 5; }

    [RelayCommand]
    public void DecreaseTimeoutSeconds() { if (TimeoutSeconds > 5) TimeoutSeconds -= 5; }

    [RelayCommand]
    public void IncreaseMaxRetries() { if (MaxRetries < 10) MaxRetries++; }

    [RelayCommand]
    public void DecreaseMaxRetries() { if (MaxRetries > 0) MaxRetries--; }

    [RelayCommand]
    public void IncreaseInterRequestDelayMs() { if (InterRequestDelayMs < 1000) InterRequestDelayMs += 10; }

    [RelayCommand]
    public void DecreaseInterRequestDelayMs() { if (InterRequestDelayMs >= 10) InterRequestDelayMs -= 10; }

    [RelayCommand]
    public void IncreaseMaxDeepAuditDays() { if (MaxDeepAuditDays < 365) MaxDeepAuditDays += 10; }

    [RelayCommand]
    public void DecreaseMaxDeepAuditDays() { if (MaxDeepAuditDays > 10) MaxDeepAuditDays -= 10; }

    [RelayCommand]
    public void IncreaseMaxParallelStores() { if (MaxParallelStores < 20) MaxParallelStores++; }

    [RelayCommand]
    public void DecreaseMaxParallelStores() { if (MaxParallelStores > 1) MaxParallelStores--; }

    [RelayCommand]
    public void IncreaseMaxConnectionsPerServer() { if (MaxConnectionsPerServer < 10) MaxConnectionsPerServer++; }

    [RelayCommand]
    public void DecreaseMaxConnectionsPerServer() { if (MaxConnectionsPerServer > 1) MaxConnectionsPerServer--; }

    [RelayCommand]
    public void IncreaseNetworkCheckIntervalSeconds() { if (NetworkCheckIntervalSeconds < 120) NetworkCheckIntervalSeconds += 2; }

    [RelayCommand]
    public void DecreaseNetworkCheckIntervalSeconds() { if (NetworkCheckIntervalSeconds > 2) NetworkCheckIntervalSeconds -= 2; }

    [RelayCommand]
    public void IncreasePingTimeoutMs() { if (PingTimeoutMs < 10000) PingTimeoutMs += 500; }

    [RelayCommand]
    public void DecreasePingTimeoutMs() { if (PingTimeoutMs > 500) PingTimeoutMs -= 500; }

    [RelayCommand]
    public void IncreaseDefaultNvrPort() { if (DefaultNvrPort < 65535) DefaultNvrPort++; }

    [RelayCommand]
    public void DecreaseDefaultNvrPort() { if (DefaultNvrPort > 1) DefaultNvrPort--; }
}
