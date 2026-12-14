using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VideoRetentionPro.Application.Security;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Presentation.Services;
using VideoRetentionPro.Presentation.ViewModels;
using Xunit;

namespace VideoRetentionPro.Tests;

public class NvrUserExportTests
{
    private readonly NvrUserExportService _exportService;

    public NvrUserExportTests()
    {
        _exportService = new NvrUserExportService(NullLogger<NvrUserExportService>.Instance);
    }

    private List<NvrUserAccountEntity> CreateSampleUsers()
    {
        var storeA = new StoreEntity { Id = "STORE-01", Name = "Sucursal Central", Ip = "192.168.1.100" };
        var storeB = new StoreEntity { Id = "STORE-02", Name = "Sucursal Norte", Ip = "192.168.2.100" };

        return new List<NvrUserAccountEntity>
        {
            new()
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeA.Id,
                Store = storeA,
                NvrUserId = 1,
                UserName = "admin",
                UserLevel = "Administrator",
                AllowedChannels = "*",
                AllowLive = true,
                AllowPlayback = true,
                AllowLogSearch = true,
                IsAuthorized = true,
                IsRetired = false,
                CreatedAtOnDevice = new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc),
                FirstDetectedAt = new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc),
                LastSeenAt = new DateTime(2026, 3, 20, 15, 0, 0, DateTimeKind.Utc),
                CreatedByDeviceUser = "system",
                CreatedFromIp = "127.0.0.1"
            },
            new()
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeA.Id,
                Store = storeA,
                NvrUserId = 2,
                UserName = "operador_central",
                UserLevel = "Operator",
                AllowedChannels = "1,2,3",
                AllowLive = true,
                AllowPlayback = false,
                AllowLogSearch = false,
                IsAuthorized = true,
                IsRetired = false,
                CreatedAtOnDevice = new DateTime(2026, 2, 10, 14, 30, 0, DateTimeKind.Utc),
                FirstDetectedAt = new DateTime(2026, 2, 10, 14, 30, 0, DateTimeKind.Utc),
                LastSeenAt = new DateTime(2026, 3, 22, 11, 0, 0, DateTimeKind.Utc),
                CreatedByDeviceUser = "admin",
                CreatedFromIp = "192.168.1.50"
            },
            new()
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeB.Id,
                Store = storeB,
                NvrUserId = 3,
                UserName = "usuario_clandestino",
                UserLevel = "Operator",
                AllowedChannels = "1",
                AllowLive = true,
                AllowPlayback = true,
                AllowLogSearch = false,
                IsAuthorized = false, // Sospechoso
                IsRetired = false,
                CreatedAtOnDevice = new DateTime(2026, 3, 5, 23, 15, 0, DateTimeKind.Utc),
                FirstDetectedAt = new DateTime(2026, 3, 5, 23, 15, 0, DateTimeKind.Utc),
                LastSeenAt = new DateTime(2026, 3, 23, 8, 0, 0, DateTimeKind.Utc),
                CreatedByDeviceUser = "admin",
                CreatedFromIp = "192.168.100.99"
            },
            new()
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeB.Id,
                Store = storeB,
                NvrUserId = 4,
                UserName = "ex_empleado",
                UserLevel = "User",
                AllowedChannels = "0",
                AllowLive = false,
                AllowPlayback = false,
                AllowLogSearch = false,
                IsAuthorized = false,
                IsRetired = true, // Retirado
                CreatedAtOnDevice = new DateTime(2025, 11, 1, 9, 0, 0, DateTimeKind.Utc),
                FirstDetectedAt = new DateTime(2025, 11, 1, 9, 0, 0, DateTimeKind.Utc),
                LastSeenAt = new DateTime(2025, 12, 15, 18, 0, 0, DateTimeKind.Utc),
                CreatedByDeviceUser = "admin",
                CreatedFromIp = "192.168.2.20"
            }
        };
    }

    [Fact]
    public void GenerateExcelReport_CreatesValidWorkbookWithTwoSheets()
    {
        // Arrange
        var users = CreateSampleUsers();

        // Act
        var bytes = _exportService.GenerateExcelReport(
            users,
            storeFilterName: "Todas",
            roleFilter: "Todos",
            statusFilter: "Todas",
            dateFilterDescription: "Período Completo",
            generatedBy: "Admin Tester");

        // Assert
        bytes.Should().NotBeNull();
        bytes.Length.Should().BeGreaterThan(1000);

        using var ms = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(ms);

        workbook.Worksheets.Should().Contain(ws => ws.Name == "Cuentas y Auditoría");
        workbook.Worksheets.Should().Contain(ws => ws.Name == "Resumen y Estadísticas");

        // Validar Hoja 1: Detalle de cuentas
        var wsDetails = workbook.Worksheet("Cuentas y Auditoría");
        wsDetails.Cell(4, 1).GetString().Should().Be("Sucursal / Tienda");
        wsDetails.Cell(4, 4).GetString().Should().Be("Nombre de Usuario");
        wsDetails.Cell(4, 6).GetString().Should().Be("Estado de Identidad");

        // 4 usuarios de prueba -> filas 5 a 8
        wsDetails.Cell(5, 4).GetString().Should().Be("admin");
        wsDetails.Cell(6, 4).GetString().Should().Be("operador_central");
        wsDetails.Cell(7, 4).GetString().Should().Be("usuario_clandestino");
        wsDetails.Cell(8, 4).GetString().Should().Be("ex_empleado");

        // Validar badges de estado
        wsDetails.Cell(5, 6).GetString().Should().Contain("Autorizado");
        wsDetails.Cell(7, 6).GetString().Should().Contain("Usuario Temporal");
        wsDetails.Cell(8, 6).GetString().Should().Contain("Retirado");

        // Validar Hoja 2: Resumen y Estadísticas
        var wsSummary = workbook.Worksheet("Resumen y Estadísticas");
        wsSummary.Cell(1, 1).GetString().Should().Be("RESUMEN EJECUTIVO DE IDENTIDADES CCTV");
    }

    [Fact]
    public void MonthlyAggregation_CalculatesCountsByMonthProperly()
    {
        // Arrange
        var users = CreateSampleUsers();

        // Act
        var bytes = _exportService.GenerateExcelReport(users);

        using var ms = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(ms);
        var wsSummary = workbook.Worksheet("Resumen y Estadísticas");

        // Buscar texto de sección mensual
        var foundHeader = false;
        int monthlyHeaderRow = -1;
        for (int r = 1; r <= 30; r++)
        {
            if (wsSummary.Cell(r, 1).GetString().Contains("CUENTAS CREADAS POR MES"))
            {
                foundHeader = true;
                monthlyHeaderRow = r;
                break;
            }
        }

        foundHeader.Should().BeTrue("debe existir la sección de cuentas creadas por mes");

        // Fila siguiente es el encabezado de columnas (Período, Mes, Total, etc.)
        // Las siguientes filas deben contener los meses en orden descendente:
        // 2026-03 (1 cuenta: usuario_clandestino)
        // 2026-02 (1 cuenta: operador_central)
        // 2026-01 (1 cuenta: admin)
        // 2025-11 (1 cuenta: ex_empleado)
        var rowData1 = monthlyHeaderRow + 2;
        var periods = new List<string>();
        for (int r = rowData1; r < rowData1 + 10; r++)
        {
            var period = wsSummary.Cell(r, 1).GetString();
            if (string.IsNullOrWhiteSpace(period) || period.StartsWith("3.")) break;
            periods.Add(period);
        }

        periods.Should().Contain("2026-03");
        periods.Should().Contain("2026-02");
        periods.Should().Contain("2026-01");
        periods.Should().Contain("2025-11");
    }

    [Fact]
    public async Task ExportToFileAsync_WritesExcelFileCorrectly()
    {
        // Arrange
        var users = CreateSampleUsers();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_nvr_export_{Guid.NewGuid():N}.xlsx");

        try
        {
            // Act
            await _exportService.ExportToFileAsync(
                tempFile,
                users,
                storeFilterName: "Prueba Sucursal",
                roleFilter: "Operator",
                statusFilter: "Sospechosos",
                dateFilterDescription: "Últimos 30 días",
                generatedBy: "Automated Test");

            // Assert
            File.Exists(tempFile).Should().BeTrue();
            var fi = new FileInfo(tempFile);
            fi.Length.Should().BeGreaterThan(2000);

            using var workbook = new XLWorkbook(tempFile);
            workbook.Worksheets.Count.Should().Be(2);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task NvrUsersViewModel_LiveInventory_AlwaysShowsCurrentActiveAccounts()
    {
        // Arrange
        var users = CreateSampleUsers();
        var userSvcMock = new Mock<INvrUserManagementService>();
        userSvcMock.Setup(s => s.GetAllUsersAsync(null, true, It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(users);
        userSvcMock.Setup(s => s.GetSecurityAlertsAsync(true, It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new List<SecurityAlertEntity>());

        var storeSvcMock = new Mock<IStoreService>();
        storeSvcMock.Setup(s => s.GetAllStoresAsync())
            .ReturnsAsync(new List<StoreEntity>());

        var dialogMock = new Mock<IDialogService>();
        var spMock = new Mock<IServiceProvider>();

        var vm = new NvrUsersViewModel(
            userSvcMock.Object,
            _exportService,
            storeSvcMock.Object,
            dialogMock.Object,
            spMock.Object,
            NullLogger<NvrUsersViewModel>.Instance);

        // Act
        await vm.LoadInitialDataAsync();

        // Assert: La tabla en vivo muestra siempre las cuentas activas (3), no se ocultan por fecha.
        vm.FilteredUsers.Count.Should().Be(3);
        vm.TotalAccounts.Should().Be(3);
        vm.FilteredUsers.Should().Contain(u => u.UserName == "admin");
        vm.FilteredUsers.Should().Contain(u => u.UserName == "operador_central");
        vm.FilteredUsers.Should().Contain(u => u.UserName == "usuario_clandestino");

        // Al pulsar Exportar Histórico, dispara el evento correspondiente
        bool historyRequested = false;
        vm.RequestOpenExportHistory += () => historyRequested = true;
        vm.OpenExportHistoryCommand.Execute(null);
        historyRequested.Should().BeTrue();
    }

    [Fact]
    public async Task ExportNvrUsersHistoryViewModel_DatePresets_And_HistoricalFiltering_WorksCorrectly()
    {
        // Arrange
        var users = CreateSampleUsers();
        var userSvcMock = new Mock<INvrUserManagementService>();
        userSvcMock.Setup(s => s.GetAllUsersAsync(It.IsAny<string?>(), true, It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(users);

        var storeSvcMock = new Mock<IStoreService>();
        storeSvcMock.Setup(s => s.GetAllStoresAsync())
            .ReturnsAsync(new List<StoreEntity>
            {
                new() { Id = "STORE-01", Name = "Sucursal Central" },
                new() { Id = "STORE-02", Name = "Sucursal Norte" }
            });

        var dialogMock = new Mock<IDialogService>();

        var vm = new ExportNvrUsersHistoryViewModel(
            userSvcMock.Object,
            storeSvcMock.Object,
            _exportService,
            dialogMock.Object,
            NullLogger<ExportNvrUsersHistoryViewModel>.Instance);

        await vm.LoadStoresAsync();

        // Assert: Sucursales cargadas con opción 'Todas las sucursales'
        vm.Stores.Count.Should().Be(3);
        vm.SelectedStore?.Name.Should().Be("Todas las sucursales");

        // Assert: Filtros de estado disponibles y contiene 'Solo Usuarios Temporales'
        vm.StatusFilters.Should().Contain("Solo Usuarios Temporales (No homologados)");
        vm.StatusFilters.Should().Contain("Solo Autorizados (Lista blanca)");

        // Test preset: Mes actual
        vm.SelectedDatePreset = "Mes actual";
        vm.StartDate.Should().NotBeNull();
        vm.EndDate.Should().NotBeNull();
        vm.StartDate!.Value.Day.Should().Be(1);

        // Test preset: Todo el histórico
        vm.SelectedDatePreset = "Todo el histórico";
        vm.StartDate.Should().BeNull();
        vm.EndDate.Should().BeNull();

        // Test opción de incluir cuentas retiradas activa por defecto
        vm.IncludeRetiredAccounts.Should().BeTrue();

        // Test inicialización con preselección de 'Solo Usuarios Temporales' o 'Solo Sospechosos'
        var vmSuspicious = new ExportNvrUsersHistoryViewModel(
            userSvcMock.Object,
            storeSvcMock.Object,
            _exportService,
            dialogMock.Object,
            NullLogger<ExportNvrUsersHistoryViewModel>.Instance,
            preselectedStoreId: "STORE-01",
            preselectedStatus: "Solo Usuarios Temporales");

        vmSuspicious.SelectedStatus.Should().Be("Solo Usuarios Temporales (No homologados)");
    }
}
