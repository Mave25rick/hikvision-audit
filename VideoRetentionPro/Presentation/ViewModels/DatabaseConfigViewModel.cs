using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del asistente de configuración y prueba de conexión para SQLite embebido o SQL Server.
/// </summary>
public partial class DatabaseConfigViewModel : ObservableObject
{
    private readonly IDialogService _dialogService;
    private readonly ILogger<DatabaseConfigViewModel> _logger;

    [ObservableProperty]
    private bool _isSqliteProvider = true;

    [ObservableProperty]
    private bool _isSqlServerProvider;

    [ObservableProperty]
    private string _sqliteFilePath = "data/hikvision-audit.db";

    [ObservableProperty]
    private string _server = "localhost";

    [ObservableProperty]
    private string _database = "VideoRetentionDb";

    [ObservableProperty]
    private bool _isWindowsAuth = true;

    [ObservableProperty]
    private bool _isSqlAuth;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _trustServerCertificate = true;

    [ObservableProperty]
    private string _statusMessage = "Seleccione el motor de base de datos y pruebe la conexión.";

    [ObservableProperty]
    private bool _canSave;

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    private bool _showCancel = true;

    public bool DialogResult { get; private set; }
    public Action? CloseAction { get; set; }

    public DatabaseConfigViewModel(
        IDialogService dialogService,
        ILogger<DatabaseConfigViewModel> logger,
        bool showCancel = true)
    {
        _dialogService = dialogService;
        _logger = logger;
        _showCancel = showCancel;

        LoadCurrentSettings();
    }

    partial void OnIsSqliteProviderChanged(bool value)
    {
        if (value && IsSqlServerProvider)
        {
            IsSqlServerProvider = false;
        }
        else if (!value && !IsSqlServerProvider)
        {
            IsSqlServerProvider = true;
        }
        CanSave = false;
    }

    partial void OnIsSqlServerProviderChanged(bool value)
    {
        if (value && IsSqliteProvider)
        {
            IsSqliteProvider = false;
        }
        else if (!value && !IsSqliteProvider)
        {
            IsSqliteProvider = true;
        }
        CanSave = false;
    }

    partial void OnSqliteFilePathChanged(string value) => CanSave = false;

    partial void OnIsWindowsAuthChanged(bool value)
    {
        if (value && IsSqlAuth)
        {
            IsSqlAuth = false;
        }
        else if (!value && !IsSqlAuth)
        {
            IsSqlAuth = true;
        }
        CanSave = false;
    }

    partial void OnIsSqlAuthChanged(bool value)
    {
        if (value && IsWindowsAuth)
        {
            IsWindowsAuth = false;
        }
        else if (!value && !IsWindowsAuth)
        {
            IsWindowsAuth = true;
        }
        CanSave = false;
    }

    partial void OnServerChanged(string value) => CanSave = false;
    partial void OnDatabaseChanged(string value) => CanSave = false;
    partial void OnUsernameChanged(string value) => CanSave = false;
    partial void OnPasswordChanged(string value) => CanSave = false;
    partial void OnTrustServerCertificateChanged(bool value) => CanSave = false;

    /// <summary>
    /// Obtiene la cadena de conexión activa desde los archivos de configuración.
    /// </summary>
    public static string? ReadConnectionStringFromConfig()
    {
        var (_, connStr) = DatabaseConfiguration.ResolveSettings();
        return connStr;
    }

    private void LoadCurrentSettings()
    {
        try
        {
            var (provider, connStr) = DatabaseConfiguration.ResolveSettings();
            if (string.Equals(provider, DatabaseConfiguration.ProviderSqlite, StringComparison.OrdinalIgnoreCase))
            {
                IsSqliteProvider = true;
                IsSqlServerProvider = false;
                var sqliteBuilder = new SqliteConnectionStringBuilder(connStr);
                SqliteFilePath = string.IsNullOrWhiteSpace(sqliteBuilder.DataSource)
                    ? "data/hikvision-audit.db"
                    : sqliteBuilder.DataSource;
                return;
            }

            IsSqliteProvider = false;
            IsSqlServerProvider = true;

            var builder = new SqlConnectionStringBuilder(connStr);
            Server = builder.DataSource;
            Database = builder.InitialCatalog;
            IsWindowsAuth = builder.IntegratedSecurity;
            IsSqlAuth = !builder.IntegratedSecurity;
            Username = builder.UserID;
            Password = builder.Password;
            TrustServerCertificate = builder.TrustServerCertificate;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo interpretar la cadena de conexión actual");
        }
    }

