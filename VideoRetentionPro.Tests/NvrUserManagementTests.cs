using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using VideoRetentionPro.Application.Security;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Persistence;
using Xunit;

namespace VideoRetentionPro.Tests;

public class NvrUserManagementTests : IDisposable
{
    private readonly ServiceProvider _serviceProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Mock<IHikvisionApiService> _apiServiceMock;
    private readonly Mock<ILogger<NvrUserManagementService>> _loggerMock;
    private readonly Mock<ILogger<HikvisionXmlParser>> _parserLoggerMock;
    private readonly HikvisionXmlParser _xmlParser;

    public NvrUserManagementTests()
    {
        var services = new ServiceCollection();
        string dbName = "TestDb_NvrUsers_" + Guid.NewGuid();
        services.AddDbContext<RetentionContext>(options =>
            options.UseInMemoryDatabase(dbName));

        _serviceProvider = services.BuildServiceProvider();
        _scopeFactory = _serviceProvider.GetRequiredService<IServiceScopeFactory>();

        _apiServiceMock = new Mock<IHikvisionApiService>();
        _loggerMock = new Mock<ILogger<NvrUserManagementService>>();
        _parserLoggerMock = new Mock<ILogger<HikvisionXmlParser>>();
        _xmlParser = new HikvisionXmlParser(_parserLoggerMock.Object);
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
    }

    private async Task SeedStoreAsync(string storeId, string name, string ip = "192.168.1.100", string adminUser = "admin")
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var store = new StoreEntity
        {
            Id = storeId,
            Name = name,
            Ip = ip,
            Port = 80,
            Username = adminUser,
            Password = "EncryptedPassword123",
            Protocol = "http",
            Enabled = true,
            CreatedAt = DateTime.UtcNow
        };

