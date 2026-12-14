using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace VideoRetentionPro.Domain.Entities;

/// <summary>
/// Registra cada sesión de usuario conectada a un grabador NVR/DVR.
/// Permite mantener un historial inmutable y auditable de accesos,
/// inmune a la sobrescritura del buffer del NVR o al borrado físico de cuentas.
/// </summary>
[Table("NvrUserSessionHistory")]
public class NvrUserSessionHistoryEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    [Required]
    [MaxLength(100)]
    public string UserName { get; set; } = string.Empty;

    [MaxLength(50)]
    public string UserLevel { get; set; } = "Operator";

    [MaxLength(50)]
    public string RemoteIp { get; set; } = string.Empty;

    /// <summary>Fecha y hora de inicio de sesión reportada por el NVR (UTC).</summary>
    public DateTime LoginTime { get; set; } = DateTime.UtcNow;

    /// <summary>Fecha y hora de desconexión (UTC). Nulo mientras la sesión continúe abierta.</summary>
    public DateTime? LogoutTime { get; set; }

    /// <summary>Último ciclo de comprobación donde se verificó que la sesión seguía activa (UTC).</summary>
    public DateTime LastHeartbeatAt { get; set; } = DateTime.UtcNow;

    /// <summary>Duración acumulada de la conexión en minutos.</summary>
    public int? DurationMinutes { get; set; }

    /// <summary>Indica si el usuario se encuentra conectado en este momento.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Origen de captura: MonitorService, PreDeleteSnapshot, ManualAudit.
    /// </summary>
    [MaxLength(50)]
    public string CaptureSource { get; set; } = "MonitorService";

    /// <summary>Momento en que se registró por primera vez en la base de datos central (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
