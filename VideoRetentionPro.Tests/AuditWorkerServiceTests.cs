using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using VideoRetentionPro.AuditWorker;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Persistence;
using Xunit;

namespace VideoRetentionPro.Tests;

public class AuditWorkerServiceTests : IDisposable
{
    private readonly ServiceProvider _serviceProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Mock<IHikvisionApiService> _apiServiceMock;
    private readonly Mock<ILogger<AuditWorkerService>> _loggerMock;
    private readonly IConfiguration _configuration;
    private readonly AuditWorkerService _workerService;

    public AuditWorkerServiceTests()
    {
        var services = new ServiceCollection();
        string dbName = "TestDb_AuditWorker_" + Guid.NewGuid();
        services.AddDbContext<RetentionContext>(options =>
            options.UseInMemoryDatabase(dbName));

        _serviceProvider = services.BuildServiceProvider();
        _scopeFactory = _serviceProvider.GetRequiredService<IServiceScopeFactory>();

        _apiServiceMock = new Mock<IHikvisionApiService>();
        _loggerMock = new Mock<ILogger<AuditWorkerService>>();

        var configData = new Dictionary<string, string?>
        {
            ["AuditWorker:PollingIntervalSeconds"] = "30",
            ["AuditWorker:MaxDegreeOfParallelism"] = "5"
        };
        _configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configData)
            .Build();

