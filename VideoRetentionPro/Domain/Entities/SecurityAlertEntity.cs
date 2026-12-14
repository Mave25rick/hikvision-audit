using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace VideoRetentionPro.Domain.Entities;

/// <summary>
/// Representa una alerta de seguridad generada por el motor de auditoría (ej. usuario no autorizado,
/// acceso fuera de horario, cambio sospechoso de privilegios).
/// </summary>
[Table("SecurityAlerts")]
public class SecurityAlertEntity
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    /// <summary>Tipo de alerta: UNAUTHORIZED_USER, SUSPICIOUS_LOGIN, PERMISSION_CHANGED, etc.</summary>
    [Required]
    [MaxLength(50)]
    public string AlertType { get; set; } = "UNAUTHORIZED_USER";

    /// <summary>Severidad: CRITICAL, WARNING, INFO.</summary>
    [Required]
    [MaxLength(20)]
    public string Severity { get; set; } = "WARNING";

    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public DateTime DetectedAt { get; set; } = DateTime.UtcNow;

    public bool IsResolved { get; set; } = false;

    [MaxLength(100)]
    public string? ResolvedBy { get; set; }

    public DateTime? ResolvedAt { get; set; }

    public string? ResolutionNotes { get; set; }
}
