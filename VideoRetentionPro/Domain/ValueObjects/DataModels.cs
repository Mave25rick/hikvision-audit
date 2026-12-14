using VideoRetentionPro.Domain.Entities;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace VideoRetentionPro.Domain.ValueObjects;


public class AppSettings
{
    [JsonPropertyName("monthsBack")]
    public int MonthsBack { get; set; } = 24;

    [JsonPropertyName("targetRetentionDays")]
    public int TargetRetentionDays { get; set; } = 30;

    [JsonPropertyName("skipNoVideo")]
    public bool SkipNoVideo { get; set; } = true;

    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; set; } = 20;

    [JsonPropertyName("maxRetries")]
    public int MaxRetries { get; set; } = 3;

    // Control fino de rendimiento/estabilidad
    [JsonPropertyName("maxParallelStores")]
    public int MaxParallelStores { get; set; } = 3;

    [JsonPropertyName("interRequestDelayMs")]
    public int InterRequestDelayMs { get; set; } = 0;

    [JsonPropertyName("maxConnectionsPerServer")]
    public int MaxConnectionsPerServer { get; set; } = 2;

    [JsonPropertyName("enableNetworkMonitor")]
    public bool EnableNetworkMonitor { get; set; } = true;

    [JsonPropertyName("networkCheckIntervalSeconds")]
    public int NetworkCheckIntervalSeconds { get; set; } = 8;

    [JsonPropertyName("pingTimeoutMs")]
    public int PingTimeoutMs { get; set; } = 3000;

    // Valores por defecto para nuevos grabadores
    [JsonPropertyName("defaultNvrUsername")]
    public string DefaultNvrUsername { get; set; } = "admin";

    [JsonPropertyName("defaultNvrPort")]
    public int DefaultNvrPort { get; set; } = 80;

    // Rutas de exportación
    [JsonPropertyName("defaultExportPath")]
    public string DefaultExportPath { get; set; } = "";

    // Validación de Integridad y Continuidad
    [JsonPropertyName("analysisIntegrityMode")]
    public string AnalysisIntegrityMode { get; set; } = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.SmartContinuity;

    [JsonPropertyName("maxDeepAuditDays")]
    public int MaxDeepAuditDays { get; set; } = 60;
}


public class NvrConfig
{
    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "admin";

    [JsonPropertyName("password")]
    public string Password { get; set; } = "";

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = "http";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 80;

    /// <summary>
    /// Crea una configuración NVR a partir de una entidad de tienda.
    /// Centraliza la conversión StoreEntity → NvrConfig.
    /// </summary>
    public static NvrConfig FromStore(StoreEntity store)
    {
        return new NvrConfig
        {
            Ip = store.Ip,
            Port = store.Port,
            Username = store.Username,
            Password = store.Password,
            Protocol = store.Protocol
        };
    }
}

public class ChannelResult
{
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public int Channel { get; set; }
    public int Track { get; set; }
    public string ChannelName { get; set; } = "";
    public DateTime? FirstClip { get; set; }
    public DateTime? LastClip { get; set; }
    public int RetentionDays { get; set; }
    public double ContinuityPercentage { get; set; } = 100.0;
    public int RecordedDays { get; set; }
    public int SampledDays { get; set; }
    public string ContinuityStatus { get; set; } = VideoRetentionPro.Domain.Enums.ContinuityStatus.Unknown;
    public List<string> DetectedGaps { get; set; } = new();
    public string Method { get; set; } = "";
    public string Status { get; set; } = "";
    public string Error { get; set; } = "";
}

public class NvrUser
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    public string UserLevel { get; set; } = ""; // e.g., Administrator, Operator
    public string Priority { get; set; } = "";
    public bool AllowPlayback { get; set; } = true;
    public bool AllowLive { get; set; } = true;
    public bool AllowLogSearch { get; set; } = false;
    public string AllowedChannels { get; set; } = "*";
}

public class NvrSession
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public DateTime? LoginTime { get; set; }
    public string UserLevel { get; set; } = "";

    /// <summary>Fecha y hora de inicio formateada en la zona horaria local.</summary>
    public string FormattedLoginTime => LoginTime?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "-";
}

/// <summary>
/// Información y estado de un disco duro del NVR/DVR.
/// Se obtiene desde el endpoint ISAPI /ContentMgmt/Storage/hdd.
/// Las capacidades vienen en MB desde el dispositivo.
/// </summary>
public class HddInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string HddType { get; set; } = "";           // SATA, eSATA, NAS...
    public string Status { get; set; } = "";            // ok, unformatted, error, sleeping...
    public string Property { get; set; } = "";          // RW, RO, redundancy
    public long CapacityMb { get; set; }
    public long FreeSpaceMb { get; set; }

    /// <summary>Número de serie del disco (SMART), si el dispositivo lo expone.</summary>
    public string SerialNumber { get; set; } = "";

    /// <summary>Modelo del disco (SMART), si el dispositivo lo expone.</summary>
    public string Model { get; set; } = "";

    /// <summary>Horas de encendido del disco (SMART, atributo Power_On_Hours), si el dispositivo lo expone.</summary>
    public int? PowerOnHours { get; set; }

    // Propiedades derivadas para binding de solo lectura en la UI
    public double CapacityGb => CapacityMb > 0 ? Math.Round(CapacityMb / 1024.0, 1) : 0;
    public double FreeSpaceGb => FreeSpaceMb > 0 ? Math.Round(FreeSpaceMb / 1024.0, 1) : 0;
    public double UsedPercent => CapacityMb > 0
        ? Math.Round((CapacityMb - FreeSpaceMb) * 100.0 / CapacityMb, 1)
        : 0;

    /// <summary>Días de uso derivados de las horas de encendido (SMART).</summary>
    public int? UsageDays => PowerOnHours.HasValue ? PowerOnHours.Value / 24 : (int?)null;

    /// <summary>Texto para la UI: días de uso o "N/D" si el modelo no lo reporta.</summary>
    public string UsageDaysDisplay => UsageDays.HasValue ? $"{UsageDays.Value} días" : "N/D";

    /// <summary>Traduce el estado técnico a una etiqueta legible en español.</summary>
    public string StatusDisplay => Status.ToLowerInvariant() switch
    {
        "ok" or "normal" => "OK",
        "unformatted" => "Sin formatear",
        "formatting" => "Formateando",
        "error" or "abnormal" => "Error",
        "sleeping" or "idle" or "standby" => "En reposo",
        "" => "Desconocido",
        _ => Status
    };
}

/// <summary>
/// Información de identidad del grabador (NVR/DVR), obtenida de /ISAPI/System/deviceInfo.
/// </summary>
public class NvrDeviceInfo
{
    public string SerialNumber { get; set; } = "";
    public string Model { get; set; } = "";
    public string FirmwareVersion { get; set; } = "";
    public string MacAddress { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public string HardwareVersion { get; set; } = "";
}

/// <summary>
/// Descriptor de una cámara/canal descubierto en el grabador. Combina lo obtenido de
/// InputProxy (cámaras IP) y de Video/inputs/channels (analógicas).
/// </summary>
public class CameraDescriptor
{
    public int ChannelNumber { get; set; }
    public string Name { get; set; } = "";
    public string CameraType { get; set; } = "Unknown";   // IP, Analog, Unknown
    public string Model { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public string FirmwareVersion { get; set; } = "";

    /// <summary>Si la cámara está transmitiendo ahora (estado en línea reportado por el NVR).</summary>
    public bool IsOnline { get; set; } = true;
}
