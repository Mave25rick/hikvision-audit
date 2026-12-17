using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.NvrStatus;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Events;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel para la gestión de tiendas/grabadores.
/// Extrae toda la lógica que estaba en StoreManagementForm.cs (753 líneas)
/// hacia un ViewModel limpio con MVVM.
/// </summary>
public partial class StoreManagementViewModel : ObservableObject, IDisposable
{
    private readonly IStoreService _storeService;
    private readonly IStoreGroupService _groupService;
    private readonly NvrStatusService _nvrStatusService;
    private readonly NetworkMonitorBackgroundService _backgroundMonitor;
    private readonly IEventAggregator _eventAggregator;
    private readonly IHikvisionApiService _apiService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<StoreManagementViewModel> _logger;
    private readonly IServiceProvider _serviceProvider;

    private readonly ObservableCollection<StoreItemViewModel> _allStores = new();

    /// <summary>Colección enlazada al DataGrid. Soporta filtrado vía CollectionView.</summary>
    public ObservableCollection<StoreItemViewModel> Stores { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _statusBarText = "Listo";

    [ObservableProperty]
    private StoreItemViewModel? _selectedStore;

    [ObservableProperty]
    private bool _hasSelection;

    public StoreManagementViewModel(
        IStoreService storeService,
        IStoreGroupService groupService,
        NvrStatusService nvrStatusService,
        NetworkMonitorBackgroundService backgroundMonitor,
        IEventAggregator eventAggregator,
        IHikvisionApiService apiService,
        IDialogService dialogService,
        ILogger<StoreManagementViewModel> logger,
        IServiceProvider serviceProvider)
    {
        _storeService = storeService;
        _groupService = groupService;
        _nvrStatusService = nvrStatusService;
        _backgroundMonitor = backgroundMonitor;
        _eventAggregator = eventAggregator;
        _apiService = apiService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;

        // Suscripción al monitor de red
        _backgroundMonitor.NvrStatusChanged += OnNvrStatusChanged;

        // Carga inicial
        _ = LoadStoresAsync();
        _backgroundMonitor.TriggerImmediateCheck();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedStoreChanged(StoreItemViewModel? value)
    {
        HasSelection = value != null;
    }

    [ObservableProperty]
    private bool? _areAllStoresEnabled = true;

    private bool _isUpdatingAllStores;

    partial void OnAreAllStoresEnabledChanged(bool? value)
    {
        if (_isUpdatingAllStores || !value.HasValue) return;
        _ = ToggleAllStoresEnabledAsync(value.Value);
    }

    // ========== Carga y Filtrado ==========

    public IReadOnlyList<StoreItemViewModel> AllStores => _allStores;
    public int TotalStoresCount => _allStores.Count;
    public int OnlineStoresCount => _allStores.Count(s => s.IsOnline);
    public int OfflineStoresCount => _allStores.Count(s => !s.IsOnline);

    [RelayCommand]
    public async Task ToggleAllStoresEnabledAsync(bool enableAll)
    {
        if (_isUpdatingAllStores) return;
        _isUpdatingAllStores = true;

        try
        {
            var targetList = Stores.Count > 0 ? Stores.ToList() : _allStores.ToList();
            var modifiedEntities = new List<StoreEntity>();

            foreach (var store in targetList)
            {
                if (store.Enabled != enableAll)
                {
                    store.SetEnabledDirect(enableAll);
                    modifiedEntities.Add(store.Entity);
                }
            }

            if (modifiedEntities.Count > 0)
            {
                foreach (var entity in modifiedEntities)
                {
                    await _storeService.UpdateStoreAsync(entity);
                }

                _eventAggregator.Publish(new ConfigurationChangedEventArgs());
                _backgroundMonitor.TriggerImmediateCheck();
            }

            NotifyStoreCountsChanged();
            UpdateAreAllStoresEnabledState();
            _logger.LogInformation("Selección masiva de tiendas: {Count} actualizadas a Habilitada={State}", 
                modifiedEntities.Count, enableAll);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cambiar estado masivo de tiendas");
            _dialogService.ShowError($"Error al actualizar tiendas: {ex.Message}", "Error");
        }
        finally
        {
            _isUpdatingAllStores = false;
        }
    }

    public void UpdateAreAllStoresEnabledState()
    {
        if (_isUpdatingAllStores) return;

        var list = Stores.Count > 0 ? Stores : _allStores;
        _isUpdatingAllStores = true;
        try
        {
            if (list.Count == 0)
            {
                AreAllStoresEnabled = false;
                return;
            }

            var enabledCount = list.Count(s => s.Enabled);
            if (enabledCount == list.Count)
            {
                AreAllStoresEnabled = true;
            }
            else if (enabledCount == 0)
            {
                AreAllStoresEnabled = false;
            }
            else
            {
                AreAllStoresEnabled = null;
            }
        }
        finally
        {
            _isUpdatingAllStores = false;
        }
    }

    [RelayCommand]
    private async Task LoadStoresAsync()
    {
        try
        {
            var stores = await _storeService.GetAllStoresAsync();

            _allStores.Clear();
            foreach (var store in stores)
            {
                _allStores.Add(new StoreItemViewModel(store, async item =>
                {
                    await ToggleEnabledAsync(item);
                    UpdateAreAllStoresEnabledState();
                }));
            }

            ApplyFilter();
            NotifyStoreCountsChanged();
            UpdateAreAllStoresEnabledState();
            _logger.LogInformation("Cargadas {Count} tiendas.", _allStores.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando tiendas.");
            _dialogService.ShowError($"Error cargando tiendas: {ex.Message}", "Error");
        }
    }

    private void NotifyStoreCountsChanged()
    {
        OnPropertyChanged(nameof(AllStores));
        OnPropertyChanged(nameof(TotalStoresCount));
        OnPropertyChanged(nameof(OnlineStoresCount));
        OnPropertyChanged(nameof(OfflineStoresCount));
    }

    private void ApplyFilter()
    {
        var filter = SearchText.Trim();

        var matches = string.IsNullOrWhiteSpace(filter)
            ? _allStores
            : new ObservableCollection<StoreItemViewModel>(
                _allStores.Where(s =>
                    s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    s.Ip.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    s.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase)));

        Stores.Clear();
        foreach (var match in matches)
        {
            Stores.Add(match);
        }

        UpdateAreAllStoresEnabledState();
    }

    // ========== CRUD ==========

    [RelayCommand]
    private async Task NewStoreAsync()
    {
        try
        {
            var entities = _allStores.Select(vm => vm.Entity).ToList();
            var groups = await _groupService.GetAllGroupsAsync();

            var appSettings = _serviceProvider.GetService<AppSettings>();
            var vm = new StoreEditViewModel(null, entities, groups, _dialogService, appSettings);
            var window = new Views.StoreEditWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            if (window.ShowDialog() == true)
            {
                await _storeService.CreateStoreAsync(vm.Store);
                await LoadStoresAsync();
                _eventAggregator.Publish(new ConfigurationChangedEventArgs());
                CheckStoreStatusInBackground(vm.Store.Id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creando nueva tienda");
            _dialogService.ShowError($"Error creando tienda: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task EditStoreAsync()
    {
        try
        {
            if (SelectedStore == null) return;

            var entities = _allStores.Select(x => x.Entity).ToList();
            var groups = await _groupService.GetAllGroupsAsync();

            var appSettings = _serviceProvider.GetService<AppSettings>();
            var vm = new StoreEditViewModel(SelectedStore.Entity, entities, groups, _dialogService, appSettings);
            var window = new Views.StoreEditWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            if (window.ShowDialog() == true)
            {
                await _storeService.UpdateStoreAsync(vm.Store);

                var config = Domain.ValueObjects.NvrConfig.FromStore(vm.Store);
                _apiService.ClearClientCache(config);

                await LoadStoresAsync();
                _eventAggregator.Publish(new ConfigurationChangedEventArgs());
                CheckStoreStatusInBackground(vm.Store.Id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error editando tienda");
            _dialogService.ShowError($"Error editando tienda: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task DeleteStoreAsync()
    {
        try
        {
            if (SelectedStore == null) return;

            if (!_dialogService.Confirm($"¿Eliminar tienda {SelectedStore.Name}?", "Confirmar"))
                return;

            var config = Domain.ValueObjects.NvrConfig.FromStore(SelectedStore.Entity);
            _apiService.ClearClientCache(config);

            await _storeService.DeleteStoreAsync(SelectedStore.Id);
            await LoadStoresAsync();
            _eventAggregator.Publish(new ConfigurationChangedEventArgs());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error eliminando tienda");
            _dialogService.ShowError($"Error eliminando tienda: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadStoresAsync();
        _backgroundMonitor.TriggerImmediateCheck();
    }

    [RelayCommand]
    private async Task ManageGroupsAsync()
    {
        try
        {
            var logger = _serviceProvider.GetRequiredService<ILogger<StoreGroupManagementViewModel>>();
            var vm = new StoreGroupManagementViewModel(_groupService, _dialogService, logger);
            var window = new Views.StoreGroupManagementWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            window.ShowDialog();
            await LoadStoresAsync();
            _eventAggregator.Publish(new ConfigurationChangedEventArgs());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo gestión de grupos");
            _dialogService.ShowError($"Error abriendo gestión de grupos: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void ViewUsers()
    {
        if (SelectedStore == null) return;

        try
        {
            var logger = _serviceProvider.GetRequiredService<ILogger<NvrUserListViewModel>>();
            var vm = new NvrUserListViewModel(SelectedStore.Entity, _apiService, _dialogService, logger, initialTabIndex: 0);
            var window = new Views.NvrUserListWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo visor de usuarios");
            _dialogService.ShowError($"Error abriendo visor de usuarios: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void ViewStorage()
    {
        if (SelectedStore == null) return;

        try
        {
            var logger = _serviceProvider.GetRequiredService<ILogger<NvrUserListViewModel>>();
            var vm = new NvrUserListViewModel(SelectedStore.Entity, _apiService, _dialogService, logger, initialTabIndex: 2);
            var window = new Views.NvrUserListWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo visor de almacenamiento");
            _dialogService.ShowError($"Error abriendo visor de almacenamiento: {ex.Message}", "Error");
        }
    }

    // ========== Acciones de Contexto ==========

    [RelayCommand]
    private async Task CheckStatusAsync()
    {
        if (SelectedStore == null) return;

        try
        {
            StatusBarText = "Verificando estado...";

            await _nvrStatusService.CheckStoresStatusWithProgressAsync(
                new List<StoreEntity> { SelectedStore.Entity },
                (storeId, isOnline, sessionCount) =>
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        var vm = _allStores.FirstOrDefault(x => x.Id == storeId);
                        vm?.UpdateStatus(isOnline, sessionCount);
                    });
                });

            StatusBarText = "Verificación completada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verificando estado");
            _dialogService.ShowError($"Error verificando estado: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void OpenWebConfig()
    {
        if (SelectedStore == null) return;

        try
        {
            var port = SelectedStore.Port == 8000 ? 80 : SelectedStore.Port;
            var url = $"{SelectedStore.Entity.Protocol}://{SelectedStore.Ip}:{port}";
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"Error abriendo navegador: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task DiagnoseAsync()
    {
        if (SelectedStore == null) return;

        try
        {
            StatusBarText = $"Ejecutando diagnóstico para {SelectedStore.Name}...";
            var report = await _apiService.DiagnoseSessionConnectivityAsync(SelectedStore.Entity);
            StatusBarText = "Diagnóstico completado.";
            _dialogService.ShowMessage(report, "Resultado del Diagnóstico");
        }
        catch (Exception ex)
        {
            StatusBarText = "Error en diagnóstico.";
            _logger.LogError(ex, "Error diagnosticando tienda");
            _dialogService.ShowError($"Error diagnosticando tienda: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task PingStoreAsync()
    {
        if (SelectedStore == null) return;

        try
        {
            StatusBarText = $"Haciendo ping a {SelectedStore.Ip}...";
            var result = await _nvrStatusService.PingStoreAsync(SelectedStore.Ip);

            var status = result.IsReachable ? "ALCANZABLE" : "NO ALCANZABLE";
            var message = $"Tienda: {SelectedStore.Name}\nIP: {SelectedStore.Ip}\n\nEstado: {status}";

            if (result.IsReachable)
                message += $"\nTiempo de respuesta: {result.RoundtripTime} ms";
            else
                message += $"\nError: {result.ErrorMessage}";

            _dialogService.ShowMessage(message, "Resultado del Ping");
            StatusBarText = "Listo";
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"Error ejecutando ping: {ex.Message}", "Error");
            StatusBarText = "Listo";
        }
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(StoreItemViewModel store)
    {
        try
        {
            await _storeService.UpdateStoreAsync(store.Entity);
            _eventAggregator.Publish(new ConfigurationChangedEventArgs());
            _backgroundMonitor.TriggerImmediateCheck();
            NotifyStoreCountsChanged();
            _logger.LogInformation("Estado de tienda {Id} ({Name}) actualizado: Habilitada={Enabled}", 
                store.Id, store.Name, store.Enabled);
        }
        catch (Exception ex)
        {
            store.SetEnabledDirect(!store.Enabled);
            _logger.LogError(ex, "Error actualizando estado de tienda {Id}", store.Id);
            _dialogService.ShowError($"Error actualizando estado de tienda: {ex.Message}", "Error");
        }
    }

    // ========== Monitor de Red ==========

    private void OnNvrStatusChanged(object? sender, NvrStatusChangedEventArgs e)
    {
        try
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
            {
                var vm = _allStores.FirstOrDefault(x => x.Id == e.StoreId);
                vm?.UpdateStatus(e.IsOnline, e.SessionCount);
                NotifyStoreCountsChanged();
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error actualizando vista tras cambio de estado de red");
        }
    }

    private void CheckStoreStatusInBackground(string storeId)
    {
        var vm = _allStores.FirstOrDefault(x => x.Id == storeId);
        if (vm == null) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await _nvrStatusService.CheckStoresStatusWithProgressAsync(
                    new List<StoreEntity> { vm.Entity },
                    (id, isOnline, sessionCount) =>
                    {
                        _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
                        {
                            var target = _allStores.FirstOrDefault(x => x.Id == id);
                            target?.UpdateStatus(isOnline, sessionCount);
                            NotifyStoreCountsChanged();
                        });
                    });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error auto-check en background tienda {Id}", storeId);
            }
        });
    }

    public void Dispose()
    {
        _backgroundMonitor.NvrStatusChanged -= OnNvrStatusChanged;
    }
}

/// <summary>
/// ViewModel para una tienda individual en la tabla.
/// Reemplaza el StoreViewModel anterior basado en System.Drawing.
/// </summary>
public partial class StoreItemViewModel : ObservableObject
{
    private StoreEntity _store;
    private readonly Func<StoreItemViewModel, Task>? _onEnabledToggled;
    private bool _isUpdatingInternally;

    public StoreItemViewModel(StoreEntity store, Func<StoreItemViewModel, Task>? onEnabledToggled = null)
    {
        _store = store;
        _onEnabledToggled = onEnabledToggled;
        _enabled = store.Enabled;
        UpdateStatusDisplay();
    }

    public StoreEntity Entity => _store;
    public string Id => _store.Id;
    public string Name => _store.Name;
    public string GroupName => _store.Group?.Name ?? "Sin grupo";
    public string DeviceType => string.IsNullOrWhiteSpace(_store.DeviceType) ? "NVR" : _store.DeviceType;
    public string Ip => _store.Ip;
    public int Port => _store.Port;
    public bool IsOnline => _store.IsOnline;

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private string _statusText = "-";

    [ObservableProperty]
    private string _sessionCountText = "-";

    partial void OnEnabledChanged(bool value)
    {
        if (_store.Enabled != value)
        {
            _store.Enabled = value;
            if (!_isUpdatingInternally)
            {
                _ = _onEnabledToggled?.Invoke(this);
            }
        }
    }

    public void SetEnabledDirect(bool value)
    {
        _isUpdatingInternally = true;
        try
        {
            _store.Enabled = value;
            Enabled = value;
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    public void UpdateFromEntity(StoreEntity store)
    {
        _isUpdatingInternally = true;
        try
        {
            _store = store;
            Enabled = store.Enabled;
            UpdateStatusDisplay();
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(GroupName));
            OnPropertyChanged(nameof(Ip));
            OnPropertyChanged(nameof(Port));
        }
        finally
        {
            _isUpdatingInternally = false;
        }
    }

    public void UpdateStatus(bool isOnline, int? sessionCount)
    {
        _store.IsOnline = isOnline;
        _store.LastOnlineCheck = DateTime.UtcNow;
        if (sessionCount.HasValue) _store.ActiveSessionCount = sessionCount;
        UpdateStatusDisplay();
        OnPropertyChanged(nameof(IsOnline));
    }

    private void UpdateStatusDisplay()
    {
        StatusText = _store.IsOnline ? "EN LÍNEA" : (_store.LastOnlineCheck.HasValue ? "FUERA DE LÍNEA" : "-");
        SessionCountText = _store.IsOnline && _store.ActiveSessionCount.HasValue ? $"{_store.ActiveSessionCount} Usr" : "-";
    }
}
