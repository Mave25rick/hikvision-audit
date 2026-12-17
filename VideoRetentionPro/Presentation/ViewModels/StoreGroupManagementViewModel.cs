using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel de la ventana de mantenimiento de grupos de sucursales.
/// </summary>
public partial class StoreGroupManagementViewModel : ObservableObject
{
    private readonly IStoreGroupService _groupService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<StoreGroupManagementViewModel> _logger;

    public ObservableCollection<GroupItemViewModel> Groups { get; } = new();

    [ObservableProperty]
    private GroupItemViewModel? _selectedGroup;

    [ObservableProperty]
    private bool _hasSelectedGroup;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editingGroupName = string.Empty;

    [ObservableProperty]
    private string _editingGroupDescription = string.Empty;

    [ObservableProperty]
    private string _editingTitle = "Nuevo Grupo";

    private StoreGroupEntity? _currentEditingEntity;

    public Action? CloseAction { get; set; }

    public StoreGroupManagementViewModel(
        IStoreGroupService groupService,
        IDialogService dialogService,
        ILogger<StoreGroupManagementViewModel> logger)
    {
        _groupService = groupService;
        _dialogService = dialogService;
        _logger = logger;

        _ = LoadGroupsAsync();
    }

    partial void OnSelectedGroupChanged(GroupItemViewModel? value)
    {
        HasSelectedGroup = value != null;
    }

    [RelayCommand]
    public async Task LoadGroupsAsync()
    {
        try
        {
            var groups = await _groupService.GetAllGroupsAsync();
            Groups.Clear();

            foreach (var g in groups)
            {
                var count = await _groupService.GetStoreCountByGroupAsync(g.Id);
                Groups.Add(new GroupItemViewModel
                {
                    Id = g.Id,
                    Name = g.Name,
                    Description = g.Description ?? "",
                    StoreCount = count,
                    Entity = g
                });
            }

            if (Groups.Count > 0)
            {
                SelectedGroup = Groups[0];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al cargar grupos");
            _dialogService.ShowError($"Error al cargar grupos: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void StartNewGroup()
    {
        _currentEditingEntity = null;
        EditingTitle = "Crear Nuevo Grupo";
        EditingGroupName = string.Empty;
        EditingGroupDescription = string.Empty;
        IsEditing = true;
    }

    [RelayCommand]
    private void StartEditGroup()
    {
        if (SelectedGroup == null) return;

        _currentEditingEntity = SelectedGroup.Entity;
        EditingTitle = $"Editar Grupo - {SelectedGroup.Name}";
        EditingGroupName = SelectedGroup.Name;
        EditingGroupDescription = SelectedGroup.Description;
        IsEditing = true;
    }

    [RelayCommand]
    private async Task SaveEditingAsync()
    {
        if (string.IsNullOrWhiteSpace(EditingGroupName))
        {
            _dialogService.ShowMessage("El nombre del grupo es requerido.", "Validación");
            return;
        }

        try
        {
            if (_currentEditingEntity == null)
            {
                // Nuevo
                var newGroup = new StoreGroupEntity
                {
                    Name = EditingGroupName.Trim(),
                    Description = string.IsNullOrWhiteSpace(EditingGroupDescription) ? null : EditingGroupDescription.Trim()
                };
                await _groupService.CreateGroupAsync(newGroup);
            }
            else
            {
                // Editar
                _currentEditingEntity.Name = EditingGroupName.Trim();
                _currentEditingEntity.Description = string.IsNullOrWhiteSpace(EditingGroupDescription) ? null : EditingGroupDescription.Trim();
                await _groupService.UpdateGroupAsync(_currentEditingEntity);
            }

            IsEditing = false;
            await LoadGroupsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al guardar grupo");
            _dialogService.ShowError($"Error al guardar grupo: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void CancelEditing()
    {
        IsEditing = false;
    }

    [RelayCommand]
    private async Task DeleteGroupAsync()
    {
        if (SelectedGroup == null) return;

        try
        {
            var count = await _groupService.GetStoreCountByGroupAsync(SelectedGroup.Id);
            var msg = count > 0
                ? $"El grupo \"{SelectedGroup.Name}\" tiene {count} tienda(s) asignada(s).\nSi lo elimina, esas tiendas quedarán sin grupo.\n\n¿Continuar?"
                : $"¿Eliminar el grupo \"{SelectedGroup.Name}\"?";

            if (!_dialogService.Confirm(msg, "Confirmar Eliminación"))
                return;

            await _groupService.DeleteGroupAsync(SelectedGroup.Id);
            await LoadGroupsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al eliminar grupo");
            _dialogService.ShowError($"Error al eliminar grupo: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseAction?.Invoke();
    }
}

public class GroupItemViewModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int StoreCount { get; set; }
    public StoreGroupEntity Entity { get; set; } = null!;
}
