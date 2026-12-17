using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Presentation.Events;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel para la revisión técnica, edición manual, aprobación o rechazo de ejecuciones de análisis de retención.
/// </summary>
public partial class AnalysisReviewViewModel : ObservableObject
{
    private readonly AnalysisReviewService _reviewService;
    private readonly IEventAggregator _eventAggregator;
    private readonly IDialogService _dialogService;
    private readonly ILogger<AnalysisReviewViewModel> _logger;
    private readonly IServiceProvider _serviceProvider;

    private readonly List<AnalysisReviewItemDto> _allPendingAnalyses = new();

    public ObservableCollection<AnalysisReviewItemDto> PendingAnalyses { get; } = new();
    public ObservableCollection<ChannelResultEntity> SelectedChannels { get; } = new();
    public ObservableCollection<string> StoreFilterList { get; } = new();

    [ObservableProperty]
    private AnalysisReviewItemDto? _selectedAnalysis;

    [ObservableProperty]
    private ChannelResultEntity? _selectedChannel;

    [ObservableProperty]
    private string _selectedStoreFilter = "— Todas las tiendas —";

    [ObservableProperty]
    private bool _isLoading;

    private System.Threading.CancellationTokenSource? _detailsCts;

    partial void OnIsLoadingChanged(bool value)
    {
        HasSelectedAnalysis = SelectedAnalysis != null && !value;
    }

    [ObservableProperty]
    private bool _hasSelectedAnalysis;

    [ObservableProperty]
    private bool _hasSelectedChannel;

    public AnalysisReviewViewModel(
        AnalysisReviewService reviewService,
        IEventAggregator eventAggregator,
        IDialogService dialogService,
        IServiceProvider serviceProvider,
        ILogger<AnalysisReviewViewModel> logger)
    {
        _reviewService = reviewService;
        _eventAggregator = eventAggregator;
        _dialogService = dialogService;
        _serviceProvider = serviceProvider;
        _logger = logger;

        _eventAggregator.Subscribe<AnalysisCompletedEventArgs>(OnGlobalAnalysisCompleted);

        _ = LoadPendingAnalysesAsync();
    }

    partial void OnSelectedAnalysisChanged(AnalysisReviewItemDto? value)
    {
        _detailsCts?.Cancel();
        _detailsCts?.Dispose();
        _detailsCts = null;

        HasSelectedAnalysis = value != null && !IsLoading;
        if (value != null)
        {
            _detailsCts = new System.Threading.CancellationTokenSource();
            _ = LoadDetailsForAnalysisAsync(value.AnalysisId, _detailsCts.Token);
        }
        else
        {
            SelectedChannels.Clear();
        }
    }

    partial void OnSelectedChannelChanged(ChannelResultEntity? value)
    {
        HasSelectedChannel = value != null;
    }

    partial void OnSelectedStoreFilterChanged(string value)
    {
        ApplyFilter();
    }

