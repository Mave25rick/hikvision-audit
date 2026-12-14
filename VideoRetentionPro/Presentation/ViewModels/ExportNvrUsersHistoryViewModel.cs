using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel para la ventana modal de configuración y generación del
/// reporte histórico de cuentas de usuarios de grabadores NVR.
/// </summary>
public partial class ExportNvrUsersHistoryViewModel : ObservableObject
{
    private readonly INvrUserManagementService _userService;
    private readonly IStoreService _storeService;
    private readonly INvrUserExportService _exportService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<ExportNvrUsersHistoryViewModel> _logger;

    public ObservableCollection<StoreEntity> Stores { get; } = new();

    [ObservableProperty]
    private StoreEntity? _selectedStore;

    [ObservableProperty]
    private string _selectedRole = "Todos";

    [ObservableProperty]
    private string _selectedStatus = "Todas las cuentas";

    [ObservableProperty]
    private string _selectedDatePreset = "Todo el histórico";

    [ObservableProperty]
    private DateTime? _startDate;

    [ObservableProperty]
    private DateTime? _endDate;

    [ObservableProperty]
    private bool _includeRetiredAccounts = true;

    [ObservableProperty]
    private bool _isGenerating;

    [ObservableProperty]
    private string _statusMessage = "Listo para generar el reporte histórico";

    public List<string> RoleFilters { get; } = new() { "Todos", "Administrator", "Operator", "User" };

    public List<string> StatusFilters { get; } = new()
    {
        "Todas las cuentas",
        "Solo Usuarios Temporales (No homologados)",
        "Solo Autorizados (Lista blanca)",
        "Solo Retirados (Dadas de baja)"
    };

    public List<string> DatePresets { get; } = new()
    {
        "Todo el histórico",
        "Mes actual",
        "Mes anterior",
        "Últimos 3 meses",
        "Últimos 6 meses",
        "Este año",
        "Rango personalizado"
    };

    public event Action<bool>? RequestClose;

    private bool _isUpdatingDates;

    public ExportNvrUsersHistoryViewModel(
        INvrUserManagementService userService,
        IStoreService storeService,
        INvrUserExportService exportService,
        IDialogService dialogService,
        ILogger<ExportNvrUsersHistoryViewModel> logger,
        string? preselectedStoreId = null,
        string? preselectedStatus = null)
    {
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _storeService = storeService ?? throw new ArgumentNullException(nameof(storeService));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (!string.IsNullOrWhiteSpace(preselectedStatus))
        {
            if (preselectedStatus.Contains("Temporal", StringComparison.OrdinalIgnoreCase) ||
                preselectedStatus.Contains("Sospechosos", StringComparison.OrdinalIgnoreCase))
                SelectedStatus = "Solo Usuarios Temporales (No homologados)";
            else if (preselectedStatus.Contains("Autorizados", StringComparison.OrdinalIgnoreCase))
                SelectedStatus = "Solo Autorizados (Lista blanca)";
            else if (preselectedStatus.Contains("Retirados", StringComparison.OrdinalIgnoreCase))
                SelectedStatus = "Solo Retirados (Dadas de baja)";
        }

        _ = LoadStoresAsync(preselectedStoreId);
    }

    public async Task LoadStoresAsync(string? preselectedStoreId = null)
    {
        try
        {
            var list = await _storeService.GetAllStoresAsync();
            Stores.Clear();
            var allStoresOption = new StoreEntity { Id = "", Name = "Todas las sucursales" };
            Stores.Add(allStoresOption);

            foreach (var s in list.OrderBy(s => s.Name))
            {
                Stores.Add(s);
            }

            if (!string.IsNullOrWhiteSpace(preselectedStoreId))
            {
                SelectedStore = Stores.FirstOrDefault(s => s.Id == preselectedStoreId) ?? allStoresOption;
            }
            else
            {
                SelectedStore = allStoresOption;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar sucursales para diálogo de exportación");
        }
    }

    partial void OnSelectedDatePresetChanged(string value)
    {
        if (_isUpdatingDates) return;
        _isUpdatingDates = true;

        try
        {
            var today = DateTime.Today;
            switch (value)
            {
                case "Mes actual":
                    StartDate = new DateTime(today.Year, today.Month, 1);
                    EndDate = today;
                    break;
                case "Mes anterior":
                    var prevMonth = today.AddMonths(-1);
                    StartDate = new DateTime(prevMonth.Year, prevMonth.Month, 1);
                    EndDate = new DateTime(prevMonth.Year, prevMonth.Month, DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month));
                    break;
                case "Últimos 3 meses":
                    StartDate = today.AddMonths(-3);
                    EndDate = today;
                    break;
                case "Últimos 6 meses":
                    StartDate = today.AddMonths(-6);
                    EndDate = today;
                    break;
                case "Este año":
                    StartDate = new DateTime(today.Year, 1, 1);
                    EndDate = today;
                    break;
                case "Todo el histórico":
                    StartDate = null;
                    EndDate = null;
                    break;
                case "Rango personalizado":
                default:
                    // Preservar fechas actuales
                    break;
            }
        }
        finally
        {
            _isUpdatingDates = false;
        }
    }

    partial void OnStartDateChanged(DateTime? value)
    {
        if (!_isUpdatingDates && SelectedDatePreset != "Rango personalizado")
        {
            _isUpdatingDates = true;
            SelectedDatePreset = "Rango personalizado";
            _isUpdatingDates = false;
        }
    }

