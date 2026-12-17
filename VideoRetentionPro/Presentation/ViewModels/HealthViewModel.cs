using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Inventory;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del panel de salud operativa y alertas preventivas de almacenamiento, cámaras y retención.
/// </summary>
public partial class HealthViewModel : ObservableObject
{
    private readonly HealthService _healthService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<HealthViewModel> _logger;

    public ObservableCollection<HealthAlertItemViewModel> Alerts { get; } = new();

    [ObservableProperty]
    private string _summaryText = "Analizando estado de salud...";

    [ObservableProperty]
    private bool _hasAlerts;

    [ObservableProperty]
    private bool _hasHighAlerts;

    [ObservableProperty]
    private bool _isLoading;

    public HealthViewModel(
        HealthService healthService,
        IDialogService dialogService,
        ILogger<HealthViewModel> logger,
        VideoRetentionPro.Application.Common.IEventAggregator? eventAggregator = null)
    {
        _healthService = healthService;
        _dialogService = dialogService;
        _logger = logger;

        eventAggregator?.Subscribe<VideoRetentionPro.Presentation.Events.InventoryChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () => await RefreshAlertsAsync());
        });

        eventAggregator?.Subscribe<VideoRetentionPro.Presentation.Events.ConfigurationChangedEventArgs>(evt =>
        {
            _ = System.Windows.Application.Current?.Dispatcher?.InvokeAsync(async () => await RefreshAlertsAsync());
        });

        _ = RefreshAlertsAsync();
    }

    [RelayCommand]
    public async Task RefreshAlertsAsync()
    {
        IsLoading = true;
        SummaryText = "Analizando inventario y estado de cámaras...";

        try
        {
            var alerts = await _healthService.GetAlertsAsync();
            Alerts.Clear();

            foreach (var a in alerts)
            {
                Alerts.Add(new HealthAlertItemViewModel
                {
                    Severity = a.Severity,
                    Category = a.Category,
                    StoreName = a.StoreName,
                    Item = a.Item,
                    Detail = a.Detail,
                    LastSeenText = a.LastSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                });
            }

            var altas = alerts.Count(a => a.Severity == "Alta");
            var medias = alerts.Count(a => a.Severity == "Media");

            HasAlerts = alerts.Count > 0;
            HasHighAlerts = altas > 0;

            SummaryText = alerts.Count == 0
                ? "Sin alertas: todo el equipo inventariado se encuentra en estado correcto."
                : $"{alerts.Count} alerta(s) detectada(s): {altas} de severidad alta, {medias} de severidad media.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calculando alertas de salud");
            SummaryText = "Error al calcular alertas de salud.";
            _dialogService.ShowError($"Error: {ex.Message}", "Error");
        }
        finally
        {
            IsLoading = false;
        }
    }
}

public class HealthAlertItemViewModel
{
    public string Severity { get; set; } = "";
    public string Category { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string Item { get; set; } = "";
    public string Detail { get; set; } = "";
    public string LastSeenText { get; set; } = "";
    public bool IsHigh => Severity.Equals("Alta", StringComparison.OrdinalIgnoreCase);
}
