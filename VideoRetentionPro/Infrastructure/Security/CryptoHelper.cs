using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace VideoRetentionPro.Infrastructure.Security;

/// <summary>
/// Utilidades de cifrado simétrico local mediante Windows DPAPI (Data Protection API)
/// para proteger las credenciales de conexión a grabadores NVR/DVR en la base de datos.
/// </summary>
public static class CryptoHelper
{
    private const string EncPrefix = "ENC:";
    private const string LocalMachinePrefix = "ENC:LM:";
    private const string CurrentUserPrefix = "ENC:CU:";
    private static readonly byte[] AdditionalEntropy = Encoding.UTF8.GetBytes("HikvisionRetentionApp_DPAPI_Entropy");

    /// <summary>
    /// Cifra una cadena en texto plano utilizando Windows DPAPI a nivel de máquina local
    /// (con respaldo al perfil de usuario actual) y antepone el prefijo <c>ENC:</c>.
    /// </summary>
    /// <param name="plainText">Cadena en texto plano a proteger.</param>
    /// <returns>Representación Base64 precedida por <c>ENC:</c>.</returns>
    /// <exception cref="CryptographicException">Se produce si el subsistema DPAPI no está disponible.</exception>
    public static string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return plainText;
        if (plainText.StartsWith(EncPrefix)) return plainText;

        try
        {
            var plainBytes = Encoding.UTF8.GetBytes(plainText);

            byte[] encryptedBytes;
            try
            {
                encryptedBytes = ProtectedData.Protect(
                    plainBytes,
                    AdditionalEntropy,
                    DataProtectionScope.LocalMachine);
                return LocalMachinePrefix + Convert.ToBase64String(encryptedBytes);
            }
            catch (CryptographicException)
            {
                encryptedBytes = ProtectedData.Protect(
                    plainBytes,
                    AdditionalEntropy,
                    DataProtectionScope.CurrentUser);
                return CurrentUserPrefix + Convert.ToBase64String(encryptedBytes);
            }
        }
        catch (CryptographicException ex)
        {
            Trace.TraceError("CryptoHelper.Encrypt falló - DPAPI no disponible: {0}", ex.Message);
            throw new CryptographicException(
                "No se pudo cifrar la contraseña. Verifique que el perfil de Windows " +
                "esté cargado y que DPAPI esté disponible en este entorno.", ex);
        }
        catch (Exception ex)
        {
            Trace.TraceError("CryptoHelper.Encrypt error inesperado: {0}", ex.Message);
            throw new CryptographicException(
                "Error inesperado al cifrar la contraseña. " +
                "Consulte los registros de la aplicación para más detalles.", ex);
        }
    }

    /// <summary>
    /// Descifra un valor previamente protegido por <see cref="Encrypt"/>.
    /// Si el valor carece del prefijo <c>ENC:</c> o pertenece a otra máquina/perfil,
    /// devuelve <see cref="string.Empty"/> para requerir la reconfiguración de credenciales.
    /// </summary>
    /// <param name="cipherText">Cadena cifrada con prefijo <c>ENC:</c>.</param>
    /// <returns>Texto plano original o <see cref="string.Empty"/> si no puede descifrarse.</returns>
    public static string Decrypt(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return cipherText;

        if (!cipherText.StartsWith(EncPrefix))
        {
            Trace.TraceWarning(
                "CryptoHelper.Decrypt - Valor sin prefijo ENC: detectado en base de datos. Se requiere reingreso de credenciales.");
            return string.Empty;
        }

        try
        {
            if (cipherText.StartsWith(LocalMachinePrefix, StringComparison.Ordinal))
            {
                var cipherBytes = Convert.FromBase64String(cipherText.Substring(LocalMachinePrefix.Length));
                var decryptedBytes = ProtectedData.Unprotect(cipherBytes, AdditionalEntropy, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(decryptedBytes);
            }

            if (cipherText.StartsWith(CurrentUserPrefix, StringComparison.Ordinal))
            {
                var cipherBytes = Convert.FromBase64String(cipherText.Substring(CurrentUserPrefix.Length));
                var decryptedBytes = ProtectedData.Unprotect(cipherBytes, AdditionalEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(decryptedBytes);
            }

            var legacyBytes = Convert.FromBase64String(cipherText.Substring(EncPrefix.Length));
            try
            {
                var decryptedBytes = ProtectedData.Unprotect(
                    legacyBytes,
                    AdditionalEntropy,
                    DataProtectionScope.LocalMachine);

                return Encoding.UTF8.GetString(decryptedBytes);
            }
            catch (CryptographicException)
            {
                var decryptedBytes = ProtectedData.Unprotect(
                    legacyBytes,
                    AdditionalEntropy,
                    DataProtectionScope.CurrentUser);

                return Encoding.UTF8.GetString(decryptedBytes);
            }
        }
        catch (CryptographicException ex)
        {
            Trace.TraceWarning(
                "CryptoHelper.Decrypt - No se pudo descifrar el valor con las claves DPAPI locales: {0}", ex.Message);
            return string.Empty;
        }
        catch (FormatException ex)
        {
            Trace.TraceWarning(
                "CryptoHelper.Decrypt - Formato Base64 inválido en base de datos: {0}", ex.Message);
            return string.Empty;
        }
        catch (Exception ex)
        {
            Trace.TraceError("CryptoHelper.Decrypt error inesperado: {0}", ex.Message);
            return string.Empty;
        }
    }

    /// <summary>
    /// Comprueba mediante una prueba de ida y vuelta si Windows DPAPI opera correctamente en el entorno actual.
    /// </summary>
    public static bool IsDpapiAvailable()
    {
        try
        {
            const string testValue = "DPAPI_HEALTH_CHECK";
            var encrypted = Encrypt(testValue);
            var decrypted = Decrypt(encrypted);
            return decrypted == testValue;
        }
        catch
        {
            return false;
        }
    }
}