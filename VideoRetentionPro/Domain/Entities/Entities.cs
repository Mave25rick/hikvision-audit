using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace VideoRetentionPro.Domain.Entities;

[Table("Stores")]
public class StoreEntity
{
    [Key]
    public string Id { get; set; } = string.Empty;

    [Required]
    public string Name { get; set; } = string.Empty;

    // Grupo al que pertenece esta tienda (opcional)
    public int? GroupId { get; set; }

    [ForeignKey(nameof(GroupId))]
    public StoreGroupEntity? Group { get; set; }

    /// <summary>Tipo de grabador: NVR, DVR, etc.</summary>
    public string DeviceType { get; set; } = "NVR";

    [Required]
    public string Ip { get; set; } = string.Empty;

    [Required]
    public string Username { get; set; } = string.Empty;

    [Required]
    [JsonIgnore]
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    public string Password { get; set; } = string.Empty;

    public string Protocol { get; set; } = "http";
    public int Port { get; set; } = 80;

    public bool Enabled { get; set; } = true;
    
    // New fields for Keep-Alive feature
    public bool IsOnline { get; set; }
    public DateTime? LastOnlineCheck { get; set; }
    public int? ActiveSessionCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Navigation properties
    public ICollection<AnalysisRunEntity> AnalysisRuns { get; set; } = new List<AnalysisRunEntity>();
}

[Table("AnalysisRuns")]
public class AnalysisRunEntity
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    
    // Estado técnico del análisis
    public string Status { get; set; } = "Completed";
    // Valores: "Completed", "Failed", "InProgress", "PartiallyCompleted"
    
    // Estado de validación para el sistema de reportes
    public string ValidationStatus { get; set; } = "PENDIENTE_REVISION";
    // Valores: "PENDIENTE_REVISION", "APROBADA", "RECHAZADA"
    
    // Tipo de análisis
    public string AnalysisType { get; set; } = "AUTOMATIC";
    // Valores: "AUTOMATIC", "MANUAL", "HYBRID"
    
    // Información de aprobación
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public string? RejectionReason { get; set; }
    
    // Información de edición manual
    public bool IsManuallyEdited { get; set; } = false;
    public DateTime? ManualEditedAt { get; set; }
    public string? ManualEditedBy { get; set; }
    public string? ManualEditReason { get; set; }
    
    // Relación con histórico consolidado
    public int? ConsolidatedReportId { get; set; }
    
    [ForeignKey(nameof(ConsolidatedReportId))]
    public ConsolidatedReportEntity? ConsolidatedReport { get; set; }

    // Summary statistics
    public int TotalChannels { get; set; }
    public int ValidChannels { get; set; }
    public double AvgRetentionDays { get; set; }

    // Métricas de integridad y modo de análisis
    public string? IntegrityMode { get; set; }
    public double? AvgContinuityPercentage { get; set; }

    public ICollection<ChannelResultEntity> ChannelResults { get; set; } = new List<ChannelResultEntity>();
}

[Table("ChannelResults")]
public class ChannelResultEntity
{
    [Key]
    public int Id { get; set; }

    public int AnalysisRunId { get; set; }

    [ForeignKey(nameof(AnalysisRunId))]
    public AnalysisRunEntity AnalysisRun { get; set; } = null!;

    public int ChannelNumber { get; set; }
    public int TrackId { get; set; }
    
    // Nombre de la cámara
    public string? ChannelName { get; set; }
    
    public DateTime? FirstClipDate { get; set; }
    public DateTime? LastClipDate { get; set; }
    public int RetentionDays { get; set; }
    
    // Métricas de integridad y continuidad
    public double? ContinuityPercentage { get; set; }
    public int? RecordedDays { get; set; }
    public string? ContinuityStatus { get; set; }
    public string? DetectedGapsSummary { get; set; }

    public string Status { get; set; } = string.Empty; // OK, NO VIDEO, ERROR
    public string MethodUsed { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    
    // Indicador de aprobación individual para reportes
    public bool IsApproved { get; set; } = true;

    // Indicador de entrada manual
    public bool IsManuallyEntered { get; set; } = false;
}

/// <summary>
/// Inventario del grabador (NVR/DVR) de una tienda. Se descubre por escaneo pero
/// persiste: si el equipo está caído en un escaneo posterior, la fila se conserva con
/// sus últimos datos conocidos (IsCurrentlyDetected = false). Un cambio de número de
/// serie retira la fila anterior y crea una nueva, preservando el historial.
/// </summary>
[Table("NvrDevices")]
public class NvrDeviceEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    public string SerialNumber { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;
    public string MacAddress { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public string HardwareVersion { get; set; } = string.Empty;

    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public bool IsCurrentlyDetected { get; set; } = true;
    public bool IsRetired { get; set; } = false;

    public string? Notes { get; set; }
}

/// <summary>
/// Inventario de una cámara/canal de una tienda. Soporta cámaras IP (con IP/modelo/serial)
/// y analógicas (solo canal/nombre). Persiste igual que el grabador: un reemplazo de cámara
/// (serial distinto en el mismo canal) retira la anterior y registra la nueva.
/// </summary>
[Table("CameraInventory")]
public class CameraInventoryEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    public int ChannelNumber { get; set; }
    public string ChannelName { get; set; } = string.Empty;
    public string CameraType { get; set; } = "Unknown";   // IP, Analog, Unknown
    public string Model { get; set; } = string.Empty;
    public string SerialNumber { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;

    /// <summary>Estado en línea reportado en el último escaneo (para cámaras IP).</summary>
    public bool IsOnline { get; set; } = true;

    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public bool IsCurrentlyDetected { get; set; } = true;
    public bool IsRetired { get; set; } = false;

    public string? Notes { get; set; }
}

/// <summary>
/// Inventario de un disco duro de una tienda. Persiste con la misma lógica: un disco
/// reemplazado (serial distinto en el mismo slot) retira el anterior y registra el nuevo.
/// </summary>
[Table("DiskInventory")]
public class DiskInventoryEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    public string SlotId { get; set; } = string.Empty;   // id del disco en el NVR
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string SerialNumber { get; set; } = string.Empty;
    public string HddType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long CapacityMb { get; set; }
    public int? PowerOnHours { get; set; }

    public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public bool IsCurrentlyDetected { get; set; } = true;
    public bool IsRetired { get; set; } = false;

    public string? Notes { get; set; }
}

/// <summary>
/// Entidad para históricos consolidados de reportes
/// </summary>
[Table("ConsolidatedReports")]
public class ConsolidatedReportEntity
{
    [Key]
    public int Id { get; set; }
    
    [Required]
    public string Name { get; set; } = string.Empty;
    // Ejemplo: "Histórico Quincenal Feb 1-15, 2026"
    
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? CreatedBy { get; set; }
    public string? Notes { get; set; }
    
    // Estadísticas del consolidado
    public int TotalStores { get; set; }
    public int TotalChannels { get; set; }
    public double AvgRetentionDays { get; set; }
    
    // Relación con análisis individuales
    public ICollection<AnalysisRunEntity> AnalysisRuns { get; set; } = new List<AnalysisRunEntity>();
}

/// <summary>
/// Grupo lógico de tiendas/grabadores. Permite agrupar tiendas por zona,
/// región o cualquier criterio para facilitar la selección al escanear.
/// </summary>
[Table("StoreGroups")]
public class StoreGroupEntity
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ICollection<StoreEntity> Stores { get; set; } = new List<StoreEntity>();
}
