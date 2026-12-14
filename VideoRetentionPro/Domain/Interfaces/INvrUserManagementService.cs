using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Servicio de aplicación para la gobernanza de usuarios, aprovisionamiento masivo,
/// borrado seguro y detección de anomalías de seguridad en grabadores NVR.
/// </summary>
public interface INvrUserManagementService
{
    /// <summary>
    /// Obtiene la lista consolidada de cuentas de usuarios de todos los grabadores registrados en base de datos.
    /// </summary>
    Task<List<NvrUserAccountEntity>> GetAllUsersAsync(string? storeIdFilter = null, bool includeRetired = false, CancellationToken ct = default);

    /// <summary>
    /// Obtiene las alertas de seguridad activas o resueltas.
    /// </summary>
    Task<List<SecurityAlertEntity>> GetSecurityAlertsAsync(bool onlyUnresolved = true, CancellationToken ct = default);

    /// <summary>
    /// Resuelve una alerta de seguridad existente.
    /// </summary>
    Task<bool> ResolveAlertAsync(int alertId, string resolvedBy, string? resolutionNotes = null, CancellationToken ct = default);

    /// <summary>
    /// Crea un usuario en un grabador específico con permisos por cámara y lo registra en BD.
    /// </summary>
    Task<(bool success, string message)> CreateUserAsync(CreateNvrUserRequest request, CancellationToken ct = default);

    /// <summary>
    /// Aprovisiona un usuario en múltiples grabadores concurrentemente.
    /// </summary>
    Task<BulkOperationResult> BulkCreateUserAsync(CreateNvrUserRequest request, Action<int, int, string>? progressCallback = null, CancellationToken ct = default);

    /// <summary>
    /// Elimina un usuario de un grabador específico y actualiza la BD. Protege la cuenta 'admin'.
    /// </summary>
    Task<(bool success, string message)> DeleteUserAsync(string storeId, string userName, CancellationToken ct = default);

    /// <summary>
    /// Elimina usuarios de múltiples grabadores concurrentemente. Protege la cuenta 'admin'.
    /// </summary>
    Task<BulkOperationResult> BulkDeleteUsersAsync(BulkDeleteUsersRequest request, Action<int, int, string>? progressCallback = null, CancellationToken ct = default);

    /// <summary>
    /// Sincroniza los usuarios de un grabador con la base de datos y detecta usuarios sospechosos/clandestinos.
    /// </summary>
    Task<List<SecurityAlertEntity>> SyncAndAuditStoreUsersAsync(string storeId, CancellationToken ct = default);

    /// <summary>
    /// Sincroniza y audita los usuarios de todos los grabadores registrados.
    /// </summary>
    Task<BulkOperationResult> SyncAndAuditAllStoresAsync(Action<int, int, string>? progressCallback = null, CancellationToken ct = default);

    /// <summary>
    /// Homologa y autoriza una cuenta de usuario existente en la base de datos (pasa a IsAuthorized = true)
    /// y resuelve automáticamente cualquier alerta de seguridad abierta vinculada a esa cuenta.
    /// </summary>
    Task<(bool success, string message)> AuthorizeUserAsync(string storeId, string userName, string authorizedBy, string? notes = null, CancellationToken ct = default);

    /// <summary>
    /// Homologa y autoriza múltiples cuentas de usuario existentes en la base de datos (pasan a IsAuthorized = true)
    /// y resuelve automáticamente cualquier alerta de seguridad abierta vinculada a cada una de ellas.
    /// </summary>
    Task<BulkOperationResult> BulkAuthorizeUsersAsync(List<(string storeId, string userName)> targets, string authorizedBy, string? notes = null, CancellationToken ct = default);

    /// <summary>
    /// Verifica el estado real del servicio 24/7 (AuditWorker) cruzando procesos locales y el último
    /// latido registrado en NvrUserSessionHistory.
    /// </summary>
    Task<(bool isActive, string stateLabel, string detailText)> GetForensicWorkerStatusAsync(CancellationToken ct = default)
        => Task.FromResult((false, "● Solo Manual", "Servicio 24/7 no detectado"));

    /// <summary>
    /// Ruta del último reporte CSV generado por una operación masiva (auditoría, creación, borrado o autorización).
    /// </summary>
    string? LastBulkReportFilePath => null;
}
