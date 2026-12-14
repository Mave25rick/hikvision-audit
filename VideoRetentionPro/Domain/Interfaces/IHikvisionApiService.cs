using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.DTOs;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Interfaz para interactuar con la API de Hikvision NVR.
/// Define las operaciones necesarias para conectarse y extraer información de retención.
/// </summary>
public interface IHikvisionApiService
{
    /// <summary>
    /// Crea y configura un cliente HTTP para comunicarse con un NVR específico.
    /// Los clientes se cachean internamente para mantener estado de autenticación Digest.
    /// </summary>
    /// <param name="nvr">Configuración del NVR que incluye credenciales y conexión</param>
    /// <returns>Cliente HTTP configurado con autenticación Digest (cacheado)</returns>
    HttpClient CreateAuthenticatedClient(NvrConfig nvr);

    /// <summary>
    /// Verifica la conectividad y autenticación con el NVR.
    /// </summary>
    /// <param name="client">Cliente HTTP configurado para el NVR</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>True si la conexión y autenticación son exitosas</returns>
    Task<bool> ValidateConnectionAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene la lista de tracks principales (canales de video) configurados en el NVR.
    /// </summary>
    /// <param name="client">Cliente HTTP autenticado</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Lista de IDs de tracks principales activos</returns>
    Task<List<int>> GetMainVideoTracksAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene en una sola petición el mapa de canales marcados como "NO VIDEO" y los
    /// nombres de cámara, ambos derivados del endpoint de canales de video del NVR
    /// (con fallback a endpoints alternativos solo para los nombres).
    /// </summary>
    /// <param name="client">Cliente HTTP autenticado</param>
    /// <param name="includeDisabled">Si debe calcular el mapa de canales sin video</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Tupla con el mapa de canales sin video y el mapa de nombres de canal</returns>
    Task<(Dictionary<int, bool> disabled, Dictionary<int, string> names)> GetVideoChannelInfoAsync(
        HttpClient client, bool includeDisabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Busca la grabación más antigua disponible para un track específico.
    /// Utiliza múltiples estrategias de búsqueda para maximizar la precisión.
    /// </summary>
    /// <param name="client">Cliente HTTP autenticado</param>
    /// <param name="trackId">ID del track a analizar</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Tupla con la fecha del primer clip encontrado y el método utilizado</returns>
    Task<(DateTime? firstClip, string searchMethod)> FindEarliestRecordingAsync(HttpClient client, int trackId, CancellationToken cancellationToken = default, Action<string>? progressCallback = null);

    /// <summary>
    /// Ejecuta una petición de búsqueda de grabaciones de bajo nivel.
    /// </summary>
    /// <param name="client">Cliente HTTP autenticado</param>
    /// <param name="trackId">ID del track</param>
    /// <param name="start">Fecha de inicio UTC</param>
    /// <param name="end">Fecha de fin UTC</param>
    /// <param name="includeMetadata">Si debe incluir descriptores de metadata</param>
    /// <param name="useAlternativeTrackFormat">Si debe usar el formato trackList en lugar de trackIDList</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>Tupla con éxito y fecha del primer clip</returns>
    Task<(bool success, DateTime? firstClip)> ExecuteSearchAsync(HttpClient client, int trackId, DateTime start, DateTime end, bool includeMetadata, bool useAlternativeTrackFormat, CancellationToken cancellationToken = default);

    /// <summary>
    /// Limpia el cache de clientes para un NVR específico.
    /// Útil cuando cambian credenciales o hay problemas persistentes.
    /// </summary>
    /// <param name="nvr">Configuración del NVR</param>
    void ClearClientCache(NvrConfig nvr);

    /// <summary>
    /// Obtiene la lista de usuarios configurados en el dispositivo.
    /// </summary>
    Task<List<NvrUser>> GetUsersAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los detalles y permisos completos de un usuario por su ID en el grabador.
    /// </summary>
    Task<NvrUser?> GetUserByIdAsync(HttpClient client, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene la lista de sesiones activas (usuarios conectados actualmente).
    /// </summary>
    Task<List<NvrSession>> GetActiveSessionsAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene el estado y capacidad de los discos duros instalados en el dispositivo.
    /// Consulta el endpoint ISAPI /ContentMgmt/Storage/hdd (con fallback a /ContentMgmt/Storage).
    /// </summary>
    /// <param name="client">Cliente HTTP autenticado</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Lista de discos con estado, capacidad y espacio libre</returns>
    Task<List<HddInfo>> GetStorageStatusAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Diagnostica la conectividad y devuelve un reporte detallado.
    /// </summary>
    Task<string> DiagnoseSessionConnectivityAsync(StoreEntity store);

    /// <summary>
    /// Obtiene la identidad del grabador (serie, modelo, firmware, MAC) desde deviceInfo.
    /// </summary>
    Task<NvrDeviceInfo> GetDeviceInfoAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los descriptores de cámaras/canales (IP y analógicos) del grabador.
    /// </summary>
    Task<List<CameraDescriptor>> GetCamerasAsync(HttpClient client, CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea un usuario en el grabador con credenciales, rol y permisos opcionales por cámara.
    /// </summary>
    Task<(bool success, string message)> CreateUserAsync(HttpClient client, CreateNvrUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea un usuario en el grabador con credenciales, rol y permisos opcionales por cámara,
    /// proporcionando la contraseña del administrador (<loginPassword> / ?loginPassword=) requerida por NVRs modernos.
    /// </summary>
    Task<(bool success, string message)> CreateUserAsync(HttpClient client, CreateNvrUserRequest request, string? adminPassword, CancellationToken cancellationToken = default);

    /// <summary>
    /// Elimina un usuario del grabador por su ID numérico interno en el NVR.
    /// </summary>
    Task<(bool success, string message)> DeleteUserAsync(HttpClient client, int userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Elimina un usuario del grabador por su ID numérico interno en el NVR, proporcionando opcionalmente
    /// la contraseña del administrador (?loginPassword=) requerida por NVRs modernos (firmware V4.7x/V4.8x).
    /// </summary>
    Task<(bool success, string message)> DeleteUserAsync(HttpClient client, int userId, string? adminPassword, CancellationToken cancellationToken = default);

    /// <summary>
    /// Elimina un usuario del grabador por su nombre de usuario (resolviendo su ID dinámicamente).
    /// </summary>
    Task<(bool success, string message)> DeleteUserByNameAsync(HttpClient client, string userName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Elimina un usuario del grabador por su nombre de usuario (resolviendo su ID dinámicamente),
    /// proporcionando opcionalmente la contraseña del administrador requerida por NVRs modernos.
    /// </summary>
    Task<(bool success, string message)> DeleteUserByNameAsync(HttpClient client, string userName, string? adminPassword, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene eventos de auditoría y operaciones de seguridad (creación de usuarios, logins) desde los logs del NVR.
    /// </summary>
    Task<List<SecurityLogEventDto>> GetSecurityLogsAsync(HttpClient client, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene la fecha y hora interna actual del grabador desde /ISAPI/System/time (en el mismo marco
    /// horario que emplean las consultas de búsqueda ISAPI del equipo). Retorna null si no está disponible.
    /// </summary>
    Task<DateTime?> GetDeviceTimeAsync(HttpClient client, CancellationToken cancellationToken = default)
        => Task.FromResult<DateTime?>(null);
}
