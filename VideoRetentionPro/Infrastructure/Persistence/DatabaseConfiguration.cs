using System;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace VideoRetentionPro.Infrastructure.Persistence;

/// <summary>
/// Centraliza la resolución del motor de base de datos (SQLite embebido o SQL Server),
/// normalización de rutas relativas e inicialización de esquema.
/// </summary>
public static class DatabaseConfiguration
{
    public const string ProviderSqlite = "Sqlite";
    public const string ProviderSqlServer = "SqlServer";

    private static readonly SqlitePragmaConnectionInterceptor SqliteInterceptor = new();
    private static IConfiguration? _cachedConfiguration;

    /// <summary>
    /// Indica si la aplicación se está ejecutando en modo demostración con datos sintéticos locales.
    /// </summary>
    public static bool IsDemoMode { get; private set; }

    /// <summary>
    /// Proveedor forzado en tiempo de ejecución cuando se activa un entorno aislado.
    /// </summary>
    public static string? OverrideProvider { get; private set; }

    /// <summary>
    /// Cadena de conexión forzada en tiempo de ejecución.
    /// </summary>
    public static string? OverrideConnectionString { get; private set; }

    /// <summary>
    /// Configura el motor para ejecutar una instancia aislada en modo demostración sobre SQLite.
    /// </summary>
    public static void UseDemoDatabase(string sqliteFilePath)
    {
        IsDemoMode = true;
        OverrideProvider = ProviderSqlite;
        OverrideConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sqliteFilePath
        }.ConnectionString;
    }

    /// <summary>
    /// Limpia la configuración en caché para forzar su recarga desde archivo.
    /// </summary>
    public static void ResetCache()
    {
        _cachedConfiguration = null;
    }

    /// <summary>
    /// Resuelve el proveedor de base de datos y la cadena de conexión efectivos.
    /// </summary>
    public static (string Provider, string ConnectionString) ResolveSettings(IConfiguration? externalConfig = null)
    {
        if (!string.IsNullOrWhiteSpace(OverrideConnectionString))
        {
            return (OverrideProvider ?? ProviderSqlite, OverrideConnectionString);
        }

        var config = externalConfig ?? GetCachedConfiguration();
        var rawProvider = config["Database:Provider"]?.Trim();
        var rawConnStr = config.GetConnectionString("DefaultConnection")?.Trim();

        if (string.IsNullOrWhiteSpace(rawConnStr))
        {
            var defaultDbPath = Path.Combine(AppContext.BaseDirectory, "data", "hikvision-audit.db");
            return (ProviderSqlite, new SqliteConnectionStringBuilder { DataSource = defaultDbPath }.ConnectionString);
        }

        string resolvedProvider = !string.IsNullOrWhiteSpace(rawProvider)
            ? NormalizeProviderName(rawProvider)
            : InferProviderFromConnectionString(rawConnStr);

        if (string.Equals(resolvedProvider, ProviderSqlite, StringComparison.OrdinalIgnoreCase))
        {
            return (ProviderSqlite, NormalizeSqliteConnectionString(rawConnStr));
        }

        return (ProviderSqlServer, rawConnStr);
    }

    /// <summary>
    /// Configura el <see cref="DbContextOptionsBuilder"/> según el motor de base de datos seleccionado.
    /// </summary>
    public static void ConfigureDbContext(DbContextOptionsBuilder options, string provider, string connectionString)
    {
        if (string.Equals(provider, ProviderSqlite, StringComparison.OrdinalIgnoreCase))
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            if (!string.IsNullOrWhiteSpace(builder.DataSource) &&
                !string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.GetDirectoryName(builder.DataSource);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }

            options.UseSqlite(builder.ConnectionString)
                   .AddInterceptors(SqliteInterceptor);
            return;
        }

        options.UseSqlServer(connectionString);
    }

    /// <summary>
    /// Inicializa el esquema de base de datos creando tablas o aplicando migraciones según el proveedor.
    /// </summary>
    public static async Task InitializeDatabaseAsync(
        RetentionContext dbContext,
        string provider,
        CancellationToken ct = default)
    {
        if (string.Equals(provider, ProviderSqlite, StringComparison.OrdinalIgnoreCase))
        {
            await dbContext.Database.EnsureCreatedAsync(ct);
            await dbContext.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;", ct);
            return;
        }

        await dbContext.Database.MigrateAsync(ct);
    }

    /// <summary>
    /// Devuelve una etiqueta legible del estado de conexión de base de datos para la interfaz.
    /// </summary>
    public static string GetDisplayLabel(string provider, bool isDemoMode)
    {
        if (isDemoMode) return "Modo Demo (SQLite)";
        return string.Equals(provider, ProviderSqlite, StringComparison.OrdinalIgnoreCase)
            ? "SQLite Local"
            : "SQL Server Conectado";
    }

    private static IConfiguration GetCachedConfiguration()
    {
        if (_cachedConfiguration != null)
            return _cachedConfiguration;

        var builder = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true);

        var sharedLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "VideoRetentionPro",
            "appsettings.Local.json");
        if (File.Exists(sharedLocal))
        {
            builder.AddJsonFile(sharedLocal, optional: true);
        }

        builder.AddJsonFile("appsettings.Local.json", optional: true);
        _cachedConfiguration = builder.Build();

        return _cachedConfiguration;
    }

    private sealed class SqlitePragmaConnectionInterceptor : DbConnectionInterceptor
    {
        private const string PragmaSql = "PRAGMA busy_timeout=15000; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = PragmaSql;
            cmd.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = PragmaSql;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static string NormalizeProviderName(string rawProvider)
    {
        return rawProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ||
               rawProvider.Equals("SQLite", StringComparison.OrdinalIgnoreCase)
            ? ProviderSqlite
            : ProviderSqlServer;
    }

    private static string InferProviderFromConnectionString(string connectionString)
    {
        if (connectionString.Contains("Server=", StringComparison.OrdinalIgnoreCase) ||
            connectionString.Contains("Initial Catalog=", StringComparison.OrdinalIgnoreCase) ||
            connectionString.Contains("Trusted_Connection=", StringComparison.OrdinalIgnoreCase))
        {
            return ProviderSqlServer;
        }

        return ProviderSqlite;
    }

    private static string NormalizeSqliteConnectionString(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (!string.IsNullOrWhiteSpace(builder.DataSource) &&
            !string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase) &&
            !Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, builder.DataSource));
        }

        return builder.ConnectionString;
    }
}
