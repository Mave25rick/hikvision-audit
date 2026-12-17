using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// Modelo de selección granular de permisos (en vivo y reproducción) por cámara durante el alta de usuarios NVR.
/// </summary>
public partial class ChannelPermissionItemViewModel : ObservableObject
{
    public int ChannelNumber { get; set; }
    public string ChannelName { get; set; } = string.Empty;
    public string CameraType { get; set; } = "IP";
    public bool IsOnline { get; set; } = true;

    [ObservableProperty]
    private bool _allowLive = true;

    [ObservableProperty]
    private bool _allowPlayback = true;

    public bool IsSelected
    {
        get => AllowLive || AllowPlayback;
        set
        {
            AllowLive = value;
            AllowPlayback = value;
            OnPropertyChanged();
        }
    }
}

/// <summary>
/// ViewModel del asistente de aprovisionamiento individual y masivo de cuentas de usuario en grabadores NVR/DVR.
/// </summary>
public partial class CreateNvrUserViewModel : ObservableObject, IDisposable
{
    private readonly INvrUserManagementService _userService;
    private readonly IStoreService _storeService;
    private readonly IDialogService _dialogService;
    private CancellationTokenSource? _loadCamerasCts;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CreateNvrUserViewModel> _logger;

    public ObservableCollection<StoreEntity> Stores { get; } = new();
    public ObservableCollection<ChannelPermissionItemViewModel> CameraPermissions { get; } = new();

    public List<string> Roles { get; } = new() { "Operator", "Administrator", "User" };

    [ObservableProperty]
    private StoreEntity? _selectedStore;

    [ObservableProperty]
    private string _userName = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _selectedRole = "Operator";

    [ObservableProperty]
    private bool _allowPlayback = true;

    [ObservableProperty]
    private bool _allowLive = true;

    [ObservableProperty]
    private bool _allowLogSearch = false;

    [ObservableProperty]
    private bool _isLoadingCameras;

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public bool IsAdminRole => string.Equals(SelectedRole, "Administrator", StringComparison.OrdinalIgnoreCase);
    public bool IsNotAdminRole => !IsAdminRole;

    public event Action? RequestClose;

