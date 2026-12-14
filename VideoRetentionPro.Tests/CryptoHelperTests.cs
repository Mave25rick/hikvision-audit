using VideoRetentionPro.Infrastructure.Security;
using FluentAssertions;
using Xunit;

namespace VideoRetentionPro.Tests;

/// <summary>
/// Tests para CryptoHelper - cifrado DPAPI de credenciales NVR.
/// </summary>
public class CryptoHelperTests
{
    [Fact]
    public void Encrypt_Decrypt_Roundtrip_Success()
    {
        var original = "MySecretPassword123!";
        var encrypted = CryptoHelper.Encrypt(original);
        var decrypted = CryptoHelper.Decrypt(encrypted);

        encrypted.Should().StartWith("ENC:");
        encrypted.Should().NotBe(original);
        decrypted.Should().Be(original);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Encrypt_EmptyOrNull_ReturnsSameValue(string? input)
    {
        var result = CryptoHelper.Encrypt(input!);
        result.Should().Be(input);
    }

    [Fact]
    public void Encrypt_AlreadyEncrypted_DoesNotDoubleEncrypt()
    {
        var original = "TestPassword";
        var encrypted = CryptoHelper.Encrypt(original);
        var doubleEncrypted = CryptoHelper.Encrypt(encrypted);

        doubleEncrypted.Should().Be(encrypted);
    }

    [Fact]
    public void Decrypt_WithoutPrefix_ReturnsEmpty()
    {
        var plainText = "NotEncryptedValue";
        var result = CryptoHelper.Decrypt(plainText);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Decrypt_InvalidBase64_ReturnsEmpty()
    {
        var invalid = "ENC:!!!not-valid-base64!!!";
        var result = CryptoHelper.Decrypt(invalid);

        result.Should().BeEmpty();
    }

    [Fact]
    public void IsDpapiAvailable_ReturnsTrue_InNormalEnvironment()
    {
        CryptoHelper.IsDpapiAvailable().Should().BeTrue();
    }

    [Fact]
    public void Encrypt_Decrypt_SpecialCharacters_Success()
    {
        var special = "P@$$w0rd!#%&*()_+-=[]{}|;:',.<>?/~`";
        var encrypted = CryptoHelper.Encrypt(special);
        var decrypted = CryptoHelper.Decrypt(encrypted);

        decrypted.Should().Be(special);
    }

    [Fact]
    public void Encrypt_Decrypt_UnicodeCharacters_Success()
    {
        var unicode = "contrasena-segura-2025";
        var encrypted = CryptoHelper.Encrypt(unicode);
        var decrypted = CryptoHelper.Decrypt(encrypted);

        decrypted.Should().Be(unicode);
    }

    [Fact]
    public void Decrypt_SupportsLegacyCurrentUserScope_And_LocalMachineScope()
    {
        var plainText = "NvrServiceSharedPass#2026";
        var entropy = System.Text.Encoding.UTF8.GetBytes("HikvisionRetentionApp_DPAPI_Entropy");
        var plainBytes = System.Text.Encoding.UTF8.GetBytes(plainText);

        // Simular contraseña heredada cifrada con CurrentUser
        var legacyBytes = System.Security.Cryptography.ProtectedData.Protect(
            plainBytes,
            entropy,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        var legacyCipher = "ENC:" + System.Convert.ToBase64String(legacyBytes);

        // Simular contraseña cifrada con LocalMachine (compartida con AuditWorker Service)
        var machineCipher = CryptoHelper.Encrypt(plainText);

        CryptoHelper.Decrypt(legacyCipher).Should().Be(plainText);
        CryptoHelper.Decrypt(machineCipher).Should().Be(plainText);
    }
}