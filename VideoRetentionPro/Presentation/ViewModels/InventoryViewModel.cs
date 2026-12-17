using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VideoRetentionPro.Application.Inventory;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del inventario consolidado de hardware (grabadores NVR/DVR, cámaras IP/analógicas y discos S.M.A.R.T.).
/// </summary>
public partial class InventoryViewModel : ObservableObject
{
    private readonly IStoreService _storeService;
    private readonly InventoryService _inventoryService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<InventoryViewModel> _logger;
    private readonly Domain.ValueObjects.AppSettings? _appSettings;

    private static readonly StoreEntity AllStoresOption = new()
    {
        Id = "__ALL__",
        Name = "Todas las tiendas (Lista completa)"
    };

    private Dictionary<string, StoreEntity> _storesById = new(StringComparer.OrdinalIgnoreCase);
    private List<RecorderRowViewModel> _allRecorders = new();
    private List<CameraRowViewModel> _allCameras = new();
    private List<DiskRowViewModel> _allDisks = new();

    public ObservableCollection<StoreEntity> Stores { get; } = new();
    public ObservableCollection<RecorderRowViewModel> Recorders { get; } = new();
    public ObservableCollection<CameraRowViewModel> Cameras { get; } = new();
    public ObservableCollection<DiskRowViewModel> Disks { get; } = new();

    [ObservableProperty]
    private StoreEntity? _selectedStore;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _statusText = "Listo";

    [ObservableProperty]
    private bool _isScanning;

    private readonly VideoRetentionPro.Application.Common.IEventAggregator? _eventAggregator;
    private System.Threading.CancellationTokenSource? _inventoryLoadCts;
    private object? _lastSelectedAsset;

    public bool IsAllStoresSelected => SelectedStore?.Id == AllStoresOption.Id;

