using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del editor manual de fechas de retención y estados por canal durante la revisión de un análisis.
/// </summary>
public partial class ManualAnalysisEditorViewModel : ObservableObject
{
    private readonly AnalysisReviewService _reviewService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<ManualAnalysisEditorViewModel> _logger;
    private readonly int _analysisId;

    public ObservableCollection<ManualChannelResult> Channels { get; } = new();

    [ObservableProperty]
    private string _storeInfo = "Cargando datos...";

    [ObservableProperty]
    private ManualChannelResult? _selectedChannel;

    [ObservableProperty]
    private bool _hasSelectedChannel;

    [ObservableProperty]
    private bool _isSaving;

    public bool DialogResult { get; private set; }
    public Action? CloseAction { get; set; }

    public ManualAnalysisEditorViewModel(
        int analysisId,
        AnalysisReviewService reviewService,
        IDialogService dialogService,
        ILogger<ManualAnalysisEditorViewModel> logger)
    {
        _analysisId = analysisId;
        _reviewService = reviewService;
        _dialogService = dialogService;
        _logger = logger;

        _ = LoadAnalysisAsync();
    }

    [ObservableProperty]
    private bool? _areAllChannelsRecording = true;

    private bool _isUpdatingAllChannels;

    partial void OnAreAllChannelsRecordingChanged(bool? value)
    {
        if (_isUpdatingAllChannels || !value.HasValue) return;
        ToggleAllChannelsRecording(value.Value);
    }

    [RelayCommand]
    public void ToggleAllChannelsRecording(bool recording)
    {
        if (_isUpdatingAllChannels) return;
        _isUpdatingAllChannels = true;

        try
        {
            foreach (var channel in Channels)
            {
                channel.HasRecording = recording;
            }
            UpdateAreAllChannelsRecordingState();
        }
        finally
        {
            _isUpdatingAllChannels = false;
        }
    }

    public void UpdateAreAllChannelsRecordingState()
    {
        if (_isUpdatingAllChannels) return;

        _isUpdatingAllChannels = true;
        try
        {
            if (Channels.Count == 0)
            {
                AreAllChannelsRecording = false;
                return;
            }

            var recordingCount = Channels.Count(c => c.HasRecording);
            if (recordingCount == Channels.Count)
            {
                AreAllChannelsRecording = true;
            }
            else if (recordingCount == 0)
            {
                AreAllChannelsRecording = false;
            }
            else
            {
                AreAllChannelsRecording = null;
            }
        }
        finally
        {
            _isUpdatingAllChannels = false;
        }
    }

    partial void OnSelectedChannelChanged(ManualChannelResult? value)
    {
        HasSelectedChannel = value != null;
    }