    /// <summary>
    /// Construye la cadena de conexión correspondiente al proveedor seleccionado.
    /// </summary>
    public string BuildConnectionString()
    {
        if (IsSqliteProvider)
        {
            var rawPath = string.IsNullOrWhiteSpace(SqliteFilePath) ? "data/hikvision-audit.db" : SqliteFilePath.Trim();
            var fullPath = Path.IsPathRooted(rawPath)
                ? rawPath
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, rawPath));

            return new SqliteConnectionStringBuilder
            {
                DataSource = fullPath
            }.ConnectionString;
        }

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Server.Trim(),
            InitialCatalog = Database.Trim(),
            IntegratedSecurity = IsWindowsAuth,
            TrustServerCertificate = TrustServerCertificate,
            ConnectTimeout = 15
        };

        if (IsSqlAuth)
        {
            builder.UserID = Username.Trim();
            builder.Password = Password;
        }

        return builder.ConnectionString;
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsSqliteProvider)
        {
            if (string.IsNullOrWhiteSpace(SqliteFilePath))
            {
                StatusMessage = "Ingrese la ruta del archivo SQLite.";
                return;
            }

            IsTesting = true;
            StatusMessage = "Verificando acceso a la base de datos SQLite local...";

            try
            {
                var connStr = BuildConnectionString();
                var builder = new SqliteConnectionStringBuilder(connStr);
                var dir = Path.GetDirectoryName(builder.DataSource);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using var sqliteConn = new SqliteConnection(connStr);
                await sqliteConn.OpenAsync();
                CanSave = true;
                StatusMessage = "Base de datos SQLite verificada correctamente.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al verificar archivo SQLite");
                CanSave = false;
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsTesting = false;
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(Server))
        {
            StatusMessage = "Ingrese el nombre del servidor.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Database))
        {
            StatusMessage = "Ingrese el nombre de la base de datos.";
            return;
        }

        if (IsSqlAuth && string.IsNullOrWhiteSpace(Username))
        {
            StatusMessage = "Ingrese el usuario para autenticación SQL.";
            return;
        }

        IsTesting = true;
        StatusMessage = "Probando conexión con SQL Server...";

        try
        {
            var connStr = BuildConnectionString();
            using var connection = new SqlConnection(connStr);
            await connection.OpenAsync();

            CanSave = true;
            StatusMessage = "Conexión exitosa. Puede guardar la configuración.";
        }
        catch (SqlException ex) when (ex.Number == 4060)
        {
            CanSave = true;
            StatusMessage = "Servidor alcanzable. La base de datos se creará automáticamente.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al probar conexión");
            CanSave = false;
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            var provider = IsSqliteProvider ? DatabaseConfiguration.ProviderSqlite : DatabaseConfiguration.ProviderSqlServer;
            var connStr = BuildConnectionString();
            SaveConnectionStringToAppSettings(provider, connStr);
            RetentionContext.ResetConfiguration();

            DialogResult = true;
            _dialogService.ShowMessage("Configuración de base de datos guardada exitosamente.", "Guardado");
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al guardar configuración de base de datos");
            _dialogService.ShowError($"Error al guardar: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        DialogResult = false;
        CloseAction?.Invoke();
    }

    private static void SaveConnectionStringToAppSettings(string provider, string connectionString)
    {
        var localSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
        var defaultSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var targetPath = File.Exists(localSettingsPath) ? localSettingsPath : defaultSettingsPath;

        JsonObject root;
        if (File.Exists(targetPath))
        {
            var json = File.ReadAllText(targetPath);
            root = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        var dbNode = root["Database"]?.AsObject() ?? new JsonObject();
        dbNode["Provider"] = provider;
        root["Database"] = dbNode;

        var connStrings = root["ConnectionStrings"]?.AsObject() ?? new JsonObject();
        connStrings["DefaultConnection"] = connectionString;
        root["ConnectionStrings"] = connStrings;

        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(targetPath, root.ToJsonString(options));
    }
}