    public InventoryViewModel(
        IStoreService storeService,
        InventoryService inventoryService,
        IDialogService dialogService,
        ILogger<InventoryViewModel> logger,
        Domain.ValueObjects.AppSettings? appSettings = null,
        VideoRetentionPro.Application.Common.IEventAggregator? eventAggregator = null)
    {
        _storeService = storeService;
        _inventoryService = inventoryService;
        _dialogService = dialogService;
        _logger = logger;
        _appSettings = appSettings;
        _eventAggregator = eventAggregator;

        _eventAggregator?.Subscribe<VideoRetentionPro.Presentation.Events.ConfigurationChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () => await LoadStoresAsync());
        });

        _ = LoadStoresAsync();
    }

    partial void OnSelectedStoreChanged(StoreEntity? value)
    {
        _inventoryLoadCts?.Cancel();
        _inventoryLoadCts?.Dispose();
        _inventoryLoadCts = null;

        OnPropertyChanged(nameof(IsAllStoresSelected));
        if (value != null)
        {
            _inventoryLoadCts = new System.Threading.CancellationTokenSource();
            _ = LoadStoreInventoryAsync(value.Id, _inventoryLoadCts.Token);
        }
        else
        {
            _allRecorders.Clear();
            _allCameras.Clear();
            _allDisks.Clear();
            Recorders.Clear();
            Cameras.Clear();
            Disks.Clear();
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        ApplySearchFilter();
    }

    [RelayCommand]
    public async Task LoadStoresAsync()
    {
        try
        {
            var stores = (await _storeService.GetAllStoresAsync()).OrderBy(s => s.Name).ToList();
            _storesById = stores.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

            Stores.Clear();
            if (stores.Count > 0)
            {
                Stores.Add(AllStoresOption);
                foreach (var store in stores)
                {
                    Stores.Add(store);
                }

                SelectedStore = AllStoresOption;
            }
            else
            {
                StatusText = "No hay tiendas configuradas.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar tiendas para inventario");
            _dialogService.ShowError($"Error al cargar tiendas: {ex.Message}", "Error");
        }
    }

    [ObservableProperty]
    private bool _showRetiredEquipment = false;

    [ObservableProperty]
    private RecorderRowViewModel? _selectedRecorder;

    [ObservableProperty]
    private CameraRowViewModel? _selectedCamera;

    [ObservableProperty]
    private DiskRowViewModel? _selectedDisk;

    public string RecordersHeaderText => $"Grabadores NVR / DVR ({Recorders.Count})";

    public string CamerasHeaderText => SelectedRecorder != null
        ? $"Cámaras Conectadas — {SelectedRecorder.StoreName} ({Cameras.Count})"
        : $"Cámaras Conectadas ({Cameras.Count})";

    public string DisksHeaderText => SelectedRecorder != null
        ? $"Discos Duros S.M.A.R.T. — {SelectedRecorder.StoreName} ({Disks.Count})"
        : $"Discos Duros S.M.A.R.T. ({Disks.Count})";

    partial void OnSelectedRecorderChanged(RecorderRowViewModel? value)
    {
        if (value != null) _lastSelectedAsset = value;
        UpdateDetailsForSelectedRecorder();
    }

    partial void OnSelectedCameraChanged(CameraRowViewModel? value)
    {
        if (value != null) _lastSelectedAsset = value;
    }

    partial void OnSelectedDiskChanged(DiskRowViewModel? value)
    {
        if (value != null) _lastSelectedAsset = value;
    }

    partial void OnShowRetiredEquipmentChanged(bool value)
    {
        if (SelectedStore != null)
        {
            _inventoryLoadCts?.Cancel();
            _inventoryLoadCts?.Dispose();
            _inventoryLoadCts = new System.Threading.CancellationTokenSource();
            _ = LoadStoreInventoryAsync(SelectedStore.Id, _inventoryLoadCts.Token);
        }
    }

    public async Task LoadStoreInventoryAsync(string storeId, System.Threading.CancellationToken ct = default)
    {
        try
        {
            bool isAll = storeId == AllStoresOption.Id;
            var inv = isAll
                ? await _inventoryService.GetAllInventoryAsync()
                : await _inventoryService.GetInventoryAsync(storeId);

            if (ct.IsCancellationRequested || SelectedStore?.Id != storeId)
                return;

            _allRecorders.Clear();
            _allCameras.Clear();
            _allDisks.Clear();
            Recorders.Clear();
            Cameras.Clear();
            Disks.Clear();

            if (inv == null)
            {
                StatusText = "Sin inventario previo. Presione 'Escanear Tienda' o 'Escanear Todas' para descubrir equipos.";
                return;
            }

            string ResolveStoreName(string sId) =>
                _storesById.TryGetValue(sId, out var st) ? st.Name : sId;

            string ResolveStoreIp(string sId) =>
                _storesById.TryGetValue(sId, out var st) && !string.IsNullOrWhiteSpace(st.Ip) ? st.Ip : "-";

            var recordersSource = (ShowRetiredEquipment ? inv.Recorders : inv.Recorders.Where(r => !r.IsRetired))
                .OrderBy(r => ResolveStoreName(r.StoreId), StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(r => r.IsCurrentlyDetected);

            foreach (var r in recordersSource)
            {
                _allRecorders.Add(new RecorderRowViewModel
                {
                    Id = r.Id,
                    StoreId = r.StoreId,
                    StoreName = ResolveStoreName(r.StoreId),
                    Model = string.IsNullOrWhiteSpace(r.Model) ? "-" : r.Model,
                    Firmware = string.IsNullOrWhiteSpace(r.FirmwareVersion) ? "-" : r.FirmwareVersion,
                    Serial = string.IsNullOrWhiteSpace(r.SerialNumber) ? "-" : r.SerialNumber,
                    MacAddress = string.IsNullOrWhiteSpace(r.MacAddress) ? "-" : r.MacAddress,
                    Ip = ResolveStoreIp(r.StoreId),
                    DeviceType = string.IsNullOrWhiteSpace(r.DeviceType) ? "NVR" : r.DeviceType,
                    IsCurrentlyDetected = r.IsCurrentlyDetected,
                    IsRetired = r.IsRetired,
                    LastSeenText = r.LastSeen.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                    Notes = r.Notes ?? string.Empty
                });
            }

            var camerasSource = (ShowRetiredEquipment ? inv.Cameras : inv.Cameras.Where(c => !c.IsRetired))
                .OrderBy(c => ResolveStoreName(c.StoreId), StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.ChannelNumber);

            foreach (var c in camerasSource)
            {
                _allCameras.Add(new CameraRowViewModel
                {
                    Id = c.Id,
                    StoreId = c.StoreId,
                    StoreName = ResolveStoreName(c.StoreId),
                    Channel = c.ChannelNumber,
                    Name = string.IsNullOrWhiteSpace(c.ChannelName) ? $"Cámara {c.ChannelNumber}" : c.ChannelName,
                    CameraType = string.IsNullOrWhiteSpace(c.CameraType) ? "IP" : c.CameraType,
                    Model = string.IsNullOrWhiteSpace(c.Model) ? "-" : c.Model,
                    Serial = string.IsNullOrWhiteSpace(c.SerialNumber) ? "-" : c.SerialNumber,
                    Ip = string.IsNullOrWhiteSpace(c.IpAddress) ? "-" : c.IpAddress,
                    IsOnline = c.IsOnline,
                    IsCurrentlyDetected = c.IsCurrentlyDetected,
                    IsRetired = c.IsRetired,
                    Status = c.IsOnline ? "En línea" : "Sin señal",
                    Notes = c.Notes ?? string.Empty
                });
            }

            var disksSource = (ShowRetiredEquipment ? inv.Disks : inv.Disks.Where(d => !d.IsRetired))
                .OrderBy(d => ResolveStoreName(d.StoreId), StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.SlotId);

            foreach (var d in disksSource)
            {
                var capacityText = d.CapacityMb >= 1024 * 1024
                    ? $"{d.CapacityMb / (1024.0 * 1024.0):F1} TB"
                    : $"{d.CapacityMb / 1024.0:F0} GB";

                string usageText = "-";
                if (d.PowerOnHours is > 0)
                {
                    double days = d.PowerOnHours.Value / 24.0;
                    usageText = days >= 365.0
                        ? $"{days / 365.0:F1} años ({d.PowerOnHours.Value:N0} h)"
                        : $"{days:F0} días ({d.PowerOnHours.Value:N0} h)";
                }

                _allDisks.Add(new DiskRowViewModel
                {
                    Id = d.Id,
                    StoreId = d.StoreId,
                    StoreName = ResolveStoreName(d.StoreId),
                    SlotId = string.IsNullOrWhiteSpace(d.SlotId) ? "-" : d.SlotId,
                    Model = string.IsNullOrWhiteSpace(d.Model) ? "-" : d.Model,
                    Serial = string.IsNullOrWhiteSpace(d.SerialNumber) ? "-" : d.SerialNumber,
                    Capacity = d.CapacityMb > 0 ? capacityText : "-",
                    HddType = string.IsNullOrWhiteSpace(d.HddType) ? "Local" : d.HddType,
                    Status = string.IsNullOrWhiteSpace(d.Status) ? "Normal" : d.Status,
                    PowerOnHours = d.PowerOnHours ?? 0,
                    UsageText = usageText,
                    IsCurrentlyDetected = d.IsCurrentlyDetected,
                    IsRetired = d.IsRetired,
                    Notes = d.Notes ?? string.Empty
                });
            }

            ApplySearchFilter();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando inventario de tienda {Id}", storeId);
            _dialogService.ShowError($"Error al cargar inventario: {ex.Message}", "Error");
        }
    }

    private void ApplySearchFilter()
    {
        var q = SearchText?.Trim();
        bool hasQuery = !string.IsNullOrWhiteSpace(q);
        var previousRecorderId = SelectedRecorder?.Id;

        static bool Matches(string? value, string query) =>
            !string.IsNullOrEmpty(value) && value.Contains(query, StringComparison.OrdinalIgnoreCase);

        Recorders.Clear();
        foreach (var r in _allRecorders)
        {
            if (!hasQuery ||
                Matches(r.StoreName, q!) || Matches(r.Model, q!) || Matches(r.Serial, q!) ||
                Matches(r.Ip, q!) || Matches(r.MacAddress, q!) || Matches(r.Firmware, q!) ||
                Matches(r.Notes, q!))
            {
                Recorders.Add(r);
            }
        }

        // Mantener el grabador seleccionado si sigue en la lista, o seleccionar el primero automáticamente
        var nextSelected = !string.IsNullOrEmpty(previousRecorderId)
            ? Recorders.FirstOrDefault(r => r.Id == previousRecorderId) ?? Recorders.FirstOrDefault()
            : Recorders.FirstOrDefault();

        if (!ReferenceEquals(SelectedRecorder, nextSelected))
        {
            SelectedRecorder = nextSelected;
        }
        else
        {
            UpdateDetailsForSelectedRecorder();
        }
    }

    private void UpdateDetailsForSelectedRecorder()
    {
        Cameras.Clear();
        Disks.Clear();
        SelectedCamera = null;
        SelectedDisk = null;

        string? targetStoreId = SelectedRecorder?.StoreId
            ?? (!IsAllStoresSelected ? SelectedStore?.Id : null);

        if (!string.IsNullOrWhiteSpace(targetStoreId))
        {
            foreach (var c in _allCameras
                .Where(c => string.Equals(c.StoreId, targetStoreId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.Channel))
            {
                Cameras.Add(c);
            }

            foreach (var d in _allDisks
                .Where(d => string.Equals(d.StoreId, targetStoreId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => int.TryParse(d.SlotId, out var slotNum) ? slotNum : int.MaxValue)
                .ThenBy(d => d.SlotId, StringComparer.OrdinalIgnoreCase))
            {
                Disks.Add(d);
            }
        }

        OnPropertyChanged(nameof(RecordersHeaderText));
        OnPropertyChanged(nameof(CamerasHeaderText));
        OnPropertyChanged(nameof(DisksHeaderText));

        if (SelectedRecorder != null)
        {
            StatusText = IsAllStoresSelected
                ? $"Inventario global: {Recorders.Count} grabadores | Seleccionado: {SelectedRecorder.StoreName} ({Cameras.Count} cámaras, {Disks.Count} discos)."
                : $"Inventario ({SelectedRecorder.StoreName}) — Grabadores: {Recorders.Count}, Cámaras: {Cameras.Count}, Discos: {Disks.Count}.";
        }
        else
        {
            string scopeLabel = IsAllStoresSelected ? "Inventario global" : $"Inventario ({SelectedStore?.Name})";
            StatusText = $"{scopeLabel} — Grabadores: {Recorders.Count}, Cámaras: {Cameras.Count}, Discos: {Disks.Count}.";
        }
    }

    private StoreEntity? ResolveTargetStore()
    {
        if (SelectedStore != null && SelectedStore.Id != AllStoresOption.Id)
            return SelectedStore;

        var selectedStoreId = SelectedRecorder?.StoreId ?? SelectedCamera?.StoreId ?? SelectedDisk?.StoreId;
        if (!string.IsNullOrWhiteSpace(selectedStoreId) && _storesById.TryGetValue(selectedStoreId, out var store))
            return store;

        return null;
    }

    [RelayCommand]
    private async Task EditAssetAsync(object? parameter)
    {
        if (SelectedStore == null) return;

        // Determinar qué activo editar (desde parámetro o selección activa)
        string id = "";
        string category = "";
        string identifier = "";
        string serial = "";
        string model = "";
        string notes = "";
        string storeName = SelectedStore.Name;

        var effectiveTarget = parameter ?? _lastSelectedAsset ?? (object?)SelectedCamera ?? (object?)SelectedDisk ?? SelectedRecorder;

        if (effectiveTarget is CameraRowViewModel cam)
        {
            id = cam.Id;
            category = "Cámara";
            identifier = $"Canal {cam.Channel} - {cam.Name}";
            serial = cam.Serial == "-" ? "" : cam.Serial;
            model = cam.Model == "-" ? "" : cam.Model;
            notes = cam.Notes;
            storeName = cam.StoreName;
        }
        else if (effectiveTarget is DiskRowViewModel disk)
        {
            id = disk.Id;
            category = "Disco Duro";
            identifier = $"Slot {disk.SlotId} ({disk.Capacity})";
            serial = disk.Serial == "-" ? "" : disk.Serial;
            model = disk.Model == "-" ? "" : disk.Model;
            notes = disk.Notes;
            storeName = disk.StoreName;
        }
        else if (effectiveTarget is RecorderRowViewModel rec)
        {
            id = rec.Id;
            category = "Grabador NVR/DVR";
            identifier = $"{rec.DeviceType} ({rec.Ip})";
            serial = rec.Serial == "-" ? "" : rec.Serial;
            model = rec.Model == "-" ? "" : rec.Model;
            notes = rec.Notes;
            storeName = rec.StoreName;
        }
        else
        {
            _dialogService.ShowMessage("Por favor seleccione un grabador, cámara o disco para editar sus datos.", "Editar Activo");
            return;
        }

        var editVm = new AssetEditViewModel
        {
            AssetId = id,
            EntityType = category,
            AssetCategory = category,
            Identifier = identifier,
            StoreName = storeName,
            SerialNumber = serial,
            Model = model,
            Notes = notes
        };

        var result = _dialogService.ShowDialog<Presentation.Views.AssetEditWindow>(editVm);
        if (result == true)
        {
            try
            {
                var camerasToEdit = category == "Cámara"
                    ? new[] { new ManualEdit(id, editVm.SerialNumber, editVm.Model, editVm.Notes) }
                    : Array.Empty<ManualEdit>();

                var disksToEdit = category == "Disco Duro"
                    ? new[] { new ManualEdit(id, editVm.SerialNumber, editVm.Model, editVm.Notes) }
                    : Array.Empty<ManualEdit>();

                var recordersToEdit = category == "Grabador NVR/DVR"
                    ? new[] { new ManualEdit(id, editVm.SerialNumber, editVm.Model, editVm.Notes) }
                    : Array.Empty<ManualEdit>();

                await _inventoryService.ApplyManualEditsAsync(camerasToEdit, disksToEdit, recordersToEdit);
                await LoadStoreInventoryAsync(SelectedStore.Id);

                _dialogService.ShowMessage("Datos del activo técnico actualizados con éxito.", "Activo Guardado");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al guardar edición manual del activo {Id}", id);
                _dialogService.ShowError($"Error al guardar datos del activo: {ex.Message}", "Error");
            }
        }
    }

    [RelayCommand]
    private async Task ScanSelectedAsync()
    {
        var targetStore = ResolveTargetStore();
        if (targetStore == null)
        {
            _dialogService.ShowMessage("Seleccione una tienda en el filtro o haga clic en un grabador de la lista para escanearlo (o use 'Escanear Todas').", "Escanear Tienda");
            return;
        }

        IsScanning = true;
        StatusText = $"Escaneando {targetStore.Name}...";

        try
        {
            var res = await _inventoryService.ScanStoreAsync(targetStore, CancellationToken.None);
            if (SelectedStore != null)
            {
                await LoadStoreInventoryAsync(SelectedStore.Id);
            }
            _eventAggregator?.Publish(new VideoRetentionPro.Presentation.Events.InventoryChangedEventArgs());
            _dialogService.ShowMessage(
                $"Escaneo finalizado para {targetStore.Name}.\nCámaras detectadas: {res.CamerasDetected}\nDiscos: {res.DisksDetected}",
                "Inventario Actualizado");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error escaneando tienda {Id}", targetStore.Id);
            _dialogService.ShowError($"Error durante el escaneo: {ex.Message}", "Error");
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ScanAllAsync()
    {
        var realStores = Stores.Where(s => s.Id != AllStoresOption.Id).ToList();
        if (realStores.Count == 0) return;

        IsScanning = true;
        StatusText = "Escaneando todas las tiendas...";

        try
        {
            int okCount = 0;
            for (int i = 0; i < realStores.Count; i++)
            {
                var store = realStores[i];
                StatusText = $"Escaneando {store.Name} ({i + 1}/{realStores.Count})...";
                try
                {
                    var result = await _inventoryService.ScanStoreAsync(store, CancellationToken.None);
                    if (result.Reachable) okCount++;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Fallo al escanear tienda {Name}", store.Name);
                }
            }

            if (SelectedStore != null)
            {
                await LoadStoreInventoryAsync(SelectedStore.Id);
            }

            _eventAggregator?.Publish(new VideoRetentionPro.Presentation.Events.InventoryChangedEventArgs());
            _dialogService.ShowMessage($"Escaneo masivo completado. {okCount} de {realStores.Count} tiendas escaneadas con éxito.", "Escaneo Finalizado");
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task CleanupGhostChannelsAsync()
    {
        var targetStore = ResolveTargetStore();
        if (targetStore == null)
        {
            _dialogService.ShowMessage("Seleccione una tienda en el filtro o un equipo de la lista para limpiar sus canales vacíos.", "Limpiar Canales Vacíos");
            return;
        }

        bool confirm = _dialogService.Confirm(
            $"¿Desea limpiar los canales fantasmas / puertos vacíos sin cámaras para la tienda '{targetStore.Name}'?\n\nSolo se eliminarán canales que nunca han tenido señal de video, no tienen número de serie ni modelo y tienen nombre genérico de fábrica.",
            "Limpiar Canales Vacíos");

        if (!confirm) return;

        try
        {
            int deleted = await _inventoryService.CleanupGhostCamerasAsync(targetStore.Id);
            if (SelectedStore != null)
            {
                await LoadStoreInventoryAsync(SelectedStore.Id);
            }
            _eventAggregator?.Publish(new VideoRetentionPro.Presentation.Events.InventoryChangedEventArgs());
            _dialogService.ShowMessage(
                deleted > 0 
                    ? $"Se eliminaron {deleted} canales vacíos del inventario." 
                    : "No se encontraron canales vacíos para limpiar en esta tienda.",
                "Limpieza Finalizada");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al limpiar canales fantasma para tienda {Id}", targetStore.Id);
            _dialogService.ShowError($"Error al limpiar canales: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task DeleteCameraAsync(CameraRowViewModel? camera)
    {
        var cam = camera ?? SelectedCamera;
        if (cam == null || SelectedStore == null) return;

        bool confirm = _dialogService.Confirm(
            $"¿Está seguro de eliminar el Canal {cam.Channel} ({cam.Name}) del inventario de esta tienda?",
            "Eliminar Canal");

        if (!confirm) return;

        try
        {
            await _inventoryService.DeleteCameraAsync(cam.Id);
            await LoadStoreInventoryAsync(SelectedStore.Id);
            _eventAggregator?.Publish(new VideoRetentionPro.Presentation.Events.InventoryChangedEventArgs());
            StatusText = $"Canal {cam.Channel} eliminado del inventario.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error eliminando cámara {Id}", cam.Id);
            _dialogService.ShowError($"Error al eliminar cámara: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task ExportExcelAsync()
    {
        if (SelectedStore == null) return;

        string fileBaseName = IsAllStoresSelected
            ? "Inventario_Todas_las_Tiendas"
            : $"Inventario_{SelectedStore.Name.Replace(" ", "_")}";

        var saveDialog = new SaveFileDialog
        {
            Filter = "Archivos de Excel (*.xlsx)|*.xlsx",
            FileName = $"{fileBaseName}_{DateTime.Now:yyyyMMdd}.xlsx",
            InitialDirectory = !string.IsNullOrWhiteSpace(_appSettings?.DefaultExportPath) && System.IO.Directory.Exists(_appSettings.DefaultExportPath)
                ? _appSettings.DefaultExportPath
                : null
        };

        if (saveDialog.ShowDialog() == true)
        {
            var targetFile = saveDialog.FileName;
            var isAll = IsAllStoresSelected;
            var selectedStoreSnapshot = SelectedStore;
            var recordersSnapshot = Recorders.ToList();
            var camerasSnapshot = (isAll ? (IEnumerable<CameraRowViewModel>)_allCameras : Cameras).ToList();
            var disksSnapshot = (isAll ? (IEnumerable<DiskRowViewModel>)_allDisks : Disks).ToList();

            IsScanning = true;
            StatusText = "Generando archivo Excel de inventario...";

            try
            {
                await Task.Run(() =>
                {
                    using var wb = new XLWorkbook();
                    var ws = wb.Worksheets.Add("Inventario Oficial");

                    ws.Cell(1, 1).Value = "INVENTARIO TÉCNICO DE EQUIPOS CCTV";
                    ws.Cell(1, 1).Style.Font.Bold = true;
                    ws.Cell(1, 1).Style.Font.FontSize = 14;

                    ws.Cell(2, 1).Value = isAll
                        ? $"Alcance: Todas las tiendas ({recordersSnapshot.Count} grabadores) | Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}"
                        : $"Tienda: {selectedStoreSnapshot.Name} (ID: {selectedStoreSnapshot.Id}) | IP: {selectedStoreSnapshot.Ip}:{selectedStoreSnapshot.Port} | Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}";
                    ws.Cell(2, 1).Style.Font.Italic = true;

                    int row = 4;
                    ws.Cell(row, 1).Value = "1. DATOS DE LOS GRABADORES";
                    ws.Cell(row, 1).Style.Font.Bold = true;
                    row++;

                    ws.Cell(row, 1).Value = "Tienda";
                    ws.Cell(row, 2).Value = "Modelo";
                    ws.Cell(row, 3).Value = "Firmware";
                    ws.Cell(row, 4).Value = "Número de Serie";
                    ws.Cell(row, 5).Value = "Dirección MAC";
                    ws.Cell(row, 6).Value = "IP";
                    ws.Cell(row, 7).Value = "Tipo";
                    ws.Cell(row, 8).Value = "Estado en Red";
                    ws.Cell(row, 9).Value = "Última Detección";
                    ws.Cell(row, 10).Value = "Notas / Activo";
                    ws.Range(row, 1, row, 10).Style.Font.Bold = true;
                    ws.Range(row, 1, row, 10).Style.Fill.BackgroundColor = XLColor.LightGray;
                    row++;

                    foreach (var r in recordersSnapshot)
                    {
                        ws.Cell(row, 1).Value = r.StoreName;
                        ws.Cell(row, 2).Value = r.Model;
                        ws.Cell(row, 3).Value = r.Firmware;
                        ws.Cell(row, 4).Value = r.Serial;
                        ws.Cell(row, 5).Value = r.MacAddress;
                        ws.Cell(row, 6).Value = r.Ip;
                        ws.Cell(row, 7).Value = r.DeviceType;
                        ws.Cell(row, 8).Value = r.IsCurrentlyDetected ? "Detectado" : "No detectado";
                        ws.Cell(row, 9).Value = r.LastSeenText;
                        ws.Cell(row, 10).Value = r.Notes;
                        row++;
                    }

                    row += 2;
                    ws.Cell(row, 1).Value = "2. CÁMARAS CONECTADAS";
                    ws.Cell(row, 1).Style.Font.Bold = true;
                    row++;

                    ws.Cell(row, 1).Value = "Tienda";
                    ws.Cell(row, 2).Value = "Canal";
                    ws.Cell(row, 3).Value = "Nombre / Ubicación";
                    ws.Cell(row, 4).Value = "Tipo";
                    ws.Cell(row, 5).Value = "Modelo";
                    ws.Cell(row, 6).Value = "Número de Serie";
                    ws.Cell(row, 7).Value = "Dirección IP";
                    ws.Cell(row, 8).Value = "Señal de Video";
                    ws.Cell(row, 9).Value = "Notas / Activo";
                    ws.Range(row, 1, row, 9).Style.Font.Bold = true;
                    ws.Range(row, 1, row, 9).Style.Fill.BackgroundColor = XLColor.LightGray;
                    row++;

                    foreach (var c in camerasSnapshot)
                    {
                        ws.Cell(row, 1).Value = c.StoreName;
                        ws.Cell(row, 2).Value = c.Channel;
                        ws.Cell(row, 3).Value = c.Name;
                        ws.Cell(row, 4).Value = c.CameraType;
                        ws.Cell(row, 5).Value = c.Model;
                        ws.Cell(row, 6).Value = c.Serial;
                        ws.Cell(row, 7).Value = c.Ip;
                        ws.Cell(row, 8).Value = c.Status;
                        ws.Cell(row, 9).Value = c.Notes;
                        row++;
                    }

                    row += 2;
                    ws.Cell(row, 1).Value = "3. DISCOS DUROS (ALMACENAMIENTO)";
                    ws.Cell(row, 1).Style.Font.Bold = true;
                    row++;

                    ws.Cell(row, 1).Value = "Tienda";
                    ws.Cell(row, 2).Value = "Slot";
                    ws.Cell(row, 3).Value = "Modelo";
                    ws.Cell(row, 4).Value = "Número de Serie";
                    ws.Cell(row, 5).Value = "Capacidad";
                    ws.Cell(row, 6).Value = "Tipo";
                    ws.Cell(row, 7).Value = "Estado S.M.A.R.T.";
                    ws.Cell(row, 8).Value = "Tiempo de Uso";
                    ws.Cell(row, 9).Value = "Notas / Activo";
                    ws.Range(row, 1, row, 9).Style.Font.Bold = true;
                    ws.Range(row, 1, row, 9).Style.Fill.BackgroundColor = XLColor.LightGray;
                    row++;

                    foreach (var d in disksSnapshot)
                    {
                        ws.Cell(row, 1).Value = d.StoreName;
                        ws.Cell(row, 2).Value = d.SlotId;
                        ws.Cell(row, 3).Value = d.Model;
                        ws.Cell(row, 4).Value = d.Serial;
                        ws.Cell(row, 5).Value = d.Capacity;
                        ws.Cell(row, 6).Value = d.HddType;
                        ws.Cell(row, 7).Value = d.Status;
                        ws.Cell(row, 8).Value = d.UsageText;
                        ws.Cell(row, 9).Value = d.Notes;
                        row++;
                    }

                    ws.Columns(1, 10).AdjustToContents(1, Math.Min(Math.Max(1, row), 250));
                    wb.SaveAs(targetFile);
                });

                StatusText = "Exportación completada.";
                _dialogService.ShowMessage("Inventario oficial exportado a Excel exitosamente.", "Exportación Exitosa");
            }
            catch (Exception ex)
            {
                StatusText = "Error en exportación.";
                _logger.LogError(ex, "Error al exportar inventario a Excel");
                _dialogService.ShowError($"Error al exportar: {ex.Message}", "Error");
            }
            finally
            {
                IsScanning = false;
            }
        }
    }
}

public class RecorderRowViewModel
{
    public string Id { get; set; } = "";
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string Model { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Serial { get; set; } = "";
    public string MacAddress { get; set; } = "";
    public string Ip { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public bool IsCurrentlyDetected { get; set; }
    public bool IsRetired { get; set; }
    public string LastSeenText { get; set; } = "";
    public string Notes { get; set; } = "";
}

public class CameraRowViewModel
{
    public string Id { get; set; } = "";
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public int Channel { get; set; }
    public string Name { get; set; } = "";
    public string CameraType { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Ip { get; set; } = "";
    public bool IsOnline { get; set; }
    public bool IsCurrentlyDetected { get; set; }
    public bool IsRetired { get; set; }
    public string Status { get; set; } = "";
    public string Notes { get; set; } = "";
}

public class DiskRowViewModel
{
    public string Id { get; set; } = "";
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string SlotId { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Capacity { get; set; } = "";
    public string HddType { get; set; } = "";
    public string Status { get; set; } = "";
    public int PowerOnHours { get; set; }
    public string UsageText { get; set; } = "-";
    public bool IsCurrentlyDetected { get; set; }
    public bool IsRetired { get; set; }
    public string Notes { get; set; } = "";
}
