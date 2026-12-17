using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel para la generación, consulta maestro-detalle y exportación a Excel de reportes históricos consolidados.
/// </summary>
public partial class ConsolidatedReportsViewModel : ObservableObject
{
    private readonly ConsolidatedReportService _reportService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<ConsolidatedReportsViewModel> _logger;
    private readonly Domain.ValueObjects.AppSettings? _appSettings;

    public ObservableCollection<ConsolidatedReportViewModel> Reports { get; } = new();
    public ObservableCollection<ConsolidatedStoreItemViewModel> StoresInReport { get; } = new();
    public ObservableCollection<ChannelResultEntity> ChannelsInStore { get; } = new();

    [ObservableProperty]
    private ConsolidatedReportViewModel? _selectedReport;

    [ObservableProperty]
    private ConsolidatedStoreItemViewModel? _selectedStore;

    [ObservableProperty]
    private bool _hasSelectedReport;

    [ObservableProperty]
    private bool _isLoading;

    public ConsolidatedReportsViewModel(
        ConsolidatedReportService reportService,
        IDialogService dialogService,
        ILogger<ConsolidatedReportsViewModel> logger,
        Domain.ValueObjects.AppSettings? appSettings = null)
    {
        _reportService = reportService;
        _dialogService = dialogService;
        _logger = logger;
        _appSettings = appSettings;

        _ = LoadReportsAsync();
    }

    private System.Threading.CancellationTokenSource? _reportDetailsCts;

    partial void OnSelectedReportChanged(ConsolidatedReportViewModel? value)
    {
        _reportDetailsCts?.Cancel();
        _reportDetailsCts?.Dispose();
        _reportDetailsCts = null;

        HasSelectedReport = value != null;
        if (value != null)
        {
            _reportDetailsCts = new System.Threading.CancellationTokenSource();
            _ = LoadReportDetailsAsync(value.ReportId, _reportDetailsCts.Token);
        }
        else
        {
            StoresInReport.Clear();
            ChannelsInStore.Clear();
        }
    }

    partial void OnSelectedStoreChanged(ConsolidatedStoreItemViewModel? value)
    {
        ChannelsInStore.Clear();
        if (value != null && value.AnalysisRun?.ChannelResults != null)
        {
            foreach (var ch in value.AnalysisRun.ChannelResults.OrderBy(c => c.ChannelNumber))
            {
                ChannelsInStore.Add(ch);
            }
        }
    }

    [RelayCommand]
    public async Task LoadReportsAsync()
    {
        IsLoading = true;
        try
        {
            var list = await _reportService.GetAllConsolidatedReportsAsync();
            Reports.Clear();
            foreach (var r in list)
            {
                Reports.Add(r);
            }

            if (Reports.Count > 0)
            {
                SelectedReport = Reports[0];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar reportes consolidados");
            _dialogService.ShowError($"Error al cargar reportes: {ex.Message}", "Error");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task LoadReportDetailsAsync(int reportId, System.Threading.CancellationToken ct = default)
    {
        try
        {
            var report = await _reportService.GetConsolidatedReportWithDetailsAsync(reportId);
            if (ct.IsCancellationRequested || SelectedReport?.ReportId != reportId)
                return;

            StoresInReport.Clear();
            ChannelsInStore.Clear();

            if (report?.AnalysisRuns != null)
            {
                foreach (var run in report.AnalysisRuns)
                {
                    StoresInReport.Add(new ConsolidatedStoreItemViewModel
                    {
                        StoreName = run.Store?.Name ?? run.StoreId,
                        ChannelCount = run.ChannelResults?.Count ?? 0,
                        AvgRetention = run.AvgRetentionDays,
                        AnalysisRun = run
                    });
                }

                if (StoresInReport.Count > 0)
                {
                    SelectedStore = StoresInReport[0];
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar detalles del reporte {Id}", reportId);
            _dialogService.ShowError($"Error al cargar detalles: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task GenerateNewReportAsync()
    {
        var start = DateTime.Today.AddMonths(-1);
        var end = DateTime.Today;
        var name = $"Consolidado {DateTime.Now:MMMM yyyy}";

        try
        {
            var report = await _reportService.GenerateConsolidatedReportAsync(name, start, end, "Generado automáticamente");
            _dialogService.ShowMessage($"Reporte '{report.Name}' generado con {report.TotalStores} tiendas.", "Reporte Generado");
            await LoadReportsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al generar reporte consolidado");
            _dialogService.ShowError($"No se pudo generar el reporte: {ex.Message}", "Aviso");
        }
    }

    [RelayCommand]
    private async Task ExportExcelAsync()
    {
        if (SelectedReport == null) return;

        var saveDialog = new SaveFileDialog
        {
            Filter = "Archivos de Excel (*.xlsx)|*.xlsx",
            FileName = $"{SelectedReport.Name.Replace(" ", "_")}_{DateTime.Now:yyyyMMdd}.xlsx",
            InitialDirectory = !string.IsNullOrWhiteSpace(_appSettings?.DefaultExportPath) && System.IO.Directory.Exists(_appSettings.DefaultExportPath)
                ? _appSettings.DefaultExportPath
                : null
        };

        if (saveDialog.ShowDialog() == true)
        {
            try
            {
                await _reportService.ExportToExcelAsync(SelectedReport.ReportId, saveDialog.FileName);
                _dialogService.ShowMessage("Histórico exportado a Excel exitosamente.", "Exportación Exitosa");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al exportar histórico a Excel");
                _dialogService.ShowError($"Error al exportar: {ex.Message}", "Error");
            }
        }
    }
}

public class ConsolidatedStoreItemViewModel
{
    public string StoreName { get; set; } = "";
    public int ChannelCount { get; set; }
    public double AvgRetention { get; set; }
    public AnalysisRunEntity? AnalysisRun { get; set; }
}