    partial void OnEndDateChanged(DateTime? value)
    {
        if (!_isUpdatingDates && SelectedDatePreset != "Rango personalizado")
        {
            _isUpdatingDates = true;
            SelectedDatePreset = "Rango personalizado";
            _isUpdatingDates = false;
        }
    }

    [RelayCommand]
    public async Task GenerateReportAsync()
    {
        var sfd = new SaveFileDialog
        {
            Title = "Guardar Reporte Histórico de Cuentas NVR",
            Filter = "Libro de Excel (*.xlsx)|*.xlsx",
            FileName = $"Historico_Usuarios_NVR_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true
        };

        if (sfd.ShowDialog() != true) return;

        string filePath = sfd.FileName;
        IsGenerating = true;
        StatusMessage = "Consultando base de datos histórica de grabadores...";

        try
        {
            string? storeId = !string.IsNullOrWhiteSpace(SelectedStore?.Id) ? SelectedStore.Id : null;
            string? storeName = !string.IsNullOrWhiteSpace(storeId) ? SelectedStore?.Name : null;

            // 1. Consultar repositorio completo de cuentas históricas
            var allHistory = await _userService.GetAllUsersAsync(
                storeIdFilter: storeId, 
                includeRetired: IncludeRetiredAccounts);

            // 2. Filtrar por rol si no es 'Todos'
            var query = allHistory.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(SelectedRole) && SelectedRole != "Todos")
            {
                query = query.Where(u => u.UserLevel.Equals(SelectedRole, StringComparison.OrdinalIgnoreCase));
            }

            // 3. Filtrar por estado de homologación / Temporal
            if (SelectedStatus.Contains("Temporal", StringComparison.OrdinalIgnoreCase) ||
                SelectedStatus.Contains("Sospechosos", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(u => !u.IsAuthorized && !u.IsRetired);
            }
            else if (SelectedStatus.Contains("Autorizados", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(u => u.IsAuthorized && !u.IsRetired);
            }
            else if (SelectedStatus.Contains("Retirados", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(u => u.IsRetired);
            }
            else if (!IncludeRetiredAccounts)
            {
                query = query.Where(u => !u.IsRetired);
            }

            // 4. Filtrar por rango temporal de creación / primera detección
            if (StartDate.HasValue || EndDate.HasValue)
            {
                var start = StartDate?.Date;
                var end = EndDate?.Date.AddDays(1).AddTicks(-1);

                query = query.Where(u =>
                {
                    var dt = (u.CreatedAtOnDevice ?? u.FirstDetectedAt).ToLocalTime();
                    if (start.HasValue && dt < start.Value) return false;
                    if (end.HasValue && dt > end.Value) return false;
                    return true;
                });
            }

            var finalDataset = query.ToList();

            if (finalDataset.Count == 0)
            {
                _dialogService.ShowMessage(
                    "No se encontraron registros en el histórico con los parámetros seleccionados.",
                    "Sin Resultados");
                return;
            }

            StatusMessage = $"Generando Excel con {finalDataset.Count} cuentas históricas...";

            // 5. Preparar descripción del período para el reporte
            string dateDesc;
            if (StartDate.HasValue && EndDate.HasValue)
                dateDesc = $"Desde {StartDate:dd/MM/yyyy} hasta {EndDate:dd/MM/yyyy}";
            else if (StartDate.HasValue)
                dateDesc = $"Desde {StartDate:dd/MM/yyyy}";
            else if (EndDate.HasValue)
                dateDesc = $"Hasta {EndDate:dd/MM/yyyy}";
            else
                dateDesc = "Todo el histórico registrado";

            string statusDesc = SelectedStatus != "Todas las cuentas"
                ? SelectedStatus
                : (IncludeRetiredAccounts ? "Histórico Completo (Activas + Retiradas)" : "Solo Cuentas Activas");

            // 5. Exportar mediante el servicio
            await _exportService.ExportToFileAsync(
                filePath,
                finalDataset,
                storeFilterName: storeName,
                roleFilter: SelectedRole != "Todos" ? SelectedRole : null,
                statusFilter: statusDesc,
                dateFilterDescription: dateDesc,
                generatedBy: "Administrador Central");

            StatusMessage = "Reporte generado con éxito.";

            bool open = _dialogService.Confirm(
                $"Reporte histórico exportado exitosamente:\n\n" +
                $"- Archivo: {Path.GetFileName(filePath)}\n" +
                $"- Ruta: {filePath}\n" +
                $"- Total Cuentas: {finalDataset.Count}\n\n" +
                "El libro incluye:\n" +
                "- Hoja 1: Detalle de cuentas, permisos de canales e IP de origen.\n" +
                "- Hoja 2: Resumen ejecutivo, cuentas creadas por mes y distribución por sucursal.\n\n" +
                "¿Desea abrir el archivo en este momento?",
                "Exportación Exitosa");

            if (open)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath)
                    {
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "No se pudo abrir automáticamente {path}", filePath);
                }
            }

            RequestClose?.Invoke(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al generar reporte histórico");
            _dialogService.ShowError($"Error al generar reporte histórico:\n\n{ex.Message}", "Error de Exportación");
        }
        finally
        {
            IsGenerating = false;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        RequestClose?.Invoke(false);
    }
}