        context.Stores.Add(store);
        await context.SaveChangesAsync();
    }

    [Fact]
    public void BuildCreateUserXml_WithChannelPermissions_GeneratesExpectedXml()
    {
        // Arrange
        var request = new CreateNvrUserRequest
        {
            UserName = "operador_sur",
            Password = "Password123!",
            UserLevel = "Operator",
            Priority = "high",
            ChannelPermissions = new List<ChannelPermissionDto>
            {
                new ChannelPermissionDto { ChannelNumber = 1, ChannelName = "Acceso Principal", AllowLive = true, AllowPlayback = false },
                new ChannelPermissionDto { ChannelNumber = 2, ChannelName = "Caja Registradora", AllowLive = false, AllowPlayback = true }
            }
        };

        // Act
        string xml = _xmlParser.BuildCreateUserXml(request, 5);

        // Assert
        xml.Should().Contain("<id>5</id>");
        xml.Should().Contain("<userName>operador_sur</userName>");
        xml.Should().Contain("<password>Password123!</password>");
        xml.Should().Contain("<userType>remote</userType>");
        xml.Should().Contain("<userLevel>Operator</userLevel>");
        xml.Should().Contain("<priority>high</priority>");
        xml.Should().Contain("<channelPermissionList>");
        xml.Should().Contain("<id>1</id>");
        xml.Should().Contain("<preview>true</preview>");
        xml.Should().Contain("<playback>false</playback>");
        xml.Should().Contain("<id>2</id>");
        xml.Should().Contain("<preview>false</preview>");
        xml.Should().Contain("<playback>true</playback>");
    }

    [Fact]
    public void BuildLogSearchXml_GeneratesValidTimeRangeAndMetaId()
    {
        // Arrange
        var from = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 9, 7, 23, 59, 59, DateTimeKind.Utc);

        // Act
        string xml = _xmlParser.BuildLogSearchXml(from, to, "log.hikvision.com/Security", 100);

        // Assert
        xml.Should().Contain("<CMSearchDescription");
        xml.Should().Contain("<startTime>2026-09-01T00:00:00Z</startTime>");
        xml.Should().Contain("<endTime>2026-09-07T23:59:59Z</endTime>");
        xml.Should().Contain("<metaId>log.hikvision.com/Security</metaId>");
        xml.Should().Contain("<maxResults>100</maxResults>");
    }

    [Fact]
    public void ParseSecurityLogs_ParsesMatchesAccurately()
    {
        // Arrange
        string sampleXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
        <CMSearchResult>
            <numOfMatches>1</numOfMatches>
            <matchList>
                <searchMatchItem>
                    <logDescriptor>
                        <time>2026-09-05T14:30:22Z</time>
                        <majorType>1</majorType>
                        <minorType>1</minorType>
                        <logType>User Management</logType>
                        <employeeNoString>admin</employeeNoString>
                        <ipAddress>192.168.1.50</ipAddress>
                        <paraType>Add User</paraType>
                    </logDescriptor>
                </searchMatchItem>
            </matchList>
        </CMSearchResult>";

        // Act
        var events = _xmlParser.ParseSecurityLogs(sampleXml);

        // Assert
        events.Should().HaveCount(1);
        var ev = events[0];
        ev.UserName.Should().Be("admin");
        ev.RemoteIp.Should().Be("192.168.1.50");
        ev.Timestamp.Year.Should().Be(2026);
        ev.Timestamp.Day.Should().Be(5);
        ev.Details.Should().Be("Add User");
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("ADMIN")]
    [InlineData("Admin")]
    public async Task DeleteUserAsync_WhenDeletingAdmin_RejectsWithSecurityError(string adminUser)
    {
        // Arrange
        await SeedStoreAsync("STORE-1", "Tienda Central");
        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var (success, message) = await service.DeleteUserAsync("STORE-1", adminUser);

        // Assert
        success.Should().BeFalse();
        message.Should().Contain("protegida");
        _apiServiceMock.Verify(a => a.DeleteUserByNameAsync(It.IsAny<HttpClient>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BulkDeleteUsersAsync_AdminIsSkipped_AndValidUserIsDeleted()
    {
        // Arrange
        await SeedStoreAsync("STORE-1", "Tienda Central");

        // Seed user in DB
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                StoreId = "STORE-1",
                UserName = "temp_user",
                UserLevel = "Operator",
                IsAuthorized = true,
                IsRetired = false
            });
            await ctx.SaveChangesAsync();
        }

        _apiServiceMock.Setup(a => a.CreateAuthenticatedClient(It.IsAny<NvrConfig>()))
            .Returns(new HttpClient());
        _apiServiceMock.Setup(a => a.DeleteUserByNameAsync(It.IsAny<HttpClient>(), "temp_user", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, "Usuario eliminado"));

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        var request = new BulkDeleteUsersRequest
        {
            Targets = new List<(string StoreId, string UserName)>
            {
                ("STORE-1", "admin"),
                ("STORE-1", "temp_user")
            }
        };

        // Act
        var result = await service.BulkDeleteUsersAsync(request);

        // Assert
        result.TotalTargeted.Should().Be(2);
        result.SkippedCount.Should().Be(1);
        result.SucceededCount.Should().Be(1);
        result.FailedCount.Should().Be(0);

        // Check DB was updated to IsRetired
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var userInDb = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == "STORE-1" && u.UserName == "temp_user");
            userInDb.Should().NotBeNull();
            userInDb!.IsRetired.Should().BeTrue();
        }
    }

    [Fact]
    public async Task SyncAndAuditStoreUsersAsync_WhenShadowUserDiscovered_GeneratesCriticalSecurityAlert()
    {
        // Arrange
        await SeedStoreAsync("STORE-AUDIT", "Tienda Auditoria", "10.0.0.5", "admin");

        _apiServiceMock.Setup(a => a.CreateAuthenticatedClient(It.IsAny<NvrConfig>()))
            .Returns(new HttpClient());

        var nvrUsersFromDevice = new List<NvrUser>
        {
            new NvrUser { Id = "1", UserName = "admin", UserLevel = "Administrator", Priority = "high" },
            new NvrUser { Id = "2", UserName = "clandestine_guard", UserLevel = "Operator", Priority = "normal" }
        };

        var nvrLogsFromDevice = new List<SecurityLogEventDto>
        {
            new SecurityLogEventDto
            {
                Timestamp = DateTime.UtcNow.AddHours(-12),
                UserName = "admin",
                RemoteIp = "192.168.100.88",
                Details = "Add user clandestine_guard"
            }
        };

        _apiServiceMock.Setup(a => a.GetUsersAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(nvrUsersFromDevice);
        _apiServiceMock.Setup(a => a.GetSecurityLogsAsync(It.IsAny<HttpClient>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(nvrLogsFromDevice);

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var generatedAlerts = await service.SyncAndAuditStoreUsersAsync("STORE-AUDIT");

        // Assert
        generatedAlerts.Should().HaveCount(1);
        var alert = generatedAlerts[0];
        alert.AlertType.Should().Be("UNAUTHORIZED_USER");
        alert.Severity.Should().Be("CRITICAL");
        alert.StoreId.Should().Be("STORE-AUDIT");
        alert.Title.Should().Contain("clandestine_guard");
        alert.Description.Should().Contain("192.168.100.88");

        // Verify database state
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var adminAcc = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == "STORE-AUDIT" && u.UserName == "admin");
            adminAcc.Should().NotBeNull();
            adminAcc!.IsAuthorized.Should().BeTrue();

            var shadowAcc = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == "STORE-AUDIT" && u.UserName == "clandestine_guard");
            shadowAcc.Should().NotBeNull();
            shadowAcc!.IsAuthorized.Should().BeFalse();
            shadowAcc.CreatedFromIp.Should().Be("192.168.100.88");
            shadowAcc.CreatedByDeviceUser.Should().Be("admin");

            var persistedAlerts = await ctx.SecurityAlerts.Where(a => a.StoreId == "STORE-AUDIT").ToListAsync();
            persistedAlerts.Should().HaveCount(1);
            persistedAlerts[0].IsResolved.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ResolveAlertAsync_MarksAlertResolvedWithAuditorNotes()
    {
        // Arrange
        await SeedStoreAsync("STORE-RES", "Tienda Resolucion");
        int alertId;

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var alert = new SecurityAlertEntity
            {
                StoreId = "STORE-RES",
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = "Alerta no autorizada",
                Description = "Detalle preliminar",
                DetectedAt = DateTime.UtcNow,
                IsResolved = false
            };
            ctx.SecurityAlerts.Add(alert);
            await ctx.SaveChangesAsync();
            alertId = alert.Id;
        }

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        bool success = await service.ResolveAlertAsync(alertId, "sec_officer", "Investigado y confirmado con TI.");

        // Assert
        success.Should().BeTrue();

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var resolvedAlert = await ctx.SecurityAlerts.FindAsync(alertId);
            resolvedAlert.Should().NotBeNull();
            resolvedAlert!.IsResolved.Should().BeTrue();
            resolvedAlert.ResolvedBy.Should().Be("sec_officer");
            resolvedAlert.ResolutionNotes.Should().Be("Investigado y confirmado con TI.");
            resolvedAlert.ResolvedAt.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task GetAllUsersAsync_ByDefault_ExcludesRetiredUsers()
    {
        // Arrange
        await SeedStoreAsync("STORE-FILTER", "Tienda Filtro");
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            ctx.NvrUsers.AddRange(
                new NvrUserAccountEntity { StoreId = "STORE-FILTER", UserName = "activo1", IsRetired = false },
                new NvrUserAccountEntity { StoreId = "STORE-FILTER", UserName = "retirado1", IsRetired = true }
            );
            await ctx.SaveChangesAsync();
        }

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var activeUsers = await service.GetAllUsersAsync();
        var allUsers = await service.GetAllUsersAsync(includeRetired: true);

        // Assert
        activeUsers.Should().HaveCount(1);
        activeUsers[0].UserName.Should().Be("activo1");

        allUsers.Should().HaveCount(2);
        allUsers.Select(u => u.UserName).Should().Contain(new[] { "activo1", "retirado1" });
    }

    [Fact]
    public async Task DeleteUserAsync_RetiresAccountAndResolvesRelatedAlerts()
    {
        // Arrange
        await SeedStoreAsync("STORE-DEL", "Tienda Borrado");
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                StoreId = "STORE-DEL",
                UserName = "temp_user",
                IsRetired = false,
                IsAuthorized = false
            });
            ctx.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = "STORE-DEL",
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = "Usuario sospechoso: temp_user",
                Description = "Detectado sin autorizar",
                IsResolved = false
            });
            await ctx.SaveChangesAsync();
        }

        _apiServiceMock.Setup(a => a.DeleteUserByNameAsync(It.IsAny<HttpClient>(), "temp_user", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, "Usuario eliminado del NVR"));

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var (success, msg) = await service.DeleteUserAsync("STORE-DEL", "temp_user");

        // Assert
        success.Should().BeTrue();

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var account = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == "STORE-DEL" && u.UserName == "temp_user");
            account.Should().NotBeNull();
            account!.IsRetired.Should().BeTrue();

            var alert = await ctx.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == "STORE-DEL" && a.Title.Contains("temp_user"));
            alert.Should().NotBeNull();
            alert!.IsResolved.Should().BeTrue();
            alert.ResolvedBy.Should().Be("Consola Central");
        }
    }

    [Theory]
    [InlineData("Administrator", "*", "Todas (*)")]
    [InlineData("Operator", "*", "Todas (*)")]
    [InlineData("Operator", "1", "CH 01")]
    [InlineData("Operator", "1,2", "CH 01, CH 02")]
    [InlineData("Operator", "1,2,5", "CH 01, CH 02, CH 05")]
    [InlineData("Operator", "1,2,3,4,5,6", "6 canales (6 cams)")]
    [InlineData("User", "", "Sin cámaras")]
    [InlineData("User", "0", "Sin cámaras")]
    public void NvrUserAccountItemViewModel_FormattedChannelsDisplay_ReturnsExpectedFormat(string role, string channels, string expected)
    {
        // Arrange
        var entity = new NvrUserAccountEntity
        {
            UserName = "testuser",
            UserLevel = role,
            AllowedChannels = channels
        };
        var vm = new Presentation.ViewModels.NvrUserAccountItemViewModel(entity);

        // Act & Assert
        vm.FormattedChannelsDisplay.Should().Be(expected);
    }

    [Fact]
    public void ParseUsers_WithRemotePermissionList_ExtractsPermissionsAndChannels()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<UserList version=""2.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
    <User>
        <id>2</id>
        <userName>guardia_sucursal</userName>
        <userLevel>Operator</userLevel>
        <priority>normal</priority>
        <remotePermissionList>
            <playback>true</playback>
            <preview>true</preview>
            <logSearch>false</logSearch>
            <channelPermissionList>
                <channelPermission>
                    <id>1</id>
                    <preview>true</preview>
                    <playback>true</playback>
                </channelPermission>
                <channelPermission>
                    <id>3</id>
                    <preview>true</preview>
                    <playback>false</playback>
                </channelPermission>
            </channelPermissionList>
        </remotePermissionList>
    </User>
