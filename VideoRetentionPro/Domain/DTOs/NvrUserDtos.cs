using System;
using System.Collections.Generic;

namespace VideoRetentionPro.Domain.DTOs;

/// <summary>
/// Permiso asignado a un canal específico del grabador.
/// </summary>
public class ChannelPermissionDto
{
    public int ChannelNumber { get; set; }
    public string ChannelName { get; set; } = string.Empty;
    public bool AllowLive { get; set; } = true;
    public bool AllowPlayback { get; set; } = true;
}

/// <summary>
/// Petición para crear o actualizar un usuario en uno o varios grabadores.
/// </summary>
public class CreateNvrUserRequest
{
    /// <summary>Lista de IDs de tiendas destino donde se aprovisionará la cuenta.</summary>
    public List<string> TargetStoreIds { get; set; } = new();

    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>Administrator, Operator, User</summary>
    public string UserLevel { get; set; } = "Operator";

    public string Priority { get; set; } = "normal";

    public bool AllowPlayback { get; set; } = true;
    public bool AllowLive { get; set; } = true;
    public bool AllowLogSearch { get; set; } = false;

    /// <summary>Permisos específicos por cámara (si aplica al rol Operator/User).</summary>
    public List<ChannelPermissionDto> ChannelPermissions { get; set; } = new();

    public string? Notes { get; set; }
}

/// <summary>
/// Petición para eliminar un usuario en una o múltiples tiendas.
/// </summary>
public class BulkDeleteUsersRequest
{
    /// <summary>Pares de (StoreId, UserName) a eliminar.</summary>
    public List<(string StoreId, string UserName)> Targets { get; set; } = new();

    public string? Reason { get; set; }
}

/// <summary>
/// Resultado consolidado de una operación masiva de aprovisionamiento o borrado.
/// </summary>
public class BulkOperationResult
{
    public int TotalTargeted { get; set; }
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }

    public List<string> Messages { get; set; } = new();
    public List<(string StoreName, string UserName, bool Success, string Message)> Details { get; set; } = new();
}

/// <summary>
/// Evento de seguridad extraído de los logs del NVR.
/// </summary>
public class SecurityLogEventDto
{
    public string MajorType { get; set; } = string.Empty;
    public string MinorType { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string RemoteIp { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string FormattedTimestamp => Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
}

/// <summary>
/// Permisos consolidados de un usuario extraídos de /ISAPI/Security/userPermission.
/// </summary>
public class NvrUserPermissionDto
{
    public string UserId { get; set; } = string.Empty;
    public string UserType { get; set; } = string.Empty;
    public bool AllowLive { get; set; } = true;
    public bool AllowPlayback { get; set; } = true;
    public bool AllowLogSearch { get; set; } = false;
    public string AllowedChannels { get; set; } = "*";
}
