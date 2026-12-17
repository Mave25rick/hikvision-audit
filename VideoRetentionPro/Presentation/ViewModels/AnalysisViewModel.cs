using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Events;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel para la ejecución, monitoreo de progreso en tiempo real y cancelación de análisis de retención de video.
/// </summary>
public partial class AnalysisViewModel : ObservableObject
{
    private readonly AnalysisOrchestratorService _orchestrator;
    private readonly IStoreService _storeService;
    private readonly IStoreGroupService _groupService;
    private readonly IEventAggregator _eventAggregator;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly AppSettings _appSettings;
    private readonly AppSettingsManager _settingsManager;
    private readonly ILogger<AnalysisViewModel> _logger;

    private CancellationTokenSource? _cancellationTokenSource;

    public ObservableCollection<StoreGroupEntity> Groups { get; } = new();
    public ObservableCollection<AnalysisProgressItemViewModel> ProgressItems { get; } = new();
    public ObservableCollection<string> IntegrityModes { get; } = new()
    {
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity,
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayFast,
        VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplayDeepAudit
    };

    [ObservableProperty]
    private string _selectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.DisplaySmartContinuity;

    [ObservableProperty]
    private StoreGroupEntity? _selectedGroup;

    [ObservableProperty]
    private string _statusText = "Listo para analizar";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private int _progressValue;

    [ObservableProperty]
    private int _progressMaximum = 100;

    public AnalysisViewModel(
        AnalysisOrchestratorService orchestrator,
        IStoreService storeService,
        IStoreGroupService groupService,
        IEventAggregator eventAggregator,
        INavigationService navigationService,
        IDialogService dialogService,
        AppSettings appSettings,
        AppSettingsManager settingsManager,
        ILogger<AnalysisViewModel> logger)
    {
        _orchestrator = orchestrator;
        _storeService = storeService;
        _groupService = groupService;
        _eventAggregator = eventAggregator;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _appSettings = appSettings;
        _settingsManager = settingsManager;
        _logger = logger;

        SelectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(_appSettings.AnalysisIntegrityMode);

        _settingsManager.SettingsChanged += (_, newSettings) =>
        {
            System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
            {
                if (!IsRunning)
                {
                    SelectedIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(newSettings.AnalysisIntegrityMode);
                }
            });
        };

        // Auto-refrescar grupos si se agregan, editan o eliminan tiendas o grupos
        _eventAggregator.Subscribe<ConfigurationChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () =>
            {
                await LoadGroupsAsync();
            });
        });

        _ = LoadGroupsAsync();
    }

    [RelayCommand]
    private async Task LoadGroupsAsync()
    {
        try
        {
            var groups = await _groupService.GetAllGroupsAsync();
            Groups.Clear();
            foreach (var g in groups)
            {
                Groups.Add(g);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudieron cargar los grupos para el filtro de análisis.");
        }
    }

    [RelayCommand]
    private async Task StartAnalysisAsync()
    {
        try
        {
            var allStores = await _storeService.GetAllStoresAsync();
            var enabledEntities = allStores.Where(s => s.Enabled).ToList();

            if (SelectedGroup != null && SelectedGroup.Id > 0)
            {
                enabledEntities = enabledEntities.Where(s => s.GroupId == SelectedGroup.Id).ToList();
            }

            if (enabledEntities.Count == 0)
            {
                _dialogService.ShowMessage("No se encontraron tiendas habilitadas para el grupo seleccionado.", "Sin Tiendas");
                return;
            }

            _cancellationTokenSource = new CancellationTokenSource();
            IsRunning = true;
            _appSettings.AnalysisIntegrityMode = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.FromDisplay(SelectedIntegrityMode);
            StatusText = $"Iniciando análisis ({SelectedIntegrityMode})...";
            ProgressValue = 0;
            ProgressMaximum = enabledEntities.Count;

            ProgressItems.Clear();
            var progressLookup = new Dictionary<string, AnalysisProgressItemViewModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var store in enabledEntities)
            {
                var itemVm = new AnalysisProgressItemViewModel
                {
                    StoreId = store.Id,
                    StoreName = store.Name,
                    Status = AnalysisStatus.Pending,
                    Message = "En espera..."
                };
                ProgressItems.Add(itemVm);
                progressLookup[store.Id] = itemVm;
            }

            int completedCount = 0;
            var progress = new Progress<AnalysisProgressUpdate>(update =>
            {
                if (progressLookup.TryGetValue(update.StoreId, out var existing))
                {
                    bool wasTerminal = existing.Status is AnalysisStatus.Completed or AnalysisStatus.Failed or AnalysisStatus.Cancelled;
                    existing.Status = update.Status;
                    existing.Message = update.Message;
                    existing.CurrentChannel = update.CurrentChannel;
                    existing.TotalChannels = update.TotalChannels;

                    if (update.Status == AnalysisStatus.Running && update.CurrentChannel.HasValue && update.TotalChannels.HasValue)
                    {
                        existing.Message = $"{update.Message} ({update.CurrentChannel}/{update.TotalChannels})";
                    }

                    bool isTerminal = existing.Status is AnalysisStatus.Completed or AnalysisStatus.Failed or AnalysisStatus.Cancelled;
                    if (!wasTerminal && isTerminal)
                    {
                        completedCount++;
                    }

                    ProgressValue = completedCount;
                    StatusText = $"Analizando: {completedCount} de {enabledEntities.Count} grabadores procesados...";
                }
            });

            var allResults = await _orchestrator.RunBatchAnalysisAsync(
                enabledEntities,
                progress,
                _cancellationTokenSource.Token);

            if (allResults.Count > 0)
            {
                _eventAggregator.Publish(new AnalysisCompletedEventArgs(allResults.ToList()));
            }

            StatusText = _cancellationTokenSource.Token.IsCancellationRequested
                ? "Análisis cancelado"
                : "Análisis completado exitosamente";

            ProgressValue = enabledEntities.Count;

            _dialogService.ShowMessage(
                "El análisis ha finalizado. Los resultados están disponibles para auditoría en la pestaña 'Revisión de Análisis'.",
                "Análisis Completado");

            // Redirigir automáticamente a la pestaña de Revisión
            _navigationService.NavigateTo("Review");
        }
        catch (OperationCanceledException)
        {
            StatusText = "Análisis cancelado";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error crítico durante el análisis");
            _dialogService.ShowError($"Error durante el análisis: {ex.Message}", "Error Crítico");
        }
        finally
        {
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void CancelAnalysis()
    {
        if (_cancellationTokenSource != null && !_cancellationTokenSource.IsCancellationRequested)
        {
            if (_dialogService.Confirm("¿Desea cancelar el análisis en progreso?", "Confirmar Cancelación"))
            {
                _cancellationTokenSource.Cancel();
                StatusText = "Cancelando...";
            }
        }
    }
}

public partial class AnalysisProgressItemViewModel : ObservableObject
{
    public string StoreId { get; set; } = string.Empty;
    public string StoreName { get; set; } = string.Empty;

    [ObservableProperty]
    private AnalysisStatus _status = AnalysisStatus.Pending;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private int? _currentChannel;

    [ObservableProperty]
    private int? _totalChannels;

    public string StatusDisplayText => Status switch
    {
        AnalysisStatus.Pending => "En Espera",
        AnalysisStatus.Running => "Analizando",
        AnalysisStatus.Completed => "OK",
        AnalysisStatus.Failed => "Error",
        AnalysisStatus.Cancelled => "Cancelado",
        _ => "-"
    };

    partial void OnStatusChanged(AnalysisStatus value)
    {
        OnPropertyChanged(nameof(StatusDisplayText));
    }
}