    private void OnGlobalAnalysisCompleted(AnalysisCompletedEventArgs e)
    {
        _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () =>
        {
            await LoadPendingAnalysesAsync();
        });
    }

    private void OnPendingItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnalysisReviewItemDto.IsSelected))
        {
            UpdateAreAllAnalysesSelectedState();
        }
    }

    [ObservableProperty]
    private bool? _areAllAnalysesSelected = false;

    [ObservableProperty]
    private int _selectedAnalysesCount;

    private bool _isUpdatingAllAnalyses;

    partial void OnAreAllAnalysesSelectedChanged(bool? value)
    {
        if (_isUpdatingAllAnalyses || !value.HasValue) return;
        ToggleAllAnalysesSelected(value.Value);
    }

    [RelayCommand]
    public void ToggleAllAnalysesSelected(bool selectAll)
    {
        if (_isUpdatingAllAnalyses) return;
        _isUpdatingAllAnalyses = true;

        try
        {
            foreach (var item in PendingAnalyses)
            {
                item.IsSelected = selectAll;
            }
            UpdateAreAllAnalysesSelectedState();
        }
        finally
        {
            _isUpdatingAllAnalyses = false;
        }
    }

    public void UpdateAreAllAnalysesSelectedState()
    {
        if (_isUpdatingAllAnalyses) return;

        _isUpdatingAllAnalyses = true;
        try
        {
            if (PendingAnalyses.Count == 0)
            {
                AreAllAnalysesSelected = false;
                SelectedAnalysesCount = 0;
                return;
            }

            var selectedCount = PendingAnalyses.Count(a => a.IsSelected);
            SelectedAnalysesCount = selectedCount;

            if (selectedCount == PendingAnalyses.Count)
            {
                AreAllAnalysesSelected = true;
            }
            else if (selectedCount == 0)
            {
                AreAllAnalysesSelected = false;
            }
            else
            {
                AreAllAnalysesSelected = null;
            }
        }
        finally
        {
            _isUpdatingAllAnalyses = false;
        }
    }

    [RelayCommand]
    public async Task LoadPendingAnalysesAsync()
    {
        IsLoading = true;
        try
        {
            var analyses = await _reviewService.GetPendingReviewAsync();
            foreach (var oldItem in _allPendingAnalyses)
            {
                oldItem.PropertyChanged -= OnPendingItemPropertyChanged;
            }
            _allPendingAnalyses.Clear();

            foreach (var newItem in analyses)
            {
                newItem.PropertyChanged += OnPendingItemPropertyChanged;
                _allPendingAnalyses.Add(newItem);
            }

            var storeNames = analyses.Select(a => a.StoreName).Distinct().OrderBy(n => n).ToList();
            StoreFilterList.Clear();
            StoreFilterList.Add("— Todas las tiendas —");
            foreach (var name in storeNames)
            {
                StoreFilterList.Add(name);
            }

            ApplyFilter();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando análisis pendientes");
            _dialogService.ShowError($"Error al cargar análisis pendientes: {ex.Message}", "Error");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyFilter()
    {
        var filter = SelectedStoreFilter;
        var filtered = (string.IsNullOrWhiteSpace(filter) || filter == "— Todas las tiendas —")
            ? _allPendingAnalyses
            : _allPendingAnalyses.Where(a => a.StoreName.Equals(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        PendingAnalyses.Clear();
        foreach (var item in filtered)
        {
            PendingAnalyses.Add(item);
        }

        UpdateAreAllAnalysesSelectedState();

        if (PendingAnalyses.Count > 0)
        {
            SelectedAnalysis = PendingAnalyses[0];
        }
        else
        {
            SelectedAnalysis = null;
        }
    }

    private async Task LoadDetailsForAnalysisAsync(int analysisId, System.Threading.CancellationToken ct = default)
    {
        try
        {
            var analysis = await _reviewService.GetAnalysisWithDetailsAsync(analysisId);
            if (ct.IsCancellationRequested || SelectedAnalysis?.AnalysisId != analysisId)
                return;

            SelectedChannels.Clear();

            if (analysis?.ChannelResults != null)
            {
                foreach (var ch in analysis.ChannelResults.OrderBy(c => c.ChannelNumber))
                {
                    SelectedChannels.Add(ch);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar canales del análisis {Id}", analysisId);
            _dialogService.ShowError($"Error al cargar detalles: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        var selectedList = PendingAnalyses.Where(a => a.IsSelected).ToList();
        if (selectedList.Count == 0 && SelectedAnalysis != null)
        {
            selectedList.Add(SelectedAnalysis);
        }

        if (selectedList.Count == 0) return;

        var message = selectedList.Count == 1
            ? $"¿Aprobar el análisis para '{selectedList[0].StoreName}'?"
            : $"¿Aprobar los {selectedList.Count} análisis seleccionados?";

        if (!_dialogService.Confirm(message, "Confirmar Aprobación"))
            return;

        try
        {
            if (selectedList.Count == 1)
            {
                await _reviewService.ApproveAnalysisAsync(selectedList[0].AnalysisId);
            }
            else
            {
                await _reviewService.ApproveMultipleAsync(selectedList.Select(a => a.AnalysisId).ToList());
            }

            _dialogService.ShowMessage(
                selectedList.Count == 1 
                    ? "Análisis aprobado exitosamente." 
                    : $"{selectedList.Count} análisis aprobados exitosamente.", 
                "Aprobado");

            await LoadPendingAnalysesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al aprobar análisis");
            _dialogService.ShowError($"Error al aprobar: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task RejectAsync()
    {
        var selectedList = PendingAnalyses.Where(a => a.IsSelected).ToList();
        if (selectedList.Count == 0 && SelectedAnalysis != null)
        {
            selectedList.Add(SelectedAnalysis);
        }

        if (selectedList.Count == 0) return;

        var message = selectedList.Count == 1
            ? $"¿Rechazar el análisis para '{selectedList[0].StoreName}'?"
            : $"¿Rechazar los {selectedList.Count} análisis seleccionados?";

        if (!_dialogService.Confirm(message, "Confirmar Rechazo"))
            return;

        try
        {
            foreach (var item in selectedList)
            {
                await _reviewService.RejectAnalysisAsync(item.AnalysisId, "Rechazado en auditoría manual");
            }

            _dialogService.ShowMessage(
                selectedList.Count == 1 
                    ? "Análisis rechazado." 
                    : $"{selectedList.Count} análisis rechazados.", 
                "Rechazado");

            await LoadPendingAnalysesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al rechazar análisis");
            _dialogService.ShowError($"Error al rechazar: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task ManualEditAsync()
    {
        if (SelectedAnalysis == null) return;

        try
        {
            var logger = _serviceProvider.GetRequiredService<ILogger<ManualAnalysisEditorViewModel>>();
            var vm = new ManualAnalysisEditorViewModel(SelectedAnalysis.AnalysisId, _reviewService, _dialogService, logger);
            var window = new Views.ManualAnalysisEditorWindow(vm)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            if (window.ShowDialog() == true)
            {
                await LoadDetailsForAnalysisAsync(SelectedAnalysis.AnalysisId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error abriendo editor manual");
            _dialogService.ShowError($"Error al editar: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private async Task RunDeepAuditAsync()
    {
        if (SelectedAnalysis == null)
        {
            _dialogService.ShowMessage("Por favor seleccione un análisis para auditar.", "Sin Selección");
            return;
        }

        var storeName = SelectedAnalysis.StoreName;
        var analysisId = SelectedAnalysis.AnalysisId;

        if (!_dialogService.Confirm(
            $"¿Desea ejecutar una Auditoría Profunda (Día a Día) para '{storeName}'?\n\n" +
            "Este proceso inspeccionará cada día de retención individualmente para verificar la existencia real de grabaciones y detectar lagunas intermedias.",
            "Confirmar Auditoría Profunda"))
        {
            return;
        }

        try
        {
            IsLoading = true;
            await _reviewService.RunDeepAuditOnStoreAsync(analysisId);
            _dialogService.ShowMessage($"Auditoría profunda completada exitosamente para '{storeName}'.", "Auditoría Completada");

            await LoadPendingAnalysesAsync();
            if (SelectedAnalysis != null)
            {
                await LoadDetailsForAnalysisAsync(SelectedAnalysis.AnalysisId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ejecutando auditoría profunda para análisis {Id}", analysisId);
            _dialogService.ShowError($"Error durante auditoría profunda: {ex.Message}", "Fallo de Auditoría");
        }
        finally
        {
            IsLoading = false;
        }
    }
}
