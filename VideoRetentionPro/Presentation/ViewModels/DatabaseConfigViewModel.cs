using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Presentation.Services;

namespace VideoRetentionPro.Presentation.ViewModels;

/// <summary>
/// ViewModel del asistente de configuración y prueba de conexión a la instancia de Microsoft SQL Server.
/// </summary>
public partial class DatabaseConfigViewModel : ObservableObject
{
    private readonly IDialogService _dialogService;
    private readonly ILogger<DatabaseConfigViewModel> _logger;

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
    private string _statusMessage = "Ingrese los datos de conexión y pruebe la conexión.";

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

    public static string? ReadConnectionStringFromConfig()
    {
        var appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(appSettingsPath)) return null;

        try
        {
            var json = File.ReadAllText(appSettingsPath);
            var root = JsonNode.Parse(json)?.AsObject();
            return root?["ConnectionStrings"]?["DefaultConnection"]?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private void LoadCurrentSettings()
    {
        try
        {
            var connStr = ReadConnectionStringFromConfig();
            if (string.IsNullOrWhiteSpace(connStr)) return;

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
            _logger.LogWarning(ex, "No se pudo parsear connection string actual");
        }
    }

    public string BuildConnectionString()
    {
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
            // Base de datos no existe aún (EF Core la creará)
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
            var connStr = BuildConnectionString();
            SaveConnectionStringToAppSettings(connStr);

            DialogResult = true;
            _dialogService.ShowMessage("Configuración de base de datos guardada exitosamente.", "Guardado");
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al guardar connection string");
            _dialogService.ShowError($"Error al guardar: {ex.Message}", "Error");
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        DialogResult = false;
        CloseAction?.Invoke();
    }

    private void SaveConnectionStringToAppSettings(string connectionString)
    {
        var appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        JsonObject root;

        if (File.Exists(appSettingsPath))
        {
            var json = File.ReadAllText(appSettingsPath);
            root = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        var connStrings = root["ConnectionStrings"]?.AsObject() ?? new JsonObject();
        connStrings["DefaultConnection"] = connectionString;
        root["ConnectionStrings"] = connStrings;

        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(appSettingsPath, root.ToJsonString(options));
    }
}
