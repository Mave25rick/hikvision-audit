using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Application.NvrStatus;
using VideoRetentionPro.Application.Stores;
using VideoRetentionPro.Application.Reports;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Domain.Entities;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace VideoRetentionPro.Application.Configuration;

/// <summary>
/// Gestiona la configuración de la aplicación con capacidad de recarga dinámica.
/// Permite actualizar AppSettings en tiempo real sin reiniciar la aplicación.
/// </summary>
public class AppSettingsManager
{
    private readonly ILogger<AppSettingsManager> _logger;
    private readonly string _configFilePath = Path.Combine(AppContext.BaseDirectory, "analysis-config.json");
    private readonly AppSettings _appSettingsInstance;
    private readonly object _lock = new object();

    /// <summary>
    /// Evento disparado cuando la configuración se actualiza.
    /// Los servicios pueden suscribirse para recibir notificaciones de cambios.
    /// </summary>
    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettingsManager(AppSettings appSettings, ILogger<AppSettingsManager> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _appSettingsInstance = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        
        try
        {
            _logger.LogInformation("Inicializando AppSettingsManager...");
            
            // Intentar cargar configuración inicial desde archivo
            var initialSettings = LoadSettingsFromFile();
            if (initialSettings != null)
            {
                CopySettingsTo(_appSettingsInstance, initialSettings);
                _logger.LogInformation("Configuración cargada desde archivo exitosamente");
            }
            else
            {
                _logger.LogInformation("No se encontró archivo de configuración, usando valores por defecto");
            }
        }
        catch (Exception ex)
        {
            // NO lanzar excepción, solo registrar el error
            // La aplicación debe funcionar con los valores por defecto
            _logger.LogWarning(ex, "Error al cargar configuración inicial, usando valores por defecto");
        }
    }

    /// <summary>
    /// Obtiene la configuración actual de forma segura para hilos.
    /// </summary>
    public AppSettings CurrentSettings
    {
        get
        {
            lock (_lock)
            {
                return _appSettingsInstance;
            }
        }
    }

    /// <summary>
    /// Recarga la configuración desde el archivo JSON y notifica a los suscriptores.
    /// </summary>
    /// <returns>True si la recarga fue exitosa, false en caso contrario</returns>
    public bool ReloadSettings()
    {
        try
        {
            var newSettings = LoadSettingsFromFile();
            if (newSettings == null)
            {
                _logger.LogWarning("No se pudo recargar la configuración desde el archivo");
                return false;
            }

            lock (_lock)
            {
                var hasChanges = HasSettingsChanged(_appSettingsInstance, newSettings);
                
                // Actualizar la instancia Singleton en lugar de crear una nueva
                CopySettingsTo(_appSettingsInstance, newSettings);

                if (hasChanges)
                {
                    _logger.LogInformation("Configuración recargada exitosamente. Notificando cambios...");
                    _logger.LogInformation("  MonthsBack: {MonthsBack}, TimeoutSeconds: {Timeout}, MaxParallelStores: {Parallel}",
                        _appSettingsInstance.MonthsBack, _appSettingsInstance.TimeoutSeconds, _appSettingsInstance.MaxParallelStores);
                    
                    OnSettingsChanged(_appSettingsInstance);
                }
                else
                {
                    _logger.LogDebug("Configuración recargada, sin cambios detectados");
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al recargar la configuración");
            return false;
        }
    }

    /// <summary>
    /// Copia los valores de un AppSettings a otro usando reflexión.
    /// Esto actualiza la instancia existente en lugar de reemplazarla.
    /// </summary>
    private void CopySettingsTo(AppSettings target, AppSettings source)
    {
        target.MonthsBack = source.MonthsBack;
        target.TargetRetentionDays = source.TargetRetentionDays;
        target.SkipNoVideo = source.SkipNoVideo;
        target.TimeoutSeconds = source.TimeoutSeconds;
        target.MaxRetries = source.MaxRetries;
        target.MaxParallelStores = source.MaxParallelStores;
        target.InterRequestDelayMs = source.InterRequestDelayMs;
        target.MaxConnectionsPerServer = source.MaxConnectionsPerServer;
        target.EnableNetworkMonitor = source.EnableNetworkMonitor;
        target.NetworkCheckIntervalSeconds = source.NetworkCheckIntervalSeconds;
        target.PingTimeoutMs = source.PingTimeoutMs;
        target.DefaultNvrUsername = source.DefaultNvrUsername;
        target.DefaultNvrPort = source.DefaultNvrPort;
        target.DefaultExportPath = source.DefaultExportPath;
        target.AnalysisIntegrityMode = source.AnalysisIntegrityMode;
        target.MaxDeepAuditDays = source.MaxDeepAuditDays;
    }

    /// <summary>
    /// Carga la configuración desde el archivo JSON.
    /// </summary>
    private AppSettings? LoadSettingsFromFile()
    {
        try
        {
            if (!File.Exists(_configFilePath))
            {
                _logger.LogWarning("Archivo de configuración '{ConfigFile}' no encontrado", _configFilePath);
                return null;
            }

            var json = File.ReadAllText(_configFilePath);
            var config = JsonSerializer.Deserialize<ConfigWrapper>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                AllowTrailingCommas = true,
                ReadCommentHandling = JsonCommentHandling.Skip
            });

            if (config?.Settings == null)
            {
                _logger.LogWarning("El archivo de configuración no contiene settings válidos");
                return null;
            }

            _logger.LogDebug("Settings cargados desde archivo: MonthsBack={MonthsBack}, TimeoutSeconds={Timeout}, MaxParallelStores={Parallel}, Mode={Mode}, MaxDeepAuditDays={Days}",
                config.Settings.MonthsBack, config.Settings.TimeoutSeconds, config.Settings.MaxParallelStores, config.Settings.AnalysisIntegrityMode, config.Settings.MaxDeepAuditDays);

            return config.Settings;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al leer el archivo de configuración");
            return null;
        }
    }

