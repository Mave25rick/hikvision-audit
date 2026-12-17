using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Application.Inventory;
using VideoRetentionPro.Application.NvrStatus;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Application.Security;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Hikvision.Client;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Hikvision.Search;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Presentation.Services;
using VideoRetentionPro.Presentation.ViewModels;
using VideoRetentionPro.Presentation.Views;

namespace VideoRetentionPro;

/// <summary>
/// Punto de entrada y ciclo de vida de la aplicación WPF.
/// </summary>
public partial class App : System.Windows.Application
{
    private static bool _frameworkMetadataInitialized;
    private IHost? _host;
    private Task? _hostStartTask;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host no inicializado.");
    public static IServiceProvider ServiceProvider => ((App)Current).Services;

    public App()
    {
        if (!_frameworkMetadataInitialized)
        {
            _frameworkMetadataInitialized = true;
            System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(System.Windows.Media.Animation.Timeline),
                new FrameworkPropertyMetadata(60));
            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(
                    System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));
        }
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;

        // Capturar excepciones no controladas
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Log.Fatal(ex, "Excepción no controlada en AppDomain");
            Log.CloseAndFlush();
        };

        DispatcherUnhandledException += (s, e) =>
        {
            Log.Fatal(e.Exception, "Excepción no controlada en Dispatcher de WPF");
            MessageBox.Show(
                $"Error inesperado en la interfaz de usuario:\n\n{e.Exception.Message}\n\nDetalles:\n{e.Exception.StackTrace}",
                "Error en la Aplicación",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            Log.Error(e.Exception, "Excepción no observada en tarea asíncrona");
            e.SetObserved();
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Prevenir cierre prematuro de WPF durante las tareas asíncronas de inicio
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 1. Configurar Serilog
        ConfigureLogging();

        try
        {
            Log.Information("=== Iniciando VideoRetention Pro (WPF) ===");

            bool isDemoMode = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
            if (isDemoMode)
            {
                var demoDbPath = Path.Combine(Path.GetTempPath(), "hikvision-audit-demo.db");
                TryDeleteFile(demoDbPath);
                TryDeleteFile(demoDbPath + "-wal");
                TryDeleteFile(demoDbPath + "-shm");
                DatabaseConfiguration.UseDemoDatabase(demoDbPath);
                Log.Information("Iniciando entorno de demostración con base SQLite temporal: {DemoDb}", demoDbPath);
            }
            else
            {
                Log.Information("Comprobando configuración de base de datos...");
                if (!await EnsureDatabaseConfiguredAsync())
                {
                    Log.Warning("Aplicación cerrada: no se configuró la base de datos.");
                    Shutdown();
                    return;
                }
            }

            Log.Information("Construyendo Host de inyección de dependencias...");
            var builder = Host.CreateApplicationBuilder(e.Args);
            ConfigureServices(builder);
            _host = builder.Build();
            _ = _host.Services.GetRequiredService<AppSettingsManager>();

            using (var scope = _host.Services.CreateScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<RetentionContext>();
                var (provider, _) = DatabaseConfiguration.ResolveSettings();
                try
                {
                    Log.Information("Inicializando esquema de base de datos ({Provider})...", provider);
                    await DatabaseConfiguration.InitializeDatabaseAsync(dbContext, provider);
                    if (isDemoMode)
                    {
                        await DemoDataSeeder.SeedAsync(dbContext);
                    }
                    Log.Information("Base de datos verificada y lista.");
                }
                catch (Exception dbEx)
                {
                    Log.Error(dbEx, "Error al inicializar la base de datos");
                    MessageBox.Show(
                        $"Error al inicializar la base de datos: {dbEx.Message}\n\n" +
                        "Verifique la configuración de conexión en appsettings.json.",
                        "Error de Base de Datos",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    Shutdown();
                    return;
                }
            }

            // 5. Instanciar y mostrar ventana principal WPF
            Log.Information("Instanciando ventana principal MainWindow...");
            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();

            Log.Information("Ventana principal cargada y visible con éxito.");

            // 6. Iniciar servicios en segundo plano (NetworkMonitor) sin bloquear la UI
            _hostStartTask = Task.Run(async () =>
            {
                try
                {
                    Log.Information("Iniciando servicios en segundo plano...");
                    await _host.StartAsync();
                    Log.Information("Servicios en segundo plano iniciados correctamente.");
                }
                catch (Exception bgEx)
                {
                    Log.Error(bgEx, "Error al iniciar servicios en segundo plano");
                }
            });
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fallo crítico durante el inicio de la aplicación");
            MessageBox.Show(
                $"Error crítico al iniciar la aplicación:\n\n{ex.Message}\n\nDetalles:\n{ex.StackTrace}\n\nConsulte el archivo de registro en logs/ para más información.",
                "Error Crítico",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("Cerrando VideoRetention Pro...");
        if (_host != null)
        {
            try
            {
                _hostStartTask?.Wait(TimeSpan.FromSeconds(2));
                _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error deteniendo Host durante la salida");
            }
            finally
            {
                _host.Dispose();
            }
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static void ConfigureLogging()
    {
        var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logDir, "app-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                flushToDiskInterval: TimeSpan.FromMilliseconds(200),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static async Task<bool> EnsureDatabaseConfiguredAsync()
    {
        var (provider, connectionString) = DatabaseConfiguration.ResolveSettings();

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            if (await TestDatabaseConnectionAsync(provider, connectionString))
            {
                return true;
            }
        }

        var dialogService = new DialogService();
        var loggerFactory = LoggerFactory.Create(b => b.AddSerilog());
        var logger = loggerFactory.CreateLogger<DatabaseConfigViewModel>();
        var vm = new DatabaseConfigViewModel(dialogService, logger, showCancel: !string.IsNullOrWhiteSpace(connectionString));
        var window = new DatabaseConfigWindow(vm);
        bool configured = window.ShowDialog() == true;
        if (ReferenceEquals(Current?.MainWindow, window))
        {
            Current.MainWindow = null;
        }
        return configured;
    }

    private static async Task<bool> TestDatabaseConnectionAsync(string provider, string connectionString)
    {
        try
        {
            if (string.Equals(provider, DatabaseConfiguration.ProviderSqlite, StringComparison.OrdinalIgnoreCase))
            {
                var sqliteBuilder = new SqliteConnectionStringBuilder(connectionString);
                if (!string.IsNullOrWhiteSpace(sqliteBuilder.DataSource) &&
                    !string.Equals(sqliteBuilder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase))
                {
                    var dir = Path.GetDirectoryName(sqliteBuilder.DataSource);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                }

                using var sqliteConn = new SqliteConnection(sqliteBuilder.ConnectionString);
                await sqliteConn.OpenAsync();
                return true;
            }

            using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            return true;
        }
        catch (SqlException ex) when (ex.Number == 4060)
        {
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "No se pudo conectar a la base de datos con la cadena actual");
            return false;
        }
    }

    private static void ConfigureServices(HostApplicationBuilder builder)
    {
        // AppSettings con valores por defecto
        var defaultSettings = new AppSettings
        {
            MonthsBack = 24,
            TimeoutSeconds = 20,
            MaxRetries = 3,
            MaxParallelStores = 3,
            InterRequestDelayMs = 0,
            MaxConnectionsPerServer = 2,
            NetworkCheckIntervalSeconds = 8,
            SkipNoVideo = true
        };

        builder.Services.AddSingleton(defaultSettings);
        builder.Services.AddSingleton<AppSettingsManager>();

        // Serilog a Microsoft.Extensions.Logging
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(Log.Logger);

        // DbContext
        builder.Services.AddDbContext<RetentionContext>();

        // Servicios core
        builder.Services.AddSingleton<IStoreService, StoreService>();
        builder.Services.AddSingleton<IStoreGroupService, StoreGroupService>();
        builder.Services.AddSingleton<NvrStatusService>();
        builder.Services.AddSingleton<NetworkMonitorBackgroundService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkMonitorBackgroundService>());
        builder.Services.AddSingleton<IEventAggregator, EventAggregator>();

        // Infraestructura Hikvision
        builder.Services.AddSingleton<HikvisionXmlParser>();
        builder.Services.AddSingleton<IHikvisionSearchService, HikvisionSearchService>();
        builder.Services.AddSingleton<ISearchStrategy, WideRangeSearchStrategy>();
        builder.Services.AddSingleton<ISearchStrategy, BinarySearchStrategy>();
        builder.Services.AddSingleton<ISearchStrategy, MonthlySearchStrategy>();
        builder.Services.AddSingleton<IHikvisionApiService, HikvisionApiService>();

        // Analisis
        builder.Services.AddSingleton<RecordingIntegrityService>();
        builder.Services.AddSingleton<RetentionAnalyzer>();
        builder.Services.AddSingleton<AnalysisOrchestratorService>();

        // Reportes
        builder.Services.AddSingleton<AnalysisReviewService>();
        builder.Services.AddSingleton<ConsolidatedReportService>();

        // Inventario y salud
        builder.Services.AddSingleton<InventoryService>();
        builder.Services.AddSingleton<HealthService>();
        builder.Services.AddSingleton<INvrUserManagementService, NvrUserManagementService>();
        builder.Services.AddSingleton<INvrUserExportService, NvrUserExportService>();

        // Servicios de navegación y diálogos WPF
        builder.Services.AddSingleton<NavigationService>();
        builder.Services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        builder.Services.AddSingleton<IDialogService, DialogService>();

        // ViewModels WPF
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<StoreManagementViewModel>();
        builder.Services.AddSingleton<AnalysisViewModel>();
        builder.Services.AddSingleton<AnalysisReviewViewModel>();
        builder.Services.AddSingleton<ConsolidatedReportsViewModel>();
        builder.Services.AddSingleton<InventoryViewModel>();
        builder.Services.AddSingleton<HealthViewModel>();
        builder.Services.AddSingleton<NvrUsersViewModel>();
        builder.Services.AddTransient<CreateNvrUserViewModel>();
        builder.Services.AddTransient<NvrUserDetailViewModel>();
        builder.Services.AddTransient<ExportNvrUsersHistoryViewModel>();
        builder.Services.AddSingleton<SettingsViewModel>();

        // Vistas y ventanas WPF
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddTransient<AssetEditWindow>();
        builder.Services.AddTransient<CreateNvrUserWindow>();
        builder.Services.AddTransient<NvrUserDetailWindow>();
        builder.Services.AddTransient<ExportNvrUsersHistoryWindow>();
        builder.Services.AddTransient<NvrUsersView>();
    }
}
