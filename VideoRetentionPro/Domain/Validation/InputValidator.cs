using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.ValueObjects;
using System;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace VideoRetentionPro.Domain.Validation;

/// <summary>
/// Validador centralizado de inputs para el sistema.
/// Proporciona validaciones reutilizables y consistentes para datos de configuración.
/// </summary>
public static class InputValidator
{
    private static readonly Regex IPv4Regex = new Regex(
        @"^((25[0-5]|2[0-4][0-9]|[01]?[0-9][0-9]?)\.){3}(25[0-5]|2[0-4][0-9]|[01]?[0-9][0-9]?)$",
        RegexOptions.Compiled
    );

    #region IP Address Validation

    /// <summary>
    /// Valida que una cadena sea una dirección IPv4 válida.
    /// </summary>
    /// <param name="ip">Dirección IP a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateIPv4(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return (false, "La dirección IP no puede estar vacía");

        if (!IPv4Regex.IsMatch(ip))
            return (false, "Formato de IP inválido. Ejemplo válido: 192.168.1.100");

        // Validación adicional usando IPAddress.TryParse
        if (!IPAddress.TryParse(ip, out IPAddress? address))
            return (false, "La dirección IP no es válida");

        // Verificar que sea IPv4 (no IPv6)
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return (false, "Debe ser una dirección IPv4 (no IPv6)");