    /// <summary>
    /// Compara dos instancias de AppSettings para detectar cambios.
    /// </summary>
    private bool HasSettingsChanged(AppSettings oldSettings, AppSettings newSettings)
    {
        return oldSettings.MonthsBack != newSettings.MonthsBack ||
               oldSettings.TargetRetentionDays != newSettings.TargetRetentionDays ||
               oldSettings.TimeoutSeconds != newSettings.TimeoutSeconds ||
               oldSettings.MaxRetries != newSettings.MaxRetries ||
               oldSettings.SkipNoVideo != newSettings.SkipNoVideo ||
               oldSettings.MaxParallelStores != newSettings.MaxParallelStores ||
               oldSettings.InterRequestDelayMs != newSettings.InterRequestDelayMs ||
               oldSettings.MaxConnectionsPerServer != newSettings.MaxConnectionsPerServer ||
               oldSettings.EnableNetworkMonitor != newSettings.EnableNetworkMonitor ||
               oldSettings.NetworkCheckIntervalSeconds != newSettings.NetworkCheckIntervalSeconds ||
               oldSettings.PingTimeoutMs != newSettings.PingTimeoutMs ||
               oldSettings.DefaultNvrUsername != newSettings.DefaultNvrUsername ||
               oldSettings.DefaultNvrPort != newSettings.DefaultNvrPort ||
               oldSettings.DefaultExportPath != newSettings.DefaultExportPath ||
               oldSettings.AnalysisIntegrityMode != newSettings.AnalysisIntegrityMode ||
               oldSettings.MaxDeepAuditDays != newSettings.MaxDeepAuditDays;
    }

    /// <summary>
    /// Dispara el evento de cambio de configuración.
    /// </summary>
    protected virtual void OnSettingsChanged(AppSettings newSettings)
    {
        SettingsChanged?.Invoke(this, newSettings);
    }

    /// <summary>
    /// Guarda la configuración actual al archivo JSON.
    /// </summary>
    public bool SaveSettings(AppSettings settings)
    {
        try
        {
            lock (_lock)
            {
                // Actualizar la instancia actual
                CopySettingsTo(_appSettingsInstance, settings);

                // Crear el objeto de configuración completo
                var config = new ConfigWrapper
                {
                    Settings = settings
                };

                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                };

                var json = JsonSerializer.Serialize(config, options);
                var configDir = Path.GetDirectoryName(_configFilePath);
                if (!string.IsNullOrWhiteSpace(configDir))
                {
                    Directory.CreateDirectory(configDir);
                }
                var tempConfigPath = _configFilePath + ".tmp";
                File.WriteAllText(tempConfigPath, json);
                File.Move(tempConfigPath, _configFilePath, overwrite: true);

#if DEBUG
                // Sincronizar en el proyecto raíz únicamente en compilaciones de desarrollo
                try
                {
                    var devCandidates = new[]
                    {
                        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "analysis-config.json")),
                        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "analysis-config.json")),
                        Path.Combine(Directory.GetCurrentDirectory(), "analysis-config.json")
                    };

                    foreach (var devPath in devCandidates)
                    {
                        if (File.Exists(devPath) && !string.Equals(devPath, _configFilePath, StringComparison.OrdinalIgnoreCase))
                        {
                            var devTemp = devPath + ".tmp";
                            File.WriteAllText(devTemp, json);
                            File.Move(devTemp, devPath, overwrite: true);
                            _logger.LogDebug("Archivo de configuración de proyecto sincronizado en: {DevPath}", devPath);
                            break;
                        }
                    }
                }
                catch
                {
                    // No interrumpir si no se puede sincronizar en desarrollo
                }
#endif

                _logger.LogInformation("Configuración guardada exitosamente en '{ConfigFile}'", _configFilePath);
                
                // Notificar cambios
                OnSettingsChanged(_appSettingsInstance);
                
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al guardar la configuración");
            return false;
        }
    }

    /// <summary>
    /// Clase contenedora interna para la estructura del JSON de configuración.
    /// </summary>
    private class ConfigWrapper
    {
        [System.Text.Json.Serialization.JsonPropertyName("settings")]
        public AppSettings Settings { get; set; } = new();
    }
}
