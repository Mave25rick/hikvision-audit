using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace VideoRetentionPro.Infrastructure.Hikvision.Retry;

/// <summary>
/// Utilidad compartida para ejecutar peticiones HTTP con reintentos y backoff exponencial.
/// Elimina la duplicación de lógica de retry entre HikvisionApiService y HikvisionSearchService.
/// </summary>
public static class HttpRetryHelper
{
    /// <summary>
    /// Ejecuta una petición HTTP con reintentos automáticos y backoff exponencial.
    /// </summary>
    /// <param name="requestFactory">Función que crea y envía la petición HTTP.</param>
    /// <param name="maxRetries">Número máximo de reintentos.</param>
    /// <param name="logger">Logger para registrar warnings y errores.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>La respuesta HTTP, o null si todos los reintentos fallan sin excepción.</returns>
    public static async Task<HttpResponseMessage?> SendRequestWithRetryAsync(
        Func<Task<HttpResponseMessage>> requestFactory,
        int maxRetries,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        HttpResponseMessage? lastResponse = null;
        
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                
                var response = await requestFactory();
                
                if (response.IsSuccessStatusCode)
                    return response;

                lastResponse?.Dispose();
                lastResponse = response;

                // Respuestas permanentes o de credenciales (401, 403, 404, 400, 405):
                // No reintentar 401 evita activar el bloqueo de IP ("Illegal Login Lock") del NVR/DVR Hikvision.
                if (response.StatusCode is HttpStatusCode.Unauthorized
                    or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound
                    or HttpStatusCode.BadRequest
                    or HttpStatusCode.MethodNotAllowed)
                {
                    logger.LogDebug("Endpoint devolvió {StatusCode}; no se reintenta.", response.StatusCode);
                    return response;
                }

                if (attempt == maxRetries)
                {
                    logger.LogWarning("Solicitud fallida: {StatusCode} después de {MaxRetries} intentos",
                        response.StatusCode, maxRetries);
                }
                else
                {
                    // Backoff obligatorio ante errores HTTP transitorios del grabador (ej. 500 InternalServerError
                    // cuando el motor de búsqueda del DVR está ocupado) para darle tiempo a liberar su índice.
                    logger.LogDebug("Respuesta HTTP {StatusCode} en intento {Attempt}/{MaxRetries}. Reintentando con backoff.",
                        response.StatusCode, attempt, maxRetries);
                    await Task.Delay(CalculateRetryDelay(attempt), cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Cancelación real solicitada por el usuario: propagar sin reintentar.
                lastResponse?.Dispose();
                throw;
            }
            catch (OperationCanceledException) when (attempt < maxRetries)
            {
                // NET-01: un timeout de HttpClient también lanza TaskCanceledException,
                // pero el token no está cancelado. En ese caso reintentamos con backoff
                // en lugar de reportar un falso "sin grabación" en enlaces lentos.
                lastResponse?.Dispose();
                lastResponse = null;
                logger.LogWarning("Timeout en intento {Attempt}/{MaxRetries}. Reintentando con backoff.", attempt, maxRetries);
                await Task.Delay(CalculateRetryDelay(attempt), cancellationToken);
            }
            catch (Exception ex) when (attempt < maxRetries && !IsNonRetryableConnectionError(ex))
            {
                lastResponse?.Dispose();
                lastResponse = null;

                // "The response ended prematurely" y similares son transitorios en NVR/DVR
                // (conexión keep-alive cerrada por el equipo / handshake Digest bajo carga).
                // Reintentamos con backoff + jitter para no colisionar entre canales paralelos.
                if (IsTransientNetworkError(ex))
                    logger.LogDebug("Fallo transitorio en intento {Attempt}/{MaxRetries}: {Reason}. Reintentando.",
                        attempt, maxRetries, GetRootMessage(ex));

                await Task.Delay(CalculateRetryDelay(attempt), cancellationToken);
            }
            catch (Exception ex)
            {
                lastResponse?.Dispose();
                // Errores esperados (host caído, conexión cerrada por el equipo, red) se
                // registran como aviso conciso; solo lo verdaderamente inesperado va como error.
                if (IsNonRetryableConnectionError(ex) || IsTransientNetworkError(ex))
                    logger.LogWarning("Solicitud fallida tras {Attempts} intento(s): {Reason}",
                        attempt, GetRootMessage(ex));
                else
                    logger.LogError(ex, "Solicitud fallida después de {MaxRetries} intentos", maxRetries);
                throw;
            }
        }

        return lastResponse;
    }

    /// <summary>
    /// Calcula el delay de reintento con backoff exponencial (máximo 5 segundos) más un
    /// jitter aleatorio (0-300 ms) para desincronizar reintentos de canales en paralelo.
    /// </summary>
    public static int CalculateRetryDelay(int attempt)
    {
        var baseDelay = Math.Min(1000 * (int)Math.Pow(2, attempt - 1), 5000);
        return baseDelay + Random.Shared.Next(0, 300);
    }

    /// <summary>
    /// Indica si la excepción es un fallo de red transitorio típico de NVR/DVR embebidos
    /// (respuesta cortada, conexión keep-alive cerrada por el equipo, I/O de socket).
    /// Estos SÍ se reintentan, pero se registran de forma concisa en lugar de como error.
    /// </summary>
    private static bool IsTransientNetworkError(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is System.IO.IOException)          // incluye HttpIOException (ResponseEnded)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Indica si la excepción corresponde a un fallo de conexión de nivel de socket que
    /// no es transitorio (host caído, conexión rechazada, sin ruta, timeout de conexión).
    /// Reintentar estos casos solo añade demoras sin posibilidad de éxito. Los timeouts de
    /// lectura de HttpClient llegan como TaskCanceledException (no SocketException) y sí se
    /// reintentan en su propio bloque.
    /// </summary>
    private static bool IsNonRetryableConnectionError(Exception ex)
    {
        var socketEx = ex as System.Net.Sockets.SocketException
                       ?? ex.InnerException as System.Net.Sockets.SocketException;
        if (socketEx == null)
            return false;

        return socketEx.SocketErrorCode is
            System.Net.Sockets.SocketError.ConnectionRefused or
            System.Net.Sockets.SocketError.HostUnreachable or
            System.Net.Sockets.SocketError.NetworkUnreachable or
            System.Net.Sockets.SocketError.HostNotFound or
            System.Net.Sockets.SocketError.TimedOut;
    }

    private static string GetRootMessage(Exception ex)
    {
        var current = ex;
        while (current.InnerException != null)
            current = current.InnerException;
        return current.Message;
    }
}