        return (true, string.Empty);
    }

    #endregion

    #region Port Validation

    /// <summary>
    /// Valida que un número de puerto esté en el rango válido (1-65535).
    /// </summary>
    /// <param name="port">Número de puerto a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidatePort(int port)
    {
        if (port < 1)
            return (false, "El puerto debe ser mayor a 0");

        if (port > 65535)
            return (false, "El puerto debe ser menor o igual a 65535");

        return (true, string.Empty);
    }

    /// <summary>
    /// Valida y parsea una cadena como número de puerto.
    /// </summary>
    /// <param name="portString">Cadena a validar y parsear</param>
    /// <param name="port">Valor del puerto parseado (solo válido si isValid es true)</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error, int port) ValidatePortString(string portString)
    {
        if (string.IsNullOrWhiteSpace(portString))
            return (false, "El puerto no puede estar vacío", 0);

        if (!int.TryParse(portString, out int port))
            return (false, "El puerto debe ser un número entero", 0);

        var (isValid, error) = ValidatePort(port);
        return (isValid, error, port);
    }

    #endregion

    #region Protocol Validation

    /// <summary>
    /// Valida que el protocolo sea HTTP o HTTPS.
    /// </summary>
    /// <param name="protocol">Protocolo a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateProtocol(string protocol)
    {
        if (string.IsNullOrWhiteSpace(protocol))
            return (false, "El protocolo no puede estar vacío");

        var normalizedProtocol = protocol.Trim().ToLowerInvariant();

        if (normalizedProtocol != "http" && normalizedProtocol != "https")
            return (false, "El protocolo debe ser 'http' o 'https'");

        return (true, string.Empty);
    }

    #endregion

    #region Integer Range Validation

    /// <summary>
    /// Valida que un entero esté dentro de un rango específico.
    /// </summary>
    /// <param name="value">Valor a validar</param>
    /// <param name="min">Valor mínimo permitido (inclusivo)</param>
    /// <param name="max">Valor máximo permitido (inclusivo)</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateIntegerRange(int value, int min, int max, string fieldName)
    {
        if (value < min)
            return (false, $"{fieldName} debe ser mayor o igual a {min}");

        if (value > max)
            return (false, $"{fieldName} debe ser menor o igual a {max}");

        return (true, string.Empty);
    }

    /// <summary>
    /// Valida y parsea una cadena como entero dentro de un rango.
    /// </summary>
    /// <param name="input">Cadena a validar y parsear</param>
    /// <param name="min">Valor mínimo permitido (inclusivo)</param>
    /// <param name="max">Valor máximo permitido (inclusivo)</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <param name="value">Valor parseado (solo válido si isValid es true)</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error, int value) ValidateIntegerRangeString(
        string input, int min, int max, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(input))
            return (false, $"{fieldName} no puede estar vacío", 0);

        if (!int.TryParse(input, out int value))
            return (false, $"{fieldName} debe ser un número entero válido", 0);

        var (isValid, error) = ValidateIntegerRange(value, min, max, fieldName);
        return (isValid, error, value);
    }

    /// <summary>
    /// Valida que un número sea positivo.
    /// </summary>
    /// <param name="value">Valor a validar</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidatePositiveInteger(int value, string fieldName)
    {
        if (value <= 0)
            return (false, $"{fieldName} debe ser un número positivo mayor a 0");

        return (true, string.Empty);
    }

    /// <summary>
    /// Valida y parsea una cadena como entero positivo.
    /// </summary>
    /// <param name="input">Cadena a validar y parsear</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <param name="value">Valor parseado (solo válido si isValid es true)</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error, int value) ValidatePositiveIntegerString(
        string input, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(input))
            return (false, $"{fieldName} no puede estar vacío", 0);

        if (!int.TryParse(input, out int value))
            return (false, $"{fieldName} debe ser un número entero válido", 0);

        var (isValid, error) = ValidatePositiveInteger(value, fieldName);
        return (isValid, error, value);
    }

    #endregion

    #region String Validation

    /// <summary>
    /// Valida que una cadena no esté vacía.
    /// </summary>
    /// <param name="value">Cadena a validar</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateNotEmpty(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (false, $"{fieldName} no puede estar vacío");

        return (true, string.Empty);
    }

    /// <summary>
    /// Valida que una cadena tenga una longitud mínima.
    /// </summary>
    /// <param name="value">Cadena a validar</param>
    /// <param name="minLength">Longitud mínima requerida</param>
    /// <param name="fieldName">Nombre del campo para el mensaje de error</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateMinLength(string value, int minLength, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (false, $"{fieldName} no puede estar vacío");

        if (value.Trim().Length < minLength)
            return (false, $"{fieldName} debe tener al menos {minLength} caracteres");

        return (true, string.Empty);
    }

    #endregion

    #region Username Validation

    /// <summary>
    /// Valida que un nombre de usuario sea válido.
    /// No permite vacíos y debe tener al menos 2 caracteres.
    /// </summary>
    /// <param name="username">Nombre de usuario a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "El nombre de usuario no puede estar vacío");

        if (username.Trim().Length < 2)
            return (false, "El nombre de usuario debe tener al menos 2 caracteres");

        return (true, string.Empty);
    }

    #endregion



    #region NVR Configuration Validation

    /// <summary>
    /// Valida una configuración completa de NVR.
    /// </summary>
    /// <param name="nvr">Configuración del NVR a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateNvrConfig(NvrConfig nvr)
    {
        if (nvr == null)
            return (false, "La configuración del NVR no puede ser nula");

        // Validar IP
        var (ipValid, ipError) = ValidateIPv4(nvr.Ip);
        if (!ipValid)
            return (false, $"IP: {ipError}");

        // Validar puerto
        var (portValid, portError) = ValidatePort(nvr.Port);
        if (!portValid)
            return (false, $"Puerto: {portError}");

        // Validar protocolo
        var (protocolValid, protocolError) = ValidateProtocol(nvr.Protocol);
        if (!protocolValid)
            return (false, $"Protocolo: {protocolError}");

        // Validar usuario
        var (userValid, userError) = ValidateUsername(nvr.Username);
        if (!userValid)
            return (false, $"Usuario: {userError}");

        // Validar contraseña (no vacía)
        var (passValid, passError) = ValidateNotEmpty(nvr.Password, "Contraseña");
        if (!passValid)
            return (false, passError);

        return (true, string.Empty);
    }

    #endregion

    #region Store Validation

    /// <summary>
    /// Valida un objeto StoreEntity completo.
    /// </summary>
    /// <param name="store">Entidad de tienda a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateStore(StoreEntity store)
    {
        if (store == null)
            return (false, "La tienda no puede ser nula");

        if (string.IsNullOrWhiteSpace(store.Id))
            return (false, "El ID de la tienda no puede estar vacío");

        if (string.IsNullOrWhiteSpace(store.Name))
            return (false, "El nombre de la tienda no puede estar vacío");

        // Adaptar a NvrConfig para reutilizar validación si es necesario, 
        // o validar campos directamente
        var (ipValid, ipError) = ValidateIPv4(store.Ip);
        if (!ipValid) return (false, $"IP: {ipError}");

        var (portValid, portError) = ValidatePort(store.Port);
        if (!portValid) return (false, $"Puerto: {portError}");

        var (protoValid, protoError) = ValidateProtocol(store.Protocol);
        if (!protoValid) return (false, $"Protocolo: {protoError}");

        var (userValid, userError) = ValidateUsername(store.Username);
        if (!userValid) return (false, $"Usuario: {userError}");

        if (string.IsNullOrWhiteSpace(store.Password))
            return (false, "La contraseña no puede estar vacía");

        return (true, string.Empty);
    }

    #endregion

    #region AppSettings Validation

    /// <summary>
    /// Valida la configuración global de la aplicación.
    /// </summary>
    /// <param name="settings">Configuración a validar</param>
    /// <returns>Tupla con resultado de validación y mensaje de error si aplica</returns>
    public static (bool isValid, string error) ValidateAppSettings(AppSettings settings)
    {
        if (settings == null)
            return (false, "La configuración no puede ser nula");

        // Validar MonthsBack
        var (monthsValid, monthsError) = ValidateIntegerRange(settings.MonthsBack, 1, 120, "Meses hacia atrás");
        if (!monthsValid)
            return (false, monthsError);

        // Validar TimeoutSeconds
        var (timeoutValid, timeoutError) = ValidateIntegerRange(settings.TimeoutSeconds, 1, 300, "Timeout");
        if (!timeoutValid)
            return (false, timeoutError);

        // Validar MaxRetries
        var (retriesValid, retriesError) = ValidateIntegerRange(settings.MaxRetries, 0, 10, "Reintentos");
        if (!retriesValid)
            return (false, retriesError);

        // Validar MaxParallelStores
        var (parallelValid, parallelError) = ValidateIntegerRange(settings.MaxParallelStores, 1, 20, "Tiendas en paralelo");
        if (!parallelValid)
            return (false, parallelError);

        // Validar InterRequestDelayMs
        var (delayValid, delayError) = ValidateIntegerRange(settings.InterRequestDelayMs, 0, 10000, "Pausa entre requests");
        if (!delayValid)
            return (false, delayError);

        // Validar MaxConnectionsPerServer
        var (connValid, connError) = ValidateIntegerRange(settings.MaxConnectionsPerServer, 1, 10, "Conexiones por servidor");
        if (!connValid)
            return (false, connError);

        return (true, string.Empty);
    }

    #endregion
}
