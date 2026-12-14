using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Validation;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del formulario de registro y edición de parámetros de red y credenciales de un grabador NVR/DVR.
/// </summary>
public partial class StoreEditViewModel : ObservableObject
{
    private readonly IDialogService _dialogService;
    private readonly List<StoreEntity>? _existingStores;
    private readonly bool _isNewStore;

    public StoreEntity Store { get; }
    public ObservableCollection<GroupComboItem> Groups { get; } = new();
    public ObservableCollection<string> DeviceTypes { get; } = new() { "NVR", "DVR", "HVR" };

    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private GroupComboItem? _selectedGroup;

    [ObservableProperty]
    private string _selectedDeviceType = "NVR";

    [ObservableProperty]
    private string _ip = string.Empty;

    [ObservableProperty]
    private int _port = 80;

    [ObservableProperty]
    private string _protocol = "http";

    [ObservableProperty]
    private string _username = "admin";

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _enabled = true;

    [ObservableProperty]
    private string _windowTitle = "Nueva Tienda";

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    public bool DialogResult { get; private set; }
    public Action? CloseAction { get; set; }

    public StoreEditViewModel(
        StoreEntity? existingStore,
        List<StoreEntity>? allStores,
        List<StoreGroupEntity>? groups,
        IDialogService dialogService,
        AppSettings? appSettings = null)
    {
        _dialogService = dialogService;
        _existingStores = allStores;
        Store = existingStore ?? new StoreEntity();
        _isNewStore = string.IsNullOrEmpty(existingStore?.Id);

        // Cargar grupos
        Groups.Add(new GroupComboItem(null, "— Sin grupo —"));
        if (groups != null)
        {
            foreach (var g in groups.OrderBy(g => g.Name))
            {
                Groups.Add(new GroupComboItem(g.Id, g.Name));
            }
        }

        if (_isNewStore)
        {
            WindowTitle = "Nuevo Grabador / Tienda";
            GenerateSequentialId();
            SelectedGroup = Groups[0];
            SelectedDeviceType = "NVR";
            Protocol = "http";
            Port = appSettings?.DefaultNvrPort > 0 ? appSettings.DefaultNvrPort : 80;
            Username = !string.IsNullOrWhiteSpace(appSettings?.DefaultNvrUsername) ? appSettings.DefaultNvrUsername : "admin";
            Enabled = true;
        }
        else
        {
            WindowTitle = $"Editar Grabador - {Store.Name}";
            Id = Store.Id;
            Name = Store.Name;
            SelectedGroup = Groups.FirstOrDefault(g => g.Id == Store.GroupId) ?? Groups[0];
            SelectedDeviceType = string.IsNullOrWhiteSpace(Store.DeviceType) ? "NVR" : Store.DeviceType.ToUpperInvariant();
            Ip = Store.Ip;
            Port = Store.Port == 0 ? 80 : Store.Port;
            Protocol = string.IsNullOrWhiteSpace(Store.Protocol) ? "http" : Store.Protocol.ToLower();
            Username = Store.Username;
            Password = Store.Password;
            Enabled = Store.Enabled;
        }
    }

    private void GenerateSequentialId()
    {
        int nextNumber = 1;
        if (_existingStores != null && _existingStores.Count > 0)
        {
            var numericIds = _existingStores
                .Select(s => s.Id)
                .Where(id => int.TryParse(id, out _))
                .Select(int.Parse)
                .ToList();

            if (numericIds.Count > 0)
            {
                nextNumber = numericIds.Max() + 1;
            }
        }

        Id = nextNumber.ToString("D6");
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            ValidationMessage = "El ID de tienda es requerido.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationMessage = "El nombre de tienda es requerido.";
            return;
        }

        var ipInput = Ip.Trim();
        var (ipValid, ipError) = InputValidator.ValidateIPv4(ipInput);
        if (!ipValid)
        {
            ValidationMessage = $"IP inválida: {ipError}";
            return;
        }

        var usernameInput = Username.Trim();
        var (userValid, userError) = InputValidator.ValidateUsername(usernameInput);
        if (!userValid)
        {
            ValidationMessage = $"Usuario inválido: {userError}";
            return;
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            ValidationMessage = "La contraseña del NVR es requerida.";
            return;
        }

        var protocolInput = Protocol.Trim();
        var (protocolValid, protocolError) = InputValidator.ValidateProtocol(protocolInput);
        if (!protocolValid)
        {
            ValidationMessage = $"Protocolo inválido: {protocolError}";
            return;
        }

        var (portValid, portError) = InputValidator.ValidatePort(Port);
        if (!portValid)
        {
            ValidationMessage = $"Puerto inválido: {portError}";
            return;
        }

        if (_isNewStore && _existingStores != null)
        {
            if (_existingStores.Any(s => s.Id == Id.Trim()))
            {
                ValidationMessage = $"Ya existe una tienda con el ID '{Id.Trim()}'.";
                return;
            }
        }

        Store.Id = Id.Trim();
        Store.Name = Name.Trim();
        Store.GroupId = SelectedGroup?.Id;
        Store.DeviceType = SelectedDeviceType ?? "NVR";
        Store.Ip = ipInput;
        Store.Username = usernameInput;
        Store.Password = Password;
        Store.Protocol = protocolInput.ToLower();
        Store.Port = Port;
        Store.Enabled = Enabled;
        Store.UpdatedAt = DateTime.UtcNow;
        if (_isNewStore) Store.CreatedAt = DateTime.UtcNow;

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

public class GroupComboItem
{
    public int? Id { get; }
    public string DisplayName { get; }

    public GroupComboItem(int? id, string displayName)
    {
        Id = id;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}
