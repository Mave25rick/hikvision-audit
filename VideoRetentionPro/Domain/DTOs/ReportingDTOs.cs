using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VideoRetentionPro.Domain.DTOs;

/// <summary>
/// DTO para entrada manual de resultados de canal.
/// Usado cuando el usuario edita análisis manualmente.
/// </summary>
public class ManualChannelResult : INotifyPropertyChanged
{
    private int _channelNumber;
    private string? _channelName;
    private DateTime? _firstClipDate;
    private double _retentionDays;
    private string _status = "OK";
    private bool _hasRecording = true;
    private bool _isSynchronizing;

    public int ChannelNumber
    {
        get => _channelNumber;
        set { if (_channelNumber != value) { _channelNumber = value; OnPropertyChanged(); } }
    }

    public string? ChannelName
    {
        get => _channelName;
        set { if (_channelName != value) { _channelName = value; OnPropertyChanged(); } }
    }

    public DateTime? FirstClipDate
    {
        get => _firstClipDate;
        set { if (_firstClipDate != value) { _firstClipDate = value; OnPropertyChanged(); } }
    }

    public double RetentionDays
    {
        get => _retentionDays;
        set { if (_retentionDays != value) { _retentionDays = value; OnPropertyChanged(); } }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();

                if (!_isSynchronizing)
                {
                    _isSynchronizing = true;
                    try
                    {
                        if (value.Equals("NO VIDEO", StringComparison.OrdinalIgnoreCase) || 
                            value.Equals("ERROR", StringComparison.OrdinalIgnoreCase) ||
                            value.Equals("SIN VIDEO", StringComparison.OrdinalIgnoreCase))
                        {
                            HasRecording = false;
                        }
                        else if (value.Equals("OK", StringComparison.OrdinalIgnoreCase))
                        {
                            HasRecording = true;
                        }
                    }
                    finally
                    {
                        _isSynchronizing = false;
                    }
                }
            }
        }
    }

    public bool HasRecording
    {
        get => _hasRecording;
        set
        {
            if (_hasRecording != value)
            {
                _hasRecording = value;
                OnPropertyChanged();

                if (!_isSynchronizing)
                {
                    _isSynchronizing = true;
                    try
                    {
                        if (!value && Status.Equals("OK", StringComparison.OrdinalIgnoreCase))
                        {
                            Status = "NO VIDEO";
                        }
                        else if (value && (Status.Equals("NO VIDEO", StringComparison.OrdinalIgnoreCase) || Status.Equals("SIN VIDEO", StringComparison.OrdinalIgnoreCase)))
                        {
                            Status = "OK";
                        }
                    }
                    finally
                    {
                        _isSynchronizing = false;
                    }
                }
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// DTO para visualización de análisis pendientes de revisión.
/// </summary>
public class AnalysisReviewItemDto : INotifyPropertyChanged
{
    private bool _isSelected;

    public int AnalysisId { get; set; }
    public string StoreId { get; set; } = string.Empty;
    public string StoreName { get; set; } = string.Empty;
    public DateTime AnalysisDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ValidationStatus { get; set; } = string.Empty;
    public string AnalysisType { get; set; } = string.Empty;
    public int TotalChannels { get; set; }
    public int ValidChannels { get; set; }
    public double AvgRetentionDays { get; set; }
    public string ChannelsDisplay => $"{ValidChannels}/{TotalChannels}";
    public string RetentionDisplay => $"{AvgRetentionDays:F0}d";
    public bool IsManuallyEdited { get; set; }
    public string? IntegrityMode { get; set; }
    public double? AvgContinuityPercentage { get; set; }
    public string ContinuityDisplay => AvgContinuityPercentage.HasValue ? $"{AvgContinuityPercentage.Value:F0}%" : "100%";
    public string IntegrityModeDisplay => VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(IntegrityMode ?? VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.SmartContinuity);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// DTO para visualización de históricos consolidados.
/// </summary>
public class ConsolidatedReportViewModel
{
    public int ReportId { get; set; }
    public int Id => ReportId; // Alias
    public string Name { get; set; } = string.Empty;
    public string ReportName => Name; // Alias
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public int TotalStores { get; set; }
    public int TotalChannels { get; set; }
    public int AnalysesCount { get; set; }
    public double AvgRetentionDays { get; set; }
    public double AverageRetention => AvgRetentionDays;
    public double CoveragePercentage { get; set; }
    public string PeriodDisplay => $"{PeriodStart:dd/MM} - {PeriodEnd:dd/MM/yyyy}";
}
