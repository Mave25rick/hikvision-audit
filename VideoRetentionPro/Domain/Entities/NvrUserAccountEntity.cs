using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace VideoRetentionPro.Domain.Entities;

/// <summary>
/// Representa una cuenta de usuario aprovisionada o detectada en un grabador (NVR/DVR).
/// Permite auditar qué cuentas existen en cada sucursal, qué canales tienen asignados
/// y si fueron creadas legítimamente o detectadas como sospechosas/clandestinas.
/// </summary>
[Table("NvrUserAccounts")]
public class NvrUserAccountEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    public string StoreId { get; set; } = string.Empty;

    [ForeignKey(nameof(StoreId))]
    public StoreEntity Store { get; set; } = null!;

    /// <summary>ID asignado internamente por el NVR (ej. 1, 2, 3).</summary>
    public int NvrUserId { get; set; }

    [Required]
    [MaxLength(100)]
    public string UserName { get; set; } = string.Empty;

    /// <summary>Nivel de acceso: Administrator, Operator, User.</summary>
    [MaxLength(50)]
    public string UserLevel { get; set; } = "Operator";

    /// <summary>Prioridad en el NVR: high, normal, low.</summary>
    [MaxLength(20)]
    public string Priority { get; set; } = "normal";

    /// <summary>
    /// Lista serializada de canales permitidos (ej. "1,2,5,6" o "*" para todas).
    /// </summary>
    public string AllowedChannels { get; set; } = "*";

    /// <summary>Permisos específicos (ej. Playback=True, Live=True, LogSearch=False).</summary>
    public bool AllowPlayback { get; set; } = true;
    public bool AllowLive { get; set; } = true;
    public bool AllowLogSearch { get; set; } = false;

    // Auditoría y trazabilidad
    public DateTime FirstDetectedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    /// <summary>Fecha y hora de creación reportada en el log del NVR (si está disponible).</summary>
    public DateTime? CreatedAtOnDevice { get; set; }

    /// <summary>Usuario del NVR que creó esta cuenta (ej. "admin").</summary>
    [MaxLength(100)]
    public string? CreatedByDeviceUser { get; set; }

    /// <summary>Dirección IP desde la que se conectó el creador según el log del NVR.</summary>
    [MaxLength(50)]
    public string? CreatedFromIp { get; set; }

    /// <summary>Indica si la cuenta fue creada/autorizada desde el software central.</summary>
    public bool IsAuthorized { get; set; } = true;

    /// <summary>Indica si el usuario ya no existe en el grabador (fue borrado).</summary>
    public bool IsRetired { get; set; } = false;

    public string? Notes { get; set; }
}