        _workerService = new AuditWorkerService(_scopeFactory, _apiServiceMock.Object, _configuration, _loggerMock.Object);
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
    }

    private async Task<StoreEntity> SeedStoreAndUserAsync(string storeId, string userName)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var store = new StoreEntity
        {
            Id = storeId,
            Name = "Sucursal " + storeId,
            Ip = "192.168.1.10",
            Port = 80,
            Username = "admin",
            Password = "Password123!",
            Protocol = "http",
            Enabled = true
        };
        context.Stores.Add(store);

        var user = new NvrUserAccountEntity
        {
            Id = Guid.NewGuid().ToString(),
            StoreId = storeId,
            UserName = userName,
            UserLevel = "Operator",
            IsRetired = false
        };
        context.NvrUsers.Add(user);

        await context.SaveChangesAsync();
        return store;
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_InsertsNewActiveSession_WhenNvrReportsUser()
    {
        // Arrange
        string storeId = "STR_01";
        var store = await SeedStoreAndUserAsync(storeId, "operador_sur");

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "operador_sur",
                    IpAddress = "10.0.1.20",
                    LoginTime = DateTime.UtcNow.AddMinutes(-8),
                    UserLevel = "Operator"
                }
            });

        // Act
        int detected = await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        detected.Should().Be(1);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var sessions = await context.NvrUserSessions.Where(s => s.StoreId == storeId).ToListAsync();
        sessions.Should().HaveCount(1);

        var session = sessions.First();
        session.UserName.Should().Be("operador_sur");
        session.RemoteIp.Should().Be("10.0.1.20");
        session.IsActive.Should().BeTrue();
        session.LogoutTime.Should().BeNull();
        session.CaptureSource.Should().Be("ServerWorker24/7");
        session.DurationMinutes.Should().NotBeNull();
        session.DurationMinutes!.Value.Should().BeGreaterThanOrEqualTo(8);
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_UpdatesHeartbeatAndDuration_WhenUserRemainsConnected()
    {
        // Arrange
        string storeId = "STR_02";
        var store = await SeedStoreAndUserAsync(storeId, "operador_norte");

        var nvrSessions = new List<NvrSession>
        {
            new NvrSession
            {
                UserName = "operador_norte",
                IpAddress = "10.0.1.30",
                LoginTime = DateTime.UtcNow.AddMinutes(-20),
                UserLevel = "Operator"
            }
        };

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(nvrSessions);

        // Primer ciclo (alta)
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Segundo ciclo (30s después, sigue conectado)
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var sessions = await context.NvrUserSessions.Where(s => s.StoreId == storeId).ToListAsync();
        sessions.Should().HaveCount(1, "El servidor autónomo no debe duplicar registros de la misma sesión");

        var session = sessions.First();
        session.IsActive.Should().BeTrue();
        session.DurationMinutes.Should().NotBeNull();
        session.DurationMinutes!.Value.Should().BeGreaterThanOrEqualTo(20);
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_ClosesSession_WhenUserDisconnects()
    {
        // Arrange
        string storeId = "STR_03";
        var store = await SeedStoreAndUserAsync(storeId, "operador_este");

        // Ciclo 1: Conectado
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "operador_este",
                    IpAddress = "10.0.1.40",
                    LoginTime = DateTime.UtcNow.AddMinutes(-12),
                    UserLevel = "Operator"
                }
            });

        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Ciclo 2: Se desconecta
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>());

        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var session = await context.NvrUserSessions.FirstOrDefaultAsync(s => s.StoreId == storeId && s.UserName == "operador_este");
        session.Should().NotBeNull();
        session!.IsActive.Should().BeFalse();
        session.LogoutTime.Should().NotBeNull();
        session.DurationMinutes.Should().NotBeNull();
        session.DurationMinutes!.Value.Should().BeGreaterThanOrEqualTo(12);
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_ClosesSession_WhenNvrThrowsExceptionOrOffline()
    {
        // Arrange
        string storeId = "STR_04";
        var store = await SeedStoreAndUserAsync(storeId, "operador_caida");

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = storeId,
                UserName = "operador_caida",
                RemoteIp = "10.0.1.50",
                LoginTime = DateTime.UtcNow.AddMinutes(-30),
                LastHeartbeatAt = DateTime.UtcNow,
                IsActive = true,
                CaptureSource = "ServerWorker24/7"
            });
            await context.SaveChangesAsync();
        }

        // Simular que el NVR se desconecta o cae
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Connection timed out to NVR"));

        // Act
        int detected = await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        detected.Should().Be(0);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var session = await context.NvrUserSessions.FirstOrDefaultAsync(s => s.StoreId == storeId && s.UserName == "operador_caida");
            session.Should().NotBeNull();
            session!.IsActive.Should().BeFalse();
            session.LogoutTime.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_GeneratesSecurityAlert_WhenUserIsNotInAuthorizedInventory()
    {
        // Arrange
        string storeId = "STR_05";
        // Sembrar tienda pero NO el usuario clandestino
        var store = await SeedStoreAndUserAsync(storeId, "usuario_legal");

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "intruso_clandestino",
                    IpAddress = "10.200.1.99",
                    LoginTime = DateTime.UtcNow,
                    UserLevel = "Administrator"
                }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

        var alert = await context.SecurityAlerts.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains("intruso_clandestino"));
        alert.Should().NotBeNull();
        alert!.Severity.Should().Be("CRITICAL");
        alert.AlertType.Should().Be("UNAUTHORIZED_USER");
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_ReconcilesAndReactivatesSession_WhenNvrRecoversAfterOffline()
    {
        // Arrange
        string storeId = "STR_RECONCILE";
        var store = await SeedStoreAndUserAsync(storeId, "operador_reconciliado");

        var loginTime = DateTime.UtcNow.AddMinutes(-25);
        var activeSession = new NvrSession
        {
            UserName = "operador_reconciliado",
            IpAddress = "10.0.1.60",
            LoginTime = loginTime,
            UserLevel = "Operator"
        };

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession> { activeSession });

        // Ciclo 1: Sesión conectada normalmente
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var s1 = await context.NvrUserSessions.FirstOrDefaultAsync(s => s.StoreId == storeId);
            s1.Should().NotBeNull();
            s1!.IsActive.Should().BeTrue();
        }

        // Ciclo 2: Microcorte de red (NVR offline temporal)
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Temporary timeout to NVR"));

        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var s2 = await context.NvrUserSessions.FirstOrDefaultAsync(s => s.StoreId == storeId);
            s2.Should().NotBeNull();
            s2!.IsActive.Should().BeFalse();
            s2.LogoutTime.Should().NotBeNull();
        }

        // Ciclo 3: Red restablecida (NVR reporta la misma sesión que sigue abierta en el grabador)
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession> { activeSession });

        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert: Se reconcilia y reactiva la sesión existente, sin duplicar registros
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var allSessions = await context.NvrUserSessions.Where(s => s.StoreId == storeId).ToListAsync();

            allSessions.Should().HaveCount(1, "No debe duplicar registros por microcortes transitorios de red");

            var session = allSessions.First();
            session.IsActive.Should().BeTrue("La sesión reconciliada debe marcarse activa nuevamente");
            session.LogoutTime.Should().BeNull("El LogoutTime debe removerse al reactivar la sesión");
            session.DurationMinutes.Should().NotBeNull();
            session.DurationMinutes!.Value.Should().BeGreaterThanOrEqualTo(25);
        }
    }

    [Fact]
    public async Task CleanupStaleZombieSessionsAsync_ClosesSessionsWithOldHeartbeats()
    {
        // Arrange
        string storeId = "STR_ZOMBIE";
        await SeedStoreAndUserAsync(storeId, "operador_zombi");

        var oldHeartbeat = DateTime.UtcNow.AddMinutes(-25);
        var recentHeartbeat = DateTime.UtcNow.AddMinutes(-2);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            // Sesión zombi con latido viejo (> 10 min)
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "zombie-session-1",
                StoreId = storeId,
                UserName = "operador_zombi",
                RemoteIp = "192.168.1.100",
                LoginTime = oldHeartbeat.AddMinutes(-60),
                LastHeartbeatAt = oldHeartbeat,
                IsActive = true,
                CreatedAt = oldHeartbeat.AddMinutes(-60),
                CaptureSource = "ServerWorker24/7"
            });

            // Sesión viva con latido reciente (< 10 min)
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "active-session-2",
                StoreId = storeId,
                UserName = "operador_vivo",
                RemoteIp = "192.168.1.101",
                LoginTime = recentHeartbeat.AddMinutes(-10),
                LastHeartbeatAt = recentHeartbeat,
                IsActive = true,
                CreatedAt = recentHeartbeat.AddMinutes(-10),
                CaptureSource = "ServerWorker24/7"
            });

            await context.SaveChangesAsync();
        }

        // Act
        int closedCount = await _workerService.CleanupStaleZombieSessionsAsync(CancellationToken.None);

        // Assert
        closedCount.Should().Be(1);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var zombie = await context.NvrUserSessions.FindAsync("zombie-session-1");
            zombie.Should().NotBeNull();
            zombie!.IsActive.Should().BeFalse();
            zombie.LogoutTime.Should().Be(oldHeartbeat);
            zombie.DurationMinutes.Should().Be(60);

            var active = await context.NvrUserSessions.FindAsync("active-session-2");
            active.Should().NotBeNull();
            active!.IsActive.Should().BeTrue();
            active.LogoutTime.Should().BeNull();
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_DoesNotHijackStaleZombieSession_WhenNvrReportsUser()
    {
        // Arrange
        string storeId = "STR_NO_HIJACK";
        var store = await SeedStoreAndUserAsync(storeId, "operador_secuestro");

        var oldDate = DateTime.UtcNow.AddDays(-5);
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            // Sesión zombi de hace 5 días
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "old-zombie-session",
                StoreId = storeId,
                UserName = "operador_secuestro",
                RemoteIp = "10.0.0.50",
                LoginTime = oldDate,
                LastHeartbeatAt = oldDate,
                IsActive = true,
                CreatedAt = oldDate,
                CaptureSource = "ServerWorker24/7"
            });
            await context.SaveChangesAsync();
        }

        var newLogin = DateTime.UtcNow.AddMinutes(-5);
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "operador_secuestro",
                    IpAddress = "10.0.0.50",
                    LoginTime = newLogin,
                    UserLevel = "Operator"
                }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert: La sesión zombi de hace 5 días debe cerrarse, y debe crearse una nueva sesión limpia de hoy
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var oldSession = await context.NvrUserSessions.FindAsync("old-zombie-session");
            oldSession.Should().NotBeNull();
            oldSession!.IsActive.Should().BeFalse("La sesión zombi debe cerrarse y no ser secuestrada");

            var activeSessions = await context.NvrUserSessions
                .Where(s => s.StoreId == storeId && s.IsActive)
                .ToListAsync();

            activeSessions.Should().HaveCount(1, "Debe haber una sola sesión activa nueva");
            var newSession = activeSessions.First();
            newSession.Id.Should().NotBe("old-zombie-session");
            newSession.DurationMinutes.Should().BeLessThan(10, "La nueva sesión no debe acumular días de la sesión zombi");
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_DeduplicatesMultipleActiveSessionsInDb()
    {
        // Arrange
        string storeId = "STR_DEDUP";
        var store = await SeedStoreAndUserAsync(storeId, "operador_dedup");

        var now = DateTime.UtcNow;
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            // Dos registros activos duplicados en la BD para el mismo usuario e IP
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "session-duplicate-old",
                StoreId = storeId,
                UserName = "operador_dedup",
                RemoteIp = "10.0.0.60",
                LoginTime = now.AddMinutes(-20),
                LastHeartbeatAt = now.AddMinutes(-4),
                IsActive = true,
                CreatedAt = now.AddMinutes(-20),
                CaptureSource = "ServerWorker24/7"
            });
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "session-duplicate-newer",
                StoreId = storeId,
                UserName = "operador_dedup",
                RemoteIp = "10.0.0.60",
                LoginTime = now.AddMinutes(-15),
                LastHeartbeatAt = now.AddMinutes(-1),
                IsActive = true,
                CreatedAt = now.AddMinutes(-15),
                CaptureSource = "ServerWorker24/7"
            });
            await context.SaveChangesAsync();
        }

        // El NVR solo reporta 1 sesión activa
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "operador_dedup",
                    IpAddress = "10.0.0.60",
                    LoginTime = now.AddMinutes(-15),
                    UserLevel = "Operator"
                }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert: Solo debe quedar 1 sesión activa en la base de datos; el duplicado debe cerrarse
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var activeSessions = await context.NvrUserSessions
                .Where(s => s.StoreId == storeId && s.IsActive)
                .ToListAsync();

            activeSessions.Should().HaveCount(1, "Debe deduplicar y dejar solo 1 sesión activa");

            var closedSession = await context.NvrUserSessions.FindAsync("session-duplicate-old");
            closedSession.Should().NotBeNull();
            closedSession!.IsActive.Should().BeFalse("El duplicado redundante debe quedar cerrado");
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_GeneratesSecurityAlert_WhenUserExistsInInventoryButIsUnauthorized()
    {
        // Arrange
        string storeId = "STR_UNAUTH_ALERT";
        var store = await SeedStoreAndUserAsync(storeId, "usuario_sospechoso");

        // Marcar la cuenta explícitamente como IsAuthorized = false (Sospechosa)
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var user = await context.NvrUsers.FirstAsync(u => u.StoreId == storeId && u.UserName == "usuario_sospechoso");
            user.IsAuthorized = false;
            await context.SaveChangesAsync();
        }

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "usuario_sospechoso",
                    IpAddress = "192.168.10.55",
                    LoginTime = DateTime.UtcNow,
                    UserLevel = "Operator"
                }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert: El worker 24/7 debe detectar que es una cuenta no autorizada operando en vivo y generar alerta
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();

            var alert = await context.SecurityAlerts
                .FirstOrDefaultAsync(a => a.StoreId == storeId && a.Title.Contains("usuario_sospechoso"));

            alert.Should().NotBeNull("El worker 24/7 debe emitir alerta ante conexiones de cuentas no autorizadas");
            alert!.Severity.Should().Be("CRITICAL");
            alert.AlertType.Should().Be("UNAUTHORIZED_USER");
            alert.Description.Should().Contain("Usuario Temporal / No Autorizado");
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_ClosesOpenSessions_EvenWhenCancellationTokenExpiredByTimeout()
    {
        // Arrange
        string storeId = "STR_TIMEOUT_CLOSE";
        var store = await SeedStoreAndUserAsync(storeId, "operador_timeout");

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            context.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = "session-open-before-timeout",
                StoreId = storeId,
                UserName = "operador_timeout",
                RemoteIp = "10.0.1.90",
                LoginTime = DateTime.UtcNow.AddMinutes(-15),
                LastHeartbeatAt = DateTime.UtcNow.AddMinutes(-1),
                IsActive = true,
                CaptureSource = "ServerWorker24/7"
            });
            await context.SaveChangesAsync();
        }

        using var expiredCts = new CancellationTokenSource();
        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .Returns<HttpClient, CancellationToken>((_, token) =>
            {
                // Simular que el timeout de 6s por tienda se dispara durante la llamada HTTP
                expiredCts.Cancel();
                throw new OperationCanceledException(token);
            });

        // Act
        int detected = await _workerService.HarvestStoreSessionsAsync(store, expiredCts.Token);

        // Assert
        detected.Should().Be(0);

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var session = await context.NvrUserSessions.FindAsync("session-open-before-timeout");
            session.Should().NotBeNull();
            session!.IsActive.Should().BeFalse("Incluso si el token HTTP expiró, las sesiones colgadas en BD deben cerrarse");
            session.LogoutTime.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_DoesNotSuppressAlert_WhenAnotherUserWithSuperstringNameHasOpenAlert()
    {
        // Arrange
        string storeId = "STR_SUBSTRING_ALERT";
        var store = await SeedStoreAndUserAsync(storeId, "usuario_base");

        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            // Alerta previa para 'operador_10' (contiene la subcadena 'operador_1')
            context.SecurityAlerts.Add(new SecurityAlertEntity
            {
                StoreId = storeId,
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = "Sesión de cuenta no autorizada detectada: operador_10",
                Description = "Alerta previa para operador_10",
                DetectedAt = DateTime.UtcNow.AddMinutes(-5),
                IsResolved = false
            });
            await context.SaveChangesAsync();
        }

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession
                {
                    UserName = "operador_1",
                    IpAddress = "10.10.10.1",
                    LoginTime = DateTime.UtcNow,
                    UserLevel = "Operator"
                }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var alerts = await context.SecurityAlerts.Where(a => a.StoreId == storeId).ToListAsync();
            alerts.Should().HaveCount(2, "La alerta para 'operador_1' no debe suprimirse por existir una de 'operador_10'");
            alerts.Should().Contain(a => a.Title == "Sesión de cuenta no autorizada detectada: operador_1");
        }
    }

    [Fact]
    public async Task HarvestStoreSessionsAsync_DoesNotDuplicateAlert_WhenSameUnauthorizedUserHasMultipleConcurrentSessions()
    {
        // Arrange
        string storeId = "STR_MULTI_CONN_ALERT";
        var store = await SeedStoreAndUserAsync(storeId, "usuario_autorizado");

        _apiServiceMock
            .Setup(a => a.GetActiveSessionsAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrSession>
            {
                new NvrSession { UserName = "intruso_multi", IpAddress = "10.0.0.11", LoginTime = DateTime.UtcNow },
                new NvrSession { UserName = "intruso_multi", IpAddress = "10.0.0.12", LoginTime = DateTime.UtcNow }
            });

        // Act
        await _workerService.HarvestStoreSessionsAsync(store, CancellationToken.None);

        // Assert
        using (var scope = _scopeFactory.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
            var alerts = await context.SecurityAlerts
                .Where(a => a.StoreId == storeId && a.Title.Contains("intruso_multi"))
                .ToListAsync();

            alerts.Should().HaveCount(1, "Solo debe generarse una alerta por usuario no autorizado aunque tenga dos conexiones simultáneas");
        }
    }

    [Fact]
    public async Task HikvisionApiService_GetActiveSessionsAsync_RecoversWhenNvrComesOnlineAfterInitialOffline()
    {
        // Arrange
        var appSettings = new AppSettings { MaxRetries = 1, TimeoutSeconds = 5 };
        var xmlParser = new VideoRetentionPro.Infrastructure.Hikvision.Parsing.HikvisionXmlParser(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Parsing.HikvisionXmlParser>.Instance);
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            xmlParser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        bool isOnline = false;
        int requestCount = 0;
        var handler = new DelegatingHandlerStub((req, _) =>
        {
            Interlocked.Increment(ref requestCount);
            if (!isOnline)
            {
                throw new HttpRequestException("Host unreachable");
            }

            const string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<SessionList><Session><userName>operador_recuperado</userName><ipAddress>192.168.1.50</ipAddress></Session></SessionList>";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(xml)
            });
        });

        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://192.168.1.200:80/") };

        // Act 1: NVR apagado en el primer ciclo
        var offlineResult = await apiService.GetActiveSessionsAsync(client);
        offlineResult.Should().BeEmpty();

        // Act 2: NVR vuelve en línea en el siguiente ciclo
        isOnline = true;
        var onlineResult = await apiService.GetActiveSessionsAsync(client);

        // Assert: No quedó bloqueado como UnsupportedEndpoint y recuperó la sesión
        onlineResult.Should().HaveCount(1);
        onlineResult[0].UserName.Should().Be("operador_recuperado");
    }

    [Fact]
    public void HikvisionApiService_CreateAuthenticatedClient_RecreatesClientWhenCredentialsChange()
    {
        // Arrange
        var appSettings = new AppSettings { MaxRetries = 1, TimeoutSeconds = 5 };
        var xmlParser = new VideoRetentionPro.Infrastructure.Hikvision.Parsing.HikvisionXmlParser(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Parsing.HikvisionXmlParser>.Instance);
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            xmlParser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        var config1 = new NvrConfig { Ip = "192.168.10.25", Port = 80, Username = "admin", Password = "OldPassword1!", Protocol = "http" };
        var config1Same = new NvrConfig { Ip = "192.168.10.25", Port = 80, Username = "admin", Password = "OldPassword1!", Protocol = "http" };
        var config2NewPass = new NvrConfig { Ip = "192.168.10.25", Port = 80, Username = "admin", Password = "NewPassword2!", Protocol = "http" };

        // Act
        var client1 = apiService.CreateAuthenticatedClient(config1);
        var client1Cached = apiService.CreateAuthenticatedClient(config1Same);
        var client2 = apiService.CreateAuthenticatedClient(config2NewPass);

        // Assert
        client1Cached.Should().BeSameAs(client1, "Mismas credenciales deben reutilizar el HttpClient cacheado");
        client2.Should().NotBeSameAs(client1, "Cambio de contraseña debe invalidar y recrear el HttpClient");
    }

    private sealed class DelegatingHandlerStub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _sendAsync;

        public DelegatingHandlerStub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        {
            _sendAsync = sendAsync;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _sendAsync(request, cancellationToken);
    }
}

