using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VideoRetentionPro.Domain.DTOs;

/// <summary>
/// Representa una actualización de progreso durante el análisis de una tienda.
/// Implementa INotifyPropertyChanged para permitir enlace de datos reactivo en WPF.
/// </summary>
public class AnalysisProgressUpdate : INotifyPropertyChanged
{
    private string _storeId = string.Empty;
    private string _storeName = string.Empty;
    private AnalysisStatus _status = AnalysisStatus.Pending;
    private string _message = string.Empty;
    private int? _currentChannel;
    private int? _totalChannels;
    private DateTime _timestamp = DateTime.Now;

    public string StoreId
    {
        get => _storeId;
        set => SetField(ref _storeId, value);
    }

    public string StoreName
    {
        get => _storeName;
        set => SetField(ref _storeName, value);
    }

    public AnalysisStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string Message
    {
        get => _message;
        set => SetField(ref _message, value);
    }

    public int? CurrentChannel
    {
        get => _currentChannel;
        set => SetField(ref _currentChannel, value);
    }

    public int? TotalChannels
    {
        get => _totalChannels;
        set => SetField(ref _totalChannels, value);
    }

    public DateTime Timestamp
    {
        get => _timestamp;
        set => SetField(ref _timestamp, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public enum AnalysisStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled
}
