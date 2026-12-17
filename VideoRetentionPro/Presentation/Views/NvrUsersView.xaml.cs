using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class NvrUsersView : UserControl
{
    public NvrUsersView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is NvrUsersViewModel oldVm)
        {
            oldVm.RequestOpenUserDetail -= OpenUserDetail;
            oldVm.RequestOpenExportHistory -= OpenExportHistory;
        }
        if (e.NewValue is NvrUsersViewModel newVm)
        {
            newVm.RequestOpenUserDetail += OpenUserDetail;
            newVm.RequestOpenExportHistory += OpenExportHistory;
        }
    }

    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid ||
            ItemsControl.ContainerFromElement(grid, e.OriginalSource as DependencyObject) is not DataGridRow ||
            e.OriginalSource is System.Windows.Controls.Primitives.ToggleButton)
        {
            return;
        }

        if (DataContext is NvrUsersViewModel vm && vm.SelectedUser != null)
        {
            vm.ViewUserDetailCommand.Execute(vm.SelectedUser);
        }
    }

    private async void OpenUserDetail(NvrUserAccountItemViewModel item)
    {
        if (DataContext is NvrUsersViewModel mainVm)
        {
            var sp = App.ServiceProvider;
            var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
            var userService = sp.GetRequiredService<INvrUserManagementService>();
            var apiService = sp.GetRequiredService<IHikvisionApiService>();
            var dialogService = sp.GetRequiredService<IDialogService>();
            var logger = sp.GetRequiredService<ILogger<NvrUserDetailViewModel>>();

            var vm = new NvrUserDetailViewModel(item, scopeFactory, userService, apiService, dialogService, logger);
            var window = new NvrUserDetailWindow(vm)
            {
                Owner = Window.GetWindow(this)
            };

            window.ShowDialog();

            if (vm.WasDeleted || vm.HasStateChanged)
            {
                try
                {
                    await mainVm.RefreshUsersListAsync();
                    await mainVm.RefreshAlertsListAsync();
                }
                catch (System.Exception ex)
                {
                    logger.LogError(ex, "Error al refrescar la lista de usuarios tras actualizar cuenta");
                }
            }
        }
    }

    private async void OnCreateUserClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NvrUsersViewModel mainVm)
        {
            var sp = App.ServiceProvider;
            var userService = sp.GetRequiredService<INvrUserManagementService>();
            var storeService = sp.GetRequiredService<IStoreService>();
            var dialogService = sp.GetRequiredService<IDialogService>();
            var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
            var logger = sp.GetRequiredService<ILogger<CreateNvrUserViewModel>>();

            string? preselectedStoreId = mainVm.SelectedStoreFilter?.Id;
            var vm = new CreateNvrUserViewModel(userService, storeService, dialogService, scopeFactory, logger, preselectedStoreId);
            var window = new CreateNvrUserWindow(vm)
            {
                Owner = Window.GetWindow(this)
            };

            window.ShowDialog();
            try
            {
                await mainVm.RefreshUsersListAsync();
                await mainVm.RefreshAlertsListAsync();
            }
            catch (System.Exception ex)
            {
                logger.LogError(ex, "Error al refrescar la lista de usuarios tras crear cuenta");
            }
        }
    }

    private void OpenExportHistory()
    {
        if (DataContext is NvrUsersViewModel mainVm)
        {
            var sp = App.ServiceProvider;
            var userService = sp.GetRequiredService<INvrUserManagementService>();
            var storeService = sp.GetRequiredService<IStoreService>();
            var exportService = sp.GetRequiredService<INvrUserExportService>();
            var dialogService = sp.GetRequiredService<IDialogService>();
            var logger = sp.GetRequiredService<ILogger<ExportNvrUsersHistoryViewModel>>();

            string? preselectedStoreId = mainVm.SelectedStoreFilter?.Id;
            string? preselectedStatus = mainVm.SelectedStatusFilter;
            var vm = new ExportNvrUsersHistoryViewModel(userService, storeService, exportService, dialogService, logger, preselectedStoreId, preselectedStatus);
            var window = new ExportNvrUsersHistoryWindow(vm)
            {
                Owner = Window.GetWindow(this)
            };

            window.ShowDialog();
        }
    }
}
