using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del diálogo de edición de metadatos técnicos (modelo, número de serie y notas) de un activo inventariado.
/// </summary>
public partial class AssetEditViewModel : ObservableObject
{
    [ObservableProperty]
    private string _windowTitle = "Editar Activo / Control Técnico";

    [ObservableProperty]
    private string _assetCategory = ""; // "Cámara", "Disco Duro", "Grabador NVR"

    [ObservableProperty]
    private string _identifier = ""; // "Canal 1", "Slot 1", "ID Tienda"

    [ObservableProperty]
    private string _storeName = "";

    [ObservableProperty]
    private string _serialNumber = "";

    [ObservableProperty]
    private string _model = "";

    [ObservableProperty]
    private string _notes = "";

    public string AssetId { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty; // "Camera", "Disk", "Recorder"

    public bool DialogResult { get; private set; }
    public Action? CloseAction { get; set; }

    [RelayCommand]
    private void Save()
    {
        DialogResult = true;
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        DialogResult = false;
        CloseAction?.Invoke();
    }
}
