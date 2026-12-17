using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.AuditWorker;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Hikvision.Client;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Hikvision.Search;
using VideoRetentionPro.Infrastructure.Persistence;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

var sharedConfigDir = System.IO.Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "VideoRetentionPro");
var sharedLocalConfig = System.IO.Path.Combine(sharedConfigDir, "appsettings.Local.json");
if (System.IO.File.Exists(sharedLocalConfig))
{
    builder.Configuration.AddJsonFile(sharedLocalConfig, optional: true, reloadOnChange: true);
}
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// Habilitar ejecución nativa como Servicio de Windows (o consola si se corre manualmente)
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "VideoRetentionAuditService";
});

// Registrar contexto de base de datos con soporte para SQLite embebido o SQL Server
var (dbProvider, connectionString) = DatabaseConfiguration.ResolveSettings(builder.Configuration);

builder.Services.AddDbContext<RetentionContext>(options =>
    DatabaseConfiguration.ConfigureDbContext(options, dbProvider, connectionString));

// Configuración general sincronizada desde analysis-config.json
var appSettings = new AppSettings();
builder.Services.AddSingleton(appSettings);
builder.Services.AddSingleton<AppSettingsManager>();

// Infraestructura Hikvision (Cliente, estrategias de búsqueda y parsers ISAPI)
builder.Services.AddSingleton<HikvisionXmlParser>();
builder.Services.AddSingleton<IHikvisionSearchService, HikvisionSearchService>();
builder.Services.AddSingleton<ISearchStrategy, WideRangeSearchStrategy>();
builder.Services.AddSingleton<ISearchStrategy, BinarySearchStrategy>();
builder.Services.AddSingleton<ISearchStrategy, MonthlySearchStrategy>();
builder.Services.AddSingleton<IHikvisionApiService, HikvisionApiService>();

// Registrar el servicio de auditoría en segundo plano autónomo 24/7
builder.Services.AddHostedService<AuditWorkerService>();

var host = builder.Build();
_ = host.Services.GetRequiredService<AppSettingsManager>();

// Inicializar esquema o aplicar migraciones según el proveedor activo
using (var scope = host.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RetentionContext>();
    await DatabaseConfiguration.InitializeDatabaseAsync(db, dbProvider);
}

await host.RunAsync();