    public CreateNvrUserViewModel(
        INvrUserManagementService userService,
        IStoreService storeService,
        IDialogService dialogService,
        IServiceScopeFactory scopeFactory,
        ILogger<CreateNvrUserViewModel> logger,
        string? preselectedStoreId = null)
    {
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _storeService = storeService ?? throw new ArgumentNullException(nameof(storeService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _ = LoadStoresAsync(preselectedStoreId);
    }

    private async Task LoadStoresAsync(string? preselectedStoreId)
    {
        try
        {
            var list = await _storeService.GetAllStoresAsync();
            Stores.Clear();
            foreach (var s in list.Where(s => s.Enabled).OrderBy(s => s.Name))
            {
                Stores.Add(s);
            }

            if (!string.IsNullOrEmpty(preselectedStoreId))
            {
                SelectedStore = Stores.FirstOrDefault(s => s.Id == preselectedStoreId) ?? Stores.FirstOrDefault();
            }
            else
            {
                SelectedStore = Stores.FirstOrDefault();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar tiendas");
        }
    }

    partial void OnSelectedStoreChanged(StoreEntity? value)
    {
        _loadCamerasCts?.Cancel();
        _loadCamerasCts?.Dispose();
        _loadCamerasCts = null;

        if (value != null)
        {
            _loadCamerasCts = new CancellationTokenSource();
            _ = LoadStoreCamerasAsync(value, _loadCamerasCts.Token);
        }
        else
        {
            CameraPermissions.Clear();
        }
    }

    public void Dispose()
    {
        _loadCamerasCts?.Cancel();
        _loadCamerasCts?.Dispose();
        _loadCamerasCts = null;
    }

    partial void OnSelectedRoleChanged(string value)
    {
        OnPropertyChanged(nameof(IsAdminRole));
        OnPropertyChanged(nameof(IsNotAdminRole));
    }

    private async Task LoadStoreCamerasAsync(StoreEntity targetStore, CancellationToken ct)
    {
        var storeId = targetStore.Id;
        IsLoadingCameras = true;
        CameraPermissions.Clear();

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var cameras = await context.CameraInventory
                .AsNoTracking()
                .Where(c => c.StoreId == storeId && !c.IsRetired)
                .OrderBy(c => c.ChannelNumber)
                .ToListAsync(ct);

            var newItems = new List<ChannelPermissionItemViewModel>();
            if (cameras.Count > 0)
            {
                foreach (var cam in cameras)
                {
                    newItems.Add(new ChannelPermissionItemViewModel
                    {
                        ChannelNumber = cam.ChannelNumber,
                        ChannelName = string.IsNullOrWhiteSpace(cam.ChannelName) ? $"Canal {cam.ChannelNumber}" : cam.ChannelName,
                        CameraType = cam.CameraType,
                        IsOnline = cam.IsOnline,
                        AllowLive = true,
                        AllowPlayback = true
                    });
                }
            }
            else
            {
                bool loadedFromLiveDevice = false;
                var apiService = scope.ServiceProvider.GetService<IHikvisionApiService>();

                if (apiService != null)
                {
                    try
                    {
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linkedCts.CancelAfter(TimeSpan.FromSeconds(5));
                        var nvrConfig = new VideoRetentionPro.Domain.ValueObjects.NvrConfig
                        {
                            Ip = targetStore.Ip,
                            Port = targetStore.Port,
                            Username = targetStore.Username,
                            Password = targetStore.Password,
                            Protocol = targetStore.Protocol
                        };
                        var client = apiService.CreateAuthenticatedClient(nvrConfig);
                        var liveCameras = await apiService.GetCamerasAsync(client, linkedCts.Token);
                        if (liveCameras.Count > 0)
                        {
                            foreach (var cam in liveCameras.OrderBy(c => c.ChannelNumber))
                            {
                                newItems.Add(new ChannelPermissionItemViewModel
                                {
                                    ChannelNumber = cam.ChannelNumber,
                                    ChannelName = string.IsNullOrWhiteSpace(cam.Name) ? $"Canal {cam.ChannelNumber:D2}" : cam.Name,
                                    CameraType = cam.CameraType,
                                    IsOnline = cam.IsOnline,
                                    AllowLive = true,
                                    AllowPlayback = true
                                });
                            }
                            loadedFromLiveDevice = true;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception liveEx)
                    {
                        _logger.LogDebug(liveEx, "No se pudieron consultar cámaras en vivo para {storeId}; usando canales genéricos", storeId);
                    }
                }

                if (!loadedFromLiveDevice)
                {
                    for (int i = 1; i <= 16; i++)
                    {
                        newItems.Add(new ChannelPermissionItemViewModel
                        {
                            ChannelNumber = i,
                            ChannelName = $"Canal {i:D2}",
                            CameraType = "Canal Genérico",
                            IsOnline = true,
                            AllowLive = true,
                            AllowPlayback = true
                        });
                    }
                }
            }

            if (ct.IsCancellationRequested || SelectedStore?.Id != storeId)
                return;

            CameraPermissions.Clear();
            foreach (var item in newItems)
            {
                CameraPermissions.Add(item);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cargando cámaras de la tienda {storeId}", storeId);
        }
        finally
        {
            if (SelectedStore?.Id == storeId)
            {
                IsLoadingCameras = false;
            }
        }
    }

    [RelayCommand]
    public void SelectAllCameras(object? parameter)
    {
        bool select = parameter is bool b ? b : (parameter is string s && bool.TryParse(s, out var parsed) ? parsed : true);
        foreach (var c in CameraPermissions)
        {
            c.IsSelected = select;
        }
    }

    [RelayCommand]
    public async Task SaveUserAsync()
    {
        if (SelectedStore == null)
        {
            _dialogService.ShowMessage("Por favor seleccione una tienda destino.", "Validación");
            return;
        }

        var (isValidCreds, validationError) = VideoRetentionPro.Infrastructure.Hikvision.Parsing.HikvisionXmlParser.ValidateUserCredentialsForDevice(UserName, Password);
        if (!isValidCreds)
        {
            _dialogService.ShowMessage(validationError, "Validación de Seguridad Hikvision");
            return;
        }

        var channelPermissionsList = CameraPermissions.Select(c => new ChannelPermissionDto
        {
            ChannelNumber = c.ChannelNumber,
            ChannelName = c.ChannelName,
            AllowLive = c.AllowLive,
            AllowPlayback = c.AllowPlayback
        }).ToList();

        var request = new CreateNvrUserRequest
        {
            TargetStoreIds = new List<string> { SelectedStore.Id },
            UserName = UserName.Trim(),
            Password = Password,
            UserLevel = SelectedRole,
            AllowLive = AllowLive,
            AllowPlayback = AllowPlayback,
            AllowLogSearch = AllowLogSearch,
            ChannelPermissions = channelPermissionsList,
            Notes = $"Creado desde la consola central para {SelectedStore.Name}."
        };

        IsSaving = true;
        StatusText = $"Creando usuario '{request.UserName}' en {SelectedStore.Name}...";

        try
        {
            var (success, message) = await _userService.CreateUserAsync(request);

            if (success)
            {
                _dialogService.ShowMessage(
                    $"La cuenta '{request.UserName}' ha sido creada en el grabador de {SelectedStore.Name}.\n\n" +
                    $"Rol: {request.UserLevel}\n" +
                    $"Cámaras permitidas: {(IsAdminRole ? "Todas (Admin)" : channelPermissionsList.Count(c => c.AllowLive || c.AllowPlayback).ToString())}",
                    "Usuario Creado Exitosamente");
                RequestClose?.Invoke();
            }
            else
            {
                _dialogService.ShowError(message, "Error al Crear Usuario");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Excepción al crear usuario");
            _dialogService.ShowError(ex.Message, "Error Inesperado");
        }
        finally
        {
            IsSaving = false;
            StatusText = string.Empty;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        RequestClose?.Invoke();
    }
}
