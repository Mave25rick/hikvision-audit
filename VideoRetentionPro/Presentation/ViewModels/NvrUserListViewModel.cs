using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel de inspección rápida en vivo de usuarios, sesiones activas, discos y eventos recientes de un grabador.
/// </summary>
public partial class NvrUserListViewModel : ObservableObject, IDisposable
{
    private readonly IHikvisionApiService _apiService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<NvrUserListViewModel> _logger;
    private readonly StoreEntity _store;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public ObservableCollection<NvrUser> Users { get; } = new();
    public ObservableCollection<NvrSession> Sessions { get; } = new();
    public ObservableCollection<HddInfo> Disks { get; } = new();
    public ObservableCollection<SecurityLogEventDto> LoginLogs { get; } = new();

    [ObservableProperty]
    private string _windowTitle = "Estado del Grabador";

    [ObservableProperty]
    private string _statusText = "Conectando con el dispositivo...";

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _isLoading;

    private static void RunOnUi(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    public NvrUserListViewModel(
        StoreEntity store,
        IHikvisionApiService apiService,
        IDialogService dialogService,
        ILogger<NvrUserListViewModel> logger,
        int initialTabIndex = 0)
    {
        _store = store;
        _apiService = apiService;
        _dialogService = dialogService;
        _logger = logger;
        _selectedTabIndex = initialTabIndex;

        WindowTitle = $"Estado del NVR: {_store.Name} ({_store.Ip})";

        _ = RefreshDataAsync();
    }

    [RelayCommand]
    public async Task RefreshDataAsync()
    {
        if (_disposed) return;

        var prev = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        var localCts = _cts!;
        var token = localCts.Token;

        RunOnUi(() =>
        {
            IsLoading = true;
            StatusText = "Consultando datos al dispositivo...";
        });

        try
        {
            var nvr = new NvrConfig
            {
                Ip = _store.Ip,
                Port = _store.Port,
                Username = _store.Username,
                Password = _store.Password,
                Protocol = _store.Protocol
            };

            var client = _apiService.CreateAuthenticatedClient(nvr);
            var errors = new List<string>();

            async Task<T> SafeFetchAsync<T>(Func<Task<T>> action, string componentName, T fallback)
            {
                try
                {
                    return await action();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error al consultar {Component} del NVR {Ip}", componentName, _store.Ip);
                    lock (errors)
                    {
                        errors.Add(componentName);
                    }
                    return fallback;
                }
            }

            var usersTask = SafeFetchAsync(() => _apiService.GetUsersAsync(client, token), "usuarios", new List<NvrUser>());
            var sessionsTask = SafeFetchAsync(() => _apiService.GetActiveSessionsAsync(client, token), "sesiones", new List<NvrSession>());
            var storageTask = SafeFetchAsync(() => _apiService.GetStorageStatusAsync(client, token), "discos", new List<HddInfo>());
            var logsTask = SafeFetchAsync(() => _apiService.GetSecurityLogsAsync(client, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, token), "logs", new List<SecurityLogEventDto>());

            await Task.WhenAll(usersTask, sessionsTask, storageTask, logsTask);
            if (_disposed || token.IsCancellationRequested) return;

            var users = await usersTask;
            var sessions = await sessionsTask;
            var disks = await storageTask;
            var logs = await logsTask;

            RunOnUi(() =>
            {
                if (_disposed || token.IsCancellationRequested) return;

                Users.Clear();
                foreach (var u in users) Users.Add(u);

                Sessions.Clear();
                foreach (var s in sessions) Sessions.Add(s);

                Disks.Clear();
                foreach (var d in disks) Disks.Add(d);

                LoginLogs.Clear();
                foreach (var l in logs) LoginLogs.Add(l);

                if (errors.Count == 4)
                {
                    StatusText = "Error: No se pudo obtener información del NVR.";
                    _dialogService.ShowError($"No fue posible comunicarse con el NVR {_store.Ip}.\nVerifique conectividad y credenciales.", "Error de Conexión");
                }
                else if (errors.Count > 0)
                {
                    StatusText = $"Datos actualizados parcialmente (falló: {string.Join(", ", errors)}). Usuarios: {Users.Count}, Sesiones: {Sessions.Count}, Logs: {LoginLogs.Count}, Discos: {Disks.Count}.";
                }
                else
                {
                    StatusText = $"Datos actualizados. Usuarios: {Users.Count}, Sesiones: {Sessions.Count}, Logs: {LoginLogs.Count}, Discos: {Disks.Count}.";
                }
            });
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) RunOnUi(() => StatusText = "Consulta cancelada.");
        }
        catch (Exception ex)
        {
            if (_disposed || token.IsCancellationRequested) return;
            _logger.LogError(ex, "Error al consultar estado del NVR {Ip}", _store.Ip);
            RunOnUi(() => StatusText = $"Error: {ex.Message}");
            _dialogService.ShowError($"Error al conectar con el NVR:\n{ex.Message}", "Error de Conexión");
        }
        finally
        {
            if (!_disposed) RunOnUi(() => IsLoading = false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var current = Interlocked.Exchange(ref _cts, null);
        if (current != null)
        {
            try { current.Cancel(); } catch { }
            current.Dispose();
        }
    }
}