</UserList>";

        // Act
        var users = _xmlParser.ParseUsers(xml);

        // Assert
        users.Should().HaveCount(1);
        var user = users[0];
        user.UserName.Should().Be("guardia_sucursal");
        user.UserLevel.Should().Be("Operator");
        user.AllowPlayback.Should().BeTrue();
        user.AllowLive.Should().BeTrue();
        user.AllowLogSearch.Should().BeFalse();
        user.AllowedChannels.Should().Be("1,3");
    }

    [Fact]
    public void ParseSingleUser_ExtractsUserDetailCorrectly()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<User version=""2.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
    <id>5</id>
    <userName>operador_camaras</userName>
    <userLevel>Operator</userLevel>
    <priority>high</priority>
    <remotePermissionList>
        <playback>false</playback>
        <preview>true</preview>
        <logSearch>true</logSearch>
        <channelPermissionList>
            <channelPermission>
                <id>2</id>
                <preview>true</preview>
                <playback>false</playback>
            </channelPermission>
        </channelPermissionList>
    </remotePermissionList>
</User>";

        // Act
        var user = _xmlParser.ParseSingleUser(xml);

        // Assert
        user.Should().NotBeNull();
        user!.UserName.Should().Be("operador_camaras");
        user.Priority.Should().Be("high");
        user.AllowPlayback.Should().BeFalse();
        user.AllowLive.Should().BeTrue();
        user.AllowLogSearch.Should().BeTrue();
        user.AllowedChannels.Should().Be("2");
    }

    [Fact]
    public async Task NvrUserDetailViewModel_LoadConnectionLogs_WorksWhenStoreDisabled_AndIncludesActiveSessions()
    {
        string storeId = "STORE_DISABLED_TEST_" + Guid.NewGuid();
        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            ctx.Stores.Add(new StoreEntity
            {
                Id = storeId,
                Name = "Sucursal Inactiva",
                Ip = "192.168.1.12",
                Port = 80,
                Username = "admin",
                Password = "EncryptedPassword",
                Protocol = "http",
                Enabled = false
            });
            await ctx.SaveChangesAsync();
        }

        var accountEntity = new NvrUserAccountEntity
        {
            StoreId = storeId,
            UserName = "admin",
            UserLevel = "Administrator",
            AllowedChannels = "*"
        };
        var itemVm = new Presentation.ViewModels.NvrUserAccountItemViewModel(accountEntity);

        _apiServiceMock.Setup(s => s.CreateAuthenticatedClient(It.IsAny<NvrConfig>()))
            .Returns(new HttpClient());

        _apiServiceMock.Setup(s => s.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession { Id = "1", UserName = "admin", IpAddress = "192.168.1.20", LoginTime = DateTime.UtcNow }
            });

        _apiServiceMock.Setup(s => s.GetSecurityLogsAsync(It.IsAny<HttpClient>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SecurityLogEventDto>
            {
                new SecurityLogEventDto { MajorType = "Operation", MinorType = "remoteLogin", UserName = "admin", RemoteIp = "192.168.1.21", Timestamp = DateTime.UtcNow.AddHours(-2), Details = "Inicio de Sesión Remoto" }
            });

        var userServiceMock = new Mock<INvrUserManagementService>();
        var dialogServiceMock = new Mock<Presentation.Services.IDialogService>();
        var vmLoggerMock = new Mock<ILogger<Presentation.ViewModels.NvrUserDetailViewModel>>();

        var vm = new Presentation.ViewModels.NvrUserDetailViewModel(
            itemVm, _scopeFactory, userServiceMock.Object, _apiServiceMock.Object, dialogServiceMock.Object, vmLoggerMock.Object);

        // Act
        await vm.LoadConnectionLogsAsync();

        // Assert
        vm.HasConnectionLogs.Should().BeTrue();
        vm.ConnectionLogs.Should().HaveCount(2); // 1 active session + 1 log event
        vm.ConnectionLogs[0].EventType.Should().Contain("Conectado Ahora");
        vm.ConnectionLogs[0].IpAddress.Should().Be("192.168.1.20");
        vm.ConnectionLogs[1].EventType.Should().Be("Inicio de Sesión Remoto");
        vm.ConnectionLogs[1].IpAddress.Should().Be("192.168.1.21");
        vm.TotalConnectionsCount.Should().Be(2);
        vm.LastConnectionText.Should().Contain("En línea ahora");
    }

    [Fact]
    public async Task NvrUserListViewModel_RefreshDataAsync_PopulatesLoginLogs()
    {
        // Arrange
        var store = new StoreEntity
        {
            Id = "STORE_LIST_TEST",
            Name = "Tienda Prueba",
            Ip = "192.168.1.12",
            Port = 80,
            Username = "admin",
            Password = "password",
            Protocol = "http",
            Enabled = true
        };

        _apiServiceMock.Setup(s => s.CreateAuthenticatedClient(It.IsAny<NvrConfig>()))
            .Returns(new HttpClient());
        _apiServiceMock.Setup(s => s.GetUsersAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrUser> { new NvrUser { Id = "1", UserName = "admin", UserLevel = "Administrator" } });
        _apiServiceMock.Setup(s => s.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession> { new NvrSession { Id = "1", UserName = "admin", IpAddress = "10.0.0.1" } });
        _apiServiceMock.Setup(s => s.GetStorageStatusAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HddInfo>());
        _apiServiceMock.Setup(s => s.GetSecurityLogsAsync(It.IsAny<HttpClient>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SecurityLogEventDto>
            {
                new SecurityLogEventDto { MajorType = "Operation", MinorType = "remoteLogin", UserName = "admin", RemoteIp = "192.168.1.20", Timestamp = DateTime.UtcNow }
            });

        var dialogServiceMock = new Mock<Presentation.Services.IDialogService>();
        var loggerMock = new Mock<ILogger<Presentation.ViewModels.NvrUserListViewModel>>();

        var vm = new Presentation.ViewModels.NvrUserListViewModel(
            store, _apiServiceMock.Object, dialogServiceMock.Object, loggerMock.Object);

        // Act
        await vm.RefreshDataAsync();

        // Assert
        vm.Users.Should().HaveCount(1);
        vm.Sessions.Should().HaveCount(1);
        vm.LoginLogs.Should().HaveCount(1);
        vm.LoginLogs[0].UserName.Should().Be("admin");
        vm.LoginLogs[0].RemoteIp.Should().Be("192.168.1.20");
    }

    [Fact]
    public async Task NvrUserListViewModel_RefreshDataAsync_ResilientWhenLogsEndpointFails()
    {
        // Arrange
        var store = new StoreEntity
        {
            Id = "STORE_RESILIENT",
            Name = "Tienda Resiliente",
            Ip = "192.168.1.15",
            Port = 80,
            Username = "admin",
            Password = "password",
            Protocol = "http",
            Enabled = true
        };

        _apiServiceMock.Setup(s => s.CreateAuthenticatedClient(It.IsAny<NvrConfig>()))
            .Returns(new HttpClient());
        _apiServiceMock.Setup(s => s.GetUsersAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrUser> { new NvrUser { Id = "1", UserName = "admin", UserLevel = "Administrator" } });
        _apiServiceMock.Setup(s => s.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession> { new NvrSession { Id = "1", UserName = "admin", IpAddress = "10.0.0.1" } });
        _apiServiceMock.Setup(s => s.GetStorageStatusAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HddInfo> { new HddInfo { Id = "1", Status = "OK", CapacityMb = 1000000 } });

        // Simular que el endpoint de logs de seguridad arroja excepción (e.g. firmware no soportado)
        _apiServiceMock.Setup(s => s.GetSecurityLogsAsync(It.IsAny<HttpClient>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("403 Forbidden - Security logs not supported"));

        var dialogServiceMock = new Mock<Presentation.Services.IDialogService>();
        var loggerMock = new Mock<ILogger<Presentation.ViewModels.NvrUserListViewModel>>();

        var vm = new Presentation.ViewModels.NvrUserListViewModel(
            store, _apiServiceMock.Object, dialogServiceMock.Object, loggerMock.Object);

        // Act
        await vm.RefreshDataAsync();

        // Assert: Usuarios, Sesiones y Discos se cargaron exitosamente a pesar del fallo de logs
        vm.Users.Should().HaveCount(1);
        vm.Sessions.Should().HaveCount(1);
        vm.Disks.Should().HaveCount(1);
        vm.LoginLogs.Should().BeEmpty();
        vm.StatusText.Should().Contain("parcialmente");
        vm.StatusText.Should().Contain("logs");
    }

    [Theory]
    [InlineData(true, true, true, "Acceso Total", "#FFDCFCE7", "#FF15803D")]
    [InlineData(true, true, false, "Solo En Vivo", "#FFFEF3C7", "#FF92400E")]
    [InlineData(true, false, true, "Solo Playback", "#FFFEF3C7", "#FF92400E")]
    [InlineData(false, true, true, "Sin Acceso", "#FFFEE2E2", "#FFB91C1C")]
    [InlineData(true, false, false, "Denegado", "#FFFEE2E2", "#FFB91C1C")]
    public void UserCameraAccessItemViewModel_ThreeStateBadge_ColorsAndText(
        bool hasAccess, bool canLive, bool canPlayback,
        string expectedText, string expectedBgHex, string expectedFgHex)
    {
        // Arrange & Act
        var vm = new Presentation.ViewModels.UserCameraAccessItemViewModel
        {
            ChannelNumber = 1,
            ChannelName = "Cámara Entrada",
            HasAccess = hasAccess,
            CanLive = canLive,
            CanPlayback = canPlayback
        };

        // Assert
        vm.AccessStatusText.Should().Be(expectedText);
        ((System.Windows.Media.SolidColorBrush)vm.AccessBadgeBackground).Color.ToString().Should().Be(expectedBgHex);
        ((System.Windows.Media.SolidColorBrush)vm.AccessBadgeForeground).Color.ToString().Should().Be(expectedFgHex);
    }

    [Fact]
    public async Task AuthorizeUserAsync_MarksAccountAuthorizedAndResolvesOpenAlerts()
    {
        // Arrange
        string storeId = "STORE-AUTH";
        await SeedStoreAsync(storeId, "Tienda Autorizar");
        string userName = "usuario_sospechoso";

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            // Cuenta marcada como no autorizada
            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeId,
                UserName = userName,
                UserLevel = "Operator",
                IsAuthorized = false,
                IsRetired = false
            });

            // Alerta abierta de cuenta clandestina
            ctx.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = storeId,
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = $"Sesión de cuenta clandestina detectada: {userName}",
                Description = "Conexión detectada",
                DetectedAt = DateTime.UtcNow,
                IsResolved = false
            });

            await ctx.SaveChangesAsync();
        }

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var (success, msg) = await service.AuthorizeUserAsync(storeId, userName, "auditor_jefe", "Validado y autorizado formalmente.");

        // Assert
        success.Should().BeTrue();

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var user = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == userName);
            user.Should().NotBeNull();
            user!.IsAuthorized.Should().BeTrue("La cuenta debe quedar con IsAuthorized = true");
            user.Notes.Should().Contain("Validado y autorizado formalmente.");

            var alert = await ctx.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains(userName));
            alert.Should().NotBeNull();
            alert!.IsResolved.Should().BeTrue("La alerta debe quedar resuelta automáticamente");
            alert.ResolvedBy.Should().Be("auditor_jefe");
            alert.ResolutionNotes.Should().Contain("validada y autorizada formalmente");
        }
    }

    [Fact]
    public async Task DeleteUserAsync_AutomaticallyResolvesOpenAlerts()
    {
        // Arrange
        string storeId = "STORE-DEL-ALERT";
        await SeedStoreAsync(storeId, "Tienda Borrado Alerta");
        string userName = "usuario_a_eliminar";

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeId,
                UserName = userName,
                UserLevel = "Operator",
                IsAuthorized = false,
                IsRetired = false
            });

            ctx.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = storeId,
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = $"Cuenta no autorizada '{userName}' detectada",
                Description = "Detectado en grabador",
                DetectedAt = DateTime.UtcNow,
                IsResolved = false
            });

            await ctx.SaveChangesAsync();
        }

        _apiServiceMock
            .Setup(a => a.DeleteUserByNameAsync(It.IsAny<HttpClient>(), userName, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, "Eliminado exitosamente del NVR"));

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var (success, msg) = await service.DeleteUserAsync(storeId, userName);

        // Assert
        success.Should().BeTrue();

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var user = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == userName);
            user.Should().NotBeNull();
            user!.IsRetired.Should().BeTrue();

            var alert = await ctx.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains(userName));
            alert.Should().NotBeNull();
            alert!.IsResolved.Should().BeTrue("Al borrar la cuenta, su alerta debe quedar resuelta");
            alert.ResolutionNotes.Should().Contain("eliminada del grabador");
        }
    }

    [Fact]
    public async Task BulkAuthorizeUsersAsync_AuthorizesMultipleUsersAndResolvesTheirAlerts()
    {
        // Arrange
        string storeId = "STORE-BULK-AUTH";
        await SeedStoreAsync(storeId, "Tienda Autorización Masiva");
        string user1 = "operador_uno";
        string user2 = "operador_dos";

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeId,
                UserName = user1,
                UserLevel = "Operator",
                IsAuthorized = false,
                IsRetired = false
            });

            ctx.NvrUsers.Add(new NvrUserAccountEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeId,
                UserName = user2,
                UserLevel = "Operator",
                IsAuthorized = false,
                IsRetired = false
            });

            ctx.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = storeId,
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = $"Sesión clandestina: {user1}",
                Description = "Detectado en grabador",
                DetectedAt = DateTime.UtcNow,
                IsResolved = false
            });

            ctx.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = storeId,
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = $"Sesión clandestina: {user2}",
                Description = "Detectado en grabador",
                DetectedAt = DateTime.UtcNow,
                IsResolved = false
            });

            await ctx.SaveChangesAsync();
        }

        var service = new NvrUserManagementService(_scopeFactory, _apiServiceMock.Object, _loggerMock.Object);

        // Act
        var targets = new List<(string storeId, string userName)>
        {
            (storeId, user1),
            (storeId, user2)
        };
        var result = await service.BulkAuthorizeUsersAsync(targets, "auditor_masivo", "Autorizados en bloque.");

        // Assert
        result.TotalTargeted.Should().Be(2);
        result.SucceededCount.Should().Be(2);
        result.FailedCount.Should().Be(0);

        using (var scope = _scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var dbUser1 = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == user1);
            dbUser1.Should().NotBeNull();
            dbUser1!.IsAuthorized.Should().BeTrue();
            dbUser1.Notes.Should().Contain("Autorizados en bloque.");

            var dbUser2 = await ctx.NvrUsers.FirstOrDefaultAsync(u => u.StoreId == storeId && u.UserName == user2);
            dbUser2.Should().NotBeNull();
            dbUser2!.IsAuthorized.Should().BeTrue();
            dbUser2.Notes.Should().Contain("Autorizados en bloque.");

            var alert1 = await ctx.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains(user1));
            alert1.Should().NotBeNull();
            alert1!.IsResolved.Should().BeTrue();
            alert1.ResolvedBy.Should().Be("auditor_masivo");

            var alert2 = await ctx.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains(user2));
            alert2.Should().NotBeNull();
            alert2!.IsResolved.Should().BeTrue();
            alert2.ResolvedBy.Should().Be("auditor_masivo");
        }
    }

    [Fact]
    public void BuildStandardUserXml_GeneratesCleanVer20UserSchemaWithLoginPassword()
    {
        var request = new CreateNvrUserRequest
        {
            UserName = "operador_caja",
            Password = "HikUser2026!",
            UserLevel = "Operator"
        };

        string xml = _xmlParser.BuildStandardUserXml(request, 3, "AdminPass#1");

        xml.Should().Contain("<User version=\"1.0\"");
        xml.Should().Contain("<id>3</id>");
        xml.Should().Contain("<userName>operador_caja</userName>");
        xml.Should().Contain("<password>HikUser2026!</password>");
        xml.Should().Contain("<userLevel>Operator</userLevel>");
        xml.Should().Contain("<loginPassword>AdminPass#1</loginPassword>");
        xml.Should().NotContain("remotePermissionList", "El esquema real de /ISAPI/Security/users no admite permisos incrustados");
    }

    [Fact]
    public void BuildUserPermissionPayloads_ModifiesNativeTemplateAndRestrictsSelectedCameras()
    {
        string nativeTemplate = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<UserPermissionList version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
  <UserPermission version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
    <id>3</id>
    <userID>3</userID>
    <userType>operator</userType>
    <remotePermission version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
      <playBack>false</playBack>
      <preview>false</preview>
      <record>false</record>
      <videoChannelPermissionList>
        <videoChannelPermission><id>1</id><preview>false</preview><playBack>false</playBack><record>false</record></videoChannelPermission>
        <videoChannelPermission><id>2</id><preview>true</preview><playBack>true</playBack><record>true</record></videoChannelPermission>
      </videoChannelPermissionList>
      <logOrStateCheck>false</logOrStateCheck>
    </remotePermission>
  </UserPermission>
</UserPermissionList>";

        var request = new CreateNvrUserRequest
        {
            UserName = "operador_cam1",
            Password = "HikUser2026!",
            UserLevel = "Operator",
            AllowLive = true,
            AllowPlayback = true,
            AllowLogSearch = true,
            ChannelPermissions = new List<ChannelPermissionDto>
            {
                new ChannelPermissionDto { ChannelNumber = 1, AllowLive = true, AllowPlayback = true },
                new ChannelPermissionDto { ChannelNumber = 2, AllowLive = false, AllowPlayback = false }
            }
        };

        var (_, singleEntryListXml, _) = _xmlParser.BuildUserPermissionPayloads(nativeTemplate, 3, request);
        var parsedMap = _xmlParser.ParseUserPermissions(singleEntryListXml);

        parsedMap.Should().ContainKey("3");
        parsedMap["3"].AllowLive.Should().BeTrue();
        parsedMap["3"].AllowPlayback.Should().BeTrue();
        parsedMap["3"].AllowLogSearch.Should().BeTrue();
        parsedMap["3"].AllowedChannels.Should().Be("1", "Solo el canal 1 quedó habilitado y el canal 2 fue deshabilitado");
    }

    [Fact]
    public void IsIsapiResponseSuccess_RejectsHttp200WithBadXmlContent_AndAcceptsStatusCode1()
    {
        using var okHttp = new HttpResponseMessage(System.Net.HttpStatusCode.OK);

        string badXmlError = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<ResponseStatus version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
  <statusCode>6</statusCode>
  <statusString>Invalid XML Content</statusString>
  <subStatusCode>badXmlContent</subStatusCode>
</ResponseStatus>";

        string okResponse = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<ResponseStatus version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
  <statusCode>1</statusCode>
  <statusString>OK</statusString>
  <subStatusCode>ok</subStatusCode>
</ResponseStatus>";

        HikvisionXmlParser.IsIsapiResponseSuccess(okHttp, badXmlError).Should().BeFalse();
        HikvisionXmlParser.IsIsapiResponseSuccess(okHttp, okResponse).Should().BeTrue();
    }

    [Fact]
    public async Task HikvisionApiService_CreateUserAsync_CreatesUserAndAppliesPermissions_WithReadAfterWriteVerification()
    {
        var appSettings = new AppSettings { MaxRetries = 1, TimeoutSeconds = 5 };
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            _xmlParser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        bool userCreatedOnNvr = false;
        bool permissionsUpdatedOnNvr = false;

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            var path = req.RequestUri?.PathAndQuery ?? "";

            if (req.Method == HttpMethod.Get && path.EndsWith("ISAPI/Security/users"))
            {
                var xml = userCreatedOnNvr
                    ? @"<UserList><User><id>1</id><userName>admin</userName><userLevel>Administrator</userLevel></User><User><id>2</id><userName>Monitoreo</userName><userLevel>Operator</userLevel></User><User><id>3</id><userName>nuevo_operador</userName><userLevel>Operator</userLevel></User></UserList>"
                    : @"<UserList><User><id>1</id><userName>admin</userName><userLevel>Administrator</userLevel></User><User><id>2</id><userName>Monitoreo</userName><userLevel>Operator</userLevel></User></UserList>";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(xml) };
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("ISAPI/Security/users/3"))
            {
                var body = await req.Content!.ReadAsStringAsync();
                if (body.Contains("<loginPassword>AdminSecret!</loginPassword>") && !body.Contains("remotePermissionList"))
                {
                    userCreatedOnNvr = true;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent(@"<ResponseStatus><statusCode>1</statusCode><statusString>OK</statusString></ResponseStatus>")
                    };
                }
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<ResponseStatus><statusCode>6</statusCode><statusString>Invalid XML Content</statusString><subStatusCode>badXmlContent</subStatusCode></ResponseStatus>")
                };
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("ISAPI/Security/userPermission/3"))
            {
                // Simular NVR que no soporta GET individual y exige /ISAPI/Security/userPermission
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<ResponseStatus><statusCode>4</statusCode><statusString>Invalid Operation</statusString><subStatusCode>notSupport</subStatusCode></ResponseStatus>")
                };
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("ISAPI/Security/userPermission"))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<UserPermissionList version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema""><UserPermission version=""1.0""><id>3</id><userID>3</userID><userType>operator</userType><remotePermission><preview>false</preview><playBack>false</playBack><videoChannelPermissionList><videoChannelPermission><id>1</id><preview>false</preview><playBack>false</playBack></videoChannelPermission><videoChannelPermission><id>2</id><preview>false</preview><playBack>false</playBack></videoChannelPermission></videoChannelPermissionList><logOrStateCheck>false</logOrStateCheck></remotePermission></UserPermission></UserPermissionList>")
                };
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("ISAPI/Security/userPermission/3"))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<ResponseStatus><statusCode>4</statusCode><subStatusCode>notSupport</subStatusCode></ResponseStatus>")
                };
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("ISAPI/Security/userPermission"))
            {
                var body = await req.Content!.ReadAsStringAsync();
                if (body.Contains("UserPermissionList") && body.Contains("<id>1</id><preview>true</preview>"))
                {
                    permissionsUpdatedOnNvr = true;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent(@"<ResponseStatus><statusCode>1</statusCode><statusString>OK</statusString></ResponseStatus>")
                    };
                }
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://192.168.1.50/") };
        var createReq = new CreateNvrUserRequest
        {
            UserName = "nuevo_operador",
            Password = "OperadorPass2026!",
            UserLevel = "Operator",
            AllowLive = true,
            AllowPlayback = true,
            ChannelPermissions = new List<ChannelPermissionDto>
            {
                new ChannelPermissionDto { ChannelNumber = 1, AllowLive = true, AllowPlayback = true },
                new ChannelPermissionDto { ChannelNumber = 2, AllowLive = false, AllowPlayback = false }
            }
        };

        var (success, message) = await apiService.CreateUserAsync(client, createReq, "AdminSecret!");

        success.Should().BeTrue();
        userCreatedOnNvr.Should().BeTrue();
        permissionsUpdatedOnNvr.Should().BeTrue();
        message.Should().Contain("ID 3");
    }

    [Fact]
    public async Task HikvisionApiService_DeleteUserByNameAsync_FailsSafelyWhenNvrIsOffline_WithoutFalsePositiveRetirement()
    {
        var appSettings = new AppSettings { MaxRetries = 1, TimeoutSeconds = 5 };
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            _xmlParser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("NVR unreachable"));

        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://192.168.1.99/") };

        var (success, message) = await apiService.DeleteUserByNameAsync(client, "operador_remoto", "AdminPass!");

        success.Should().BeFalse("Si el NVR está apagado no debe dar por eliminado al usuario");
        message.Should().Contain("No se pudo obtener la lista de usuarios");
    }

    [Theory]
    [InlineData("operador1", "Ab123!", false)]          // < 8 caracteres
    [InlineData("operador1", "Operador12026!", false)]  // Contiene el userName
    [InlineData("operador1", "1rodarepo2026!", false)]  // Contiene el userName invertido
    [InlineData("operador 1", "HikVision#2026", false)] // Nombre con espacios
    [InlineData("operador1", "1234567890", false)]      // Solo 1 categoría (solo dígitos)
    [InlineData("operador_1", "HikVision#2026", true)]  // Válido conforme a reglas Hikvision
    public void ValidateUserCredentialsForDevice_EnforcesHikvisionFirmwareRules(string user, string pass, bool expectedValid)
    {
        var (isValid, _) = HikvisionXmlParser.ValidateUserCredentialsForDevice(user, pass);
        isValid.Should().Be(expectedValid);
    }

    [Fact]
    public async Task HikvisionApiService_CreateUserAsync_AbortsImmediatelyOn401Unauthorized_ToPreventNvrIpLockout()
    {
        var appSettings = new AppSettings { MaxRetries = 3, TimeoutSeconds = 5 };
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            _xmlParser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        int putAttempts = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<UserList><User><id>1</id><userName>admin</userName></User></UserList>")
                });
            }

            Interlocked.Increment(ref putAttempts);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
        });

        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://192.168.1.88/") };
        var reqDto = new CreateNvrUserRequest
        {
            UserName = "operador_seguro",
            Password = "SafePassword#2026",
            UserLevel = "Operator"
        };

        var (success, message) = await apiService.CreateUserAsync(client, reqDto, "WrongAdminPass!");

        success.Should().BeFalse();
        putAttempts.Should().Be(1, "Ante 401 debe abortar en el primer intento sin reintentar ni ejecutar fallbacks para no activar Illegal Login Lock en el NVR");
        message.Should().Contain("401");
    }

    [Fact]
    public void BuildUserPermissionPayloads_PreservesVer10Namespace_ForLegacyDvrs()
    {
        string legacyDvrXml = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<UserPermissionList version=""1.0"" xmlns=""http://www.hikvision.com/ver10/XMLSchema"">
  <UserPermission version=""1.0"" xmlns=""http://www.hikvision.com/ver10/XMLSchema"">
    <id>2</id>
    <userID>2</userID>
    <userType>operator</userType>
    <remotePermission version=""1.0"" xmlns=""http://www.hikvision.com/ver10/XMLSchema"">
      <playBack>false</playBack>
      <preview>false</preview>
      <videoChannelPermissionList>
        <videoChannelPermission><id>1</id><preview>false</preview><playBack>false</playBack></videoChannelPermission>
      </videoChannelPermissionList>
    </remotePermission>
  </UserPermission>
</UserPermissionList>";

        var req = new CreateNvrUserRequest
        {
            UserName = "op_dvr",
            Password = "DvrPassword#26",
            UserLevel = "Operator",
            AllowLive = true,
            AllowPlayback = true
        };

        var (singleXml, listXml, _) = _xmlParser.BuildUserPermissionPayloads(legacyDvrXml, 2, req);

        singleXml.Should().Contain("http://www.hikvision.com/ver10/XMLSchema");
        listXml.Should().Contain("http://www.hikvision.com/ver10/XMLSchema");
        listXml.Should().NotContain("http://www.hikvision.com/ver20/XMLSchema");
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _sendAsync;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        {
            _sendAsync = sendAsync;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _sendAsync(request, cancellationToken);
    }
}