    private void OnChannelItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ManualChannelResult.HasRecording) or nameof(ManualChannelResult.Status))
        {
            UpdateAreAllChannelsRecordingState();
        }
    }

    public async Task LoadAnalysisAsync()
    {
        try
        {
            var analysis = await _reviewService.GetAnalysisWithDetailsAsync(_analysisId);
            if (analysis == null)
            {
                _dialogService.ShowError("Análisis no encontrado", "Error");
                CloseAction?.Invoke();
                return;
            }

            var storeName = analysis.Store?.Name ?? analysis.StoreId;
            StoreInfo = $"Tienda: {storeName} | Total canales: {analysis.ChannelResults.Count}";

            foreach (var old in Channels)
            {
                old.PropertyChanged -= OnChannelItemPropertyChanged;
            }
            Channels.Clear();

            foreach (var c in analysis.ChannelResults.OrderBy(c => c.ChannelNumber))
            {
                var ch = new ManualChannelResult
                {
                    ChannelNumber = c.ChannelNumber,
                    ChannelName = c.ChannelName ?? $"Cámara {c.ChannelNumber}",
                    FirstClipDate = c.FirstClipDate,
                    RetentionDays = c.RetentionDays,
                    HasRecording = c.Status == "OK",
                    Status = c.Status
                };

                ch.PropertyChanged += OnChannelItemPropertyChanged;
                Channels.Add(ch);
            }

            UpdateAreAllChannelsRecordingState();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar análisis para edición manual");
            _dialogService.ShowError($"Error al cargar datos: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void AddChannel()
    {
        int nextNumber = Channels.Count > 0 ? Channels.Max(c => c.ChannelNumber) + 1 : 1;
        var ch = new ManualChannelResult
        {
            ChannelNumber = nextNumber,
            ChannelName = $"Cámara {nextNumber}",
            FirstClipDate = DateTime.Today.AddDays(-30),
            RetentionDays = 30,
            HasRecording = true,
            Status = "OK"
        };

        ch.PropertyChanged += OnChannelItemPropertyChanged;
        Channels.Add(ch);
        UpdateAreAllChannelsRecordingState();
    }

    [RelayCommand]
    private void RemoveChannel()
    {
        if (SelectedChannel != null)
        {
            SelectedChannel.PropertyChanged -= OnChannelItemPropertyChanged;
            Channels.Remove(SelectedChannel);
            UpdateAreAllChannelsRecordingState();
        }
    }

    [RelayCommand]
    private async Task ImportCsvAsync()
    {
        var openDialog = new OpenFileDialog
        {
            Filter = "Archivos CSV (*.csv)|*.csv|Todos los archivos (*.*)|*.*",
            Title = "Importar Canales desde CSV"
        };

        if (openDialog.ShowDialog() == true)
        {
            try
            {
                var lines = await File.ReadAllLinesAsync(openDialog.FileName);
                int imported = 0;

                foreach (var line in lines.Skip(1))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var parts = line.Split(',');
                    if (parts.Length < 4) continue;

                    var status = parts.Length > 5 ? parts[5].Trim() : "OK";
                    bool hasRecording = parts.Length > 4
                        ? ParseCsvBool(parts[4])
                        : !status.Equals("NO VIDEO", StringComparison.OrdinalIgnoreCase) && !status.Equals("ERROR", StringComparison.OrdinalIgnoreCase);

                    var channel = new ManualChannelResult
                    {
                        ChannelNumber = int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) ? num : 0,
                        ChannelName = parts[1].Trim(),
                        FirstClipDate = TryParseCsvDate(parts[2]),
                        RetentionDays = double.TryParse(parts[3].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double days) ? days : 0,
                        HasRecording = hasRecording,
                        Status = status
                    };

                    channel.PropertyChanged += OnChannelItemPropertyChanged;
                    Channels.Add(channel);
                    imported++;
                }

                UpdateAreAllChannelsRecordingState();
                _dialogService.ShowMessage($"Importados {imported} canales desde CSV exitosamente.", "Importación");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error importando CSV");
                _dialogService.ShowError($"Error al importar CSV: {ex.Message}", "Error");
            }
        }
    }

    private static bool ParseCsvBool(string value)
    {
        var v = value.Trim();
        return v.Equals("true", StringComparison.OrdinalIgnoreCase)
            || v == "1"
            || v.Equals("si", StringComparison.OrdinalIgnoreCase)
            || v.Equals("sí", StringComparison.OrdinalIgnoreCase)
            || v.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? TryParseCsvDate(string value)
    {
        var v = value.Trim();
        if (string.IsNullOrEmpty(v)) return null;

        string[] formats = { "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss" };
        if (DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact;
        if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed;
        return null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Channels.Count == 0)
        {
            _dialogService.ShowMessage("Agregue al menos un canal antes de guardar.", "Validación");
            return;
        }

        IsSaving = true;
        try
        {
            await _reviewService.UpdateAnalysisWithManualDataAsync(
                _analysisId,
                Channels.ToList(),
                "Edición manual desde UI WPF",
                "Usuario");

            DialogResult = true;
            _dialogService.ShowMessage("Análisis actualizado correctamente.", "Guardado");
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error guardando análisis manual");
            _dialogService.ShowError($"Error al guardar: {ex.Message}", "Error");
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        DialogResult = false;
        CloseAction?.Invoke();
    }
}
