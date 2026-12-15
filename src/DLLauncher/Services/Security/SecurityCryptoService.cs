using System;
using System.Security.Cryptography;
using System.Text;

namespace DLLauncher.Services.Security;

/// <summary>
/// Standardized .NET BCL cryptographic primitives (PBKDF2-HMAC-SHA256, AES-256-GCM, HMAC-SHA256,
/// ECDSA P-256). Uses exclusively vetted platform crypto APIs — zero custom cipher primitives.
/// </summary>
public static class SecurityCryptoService
{
    public const int Pbkdf2Iterations = 600_000;
    private static readonly byte[] EncMagic = "DLENC2"u8.ToArray();

    /// <summary>
    /// Hashes a password or local passphrase using PBKDF2-HMAC-SHA256 with 600,000 iterations
    /// and a unique 128-bit cryptographic random salt.
    /// </summary>
    public static string HashSecret(string secret)
    {
        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("Secret cannot be empty.", nameof(secret));

        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(secret),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            outputLength: 32);

        return $"pbkdf2-sha256$v1${Pbkdf2Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Verifies a secret against a stored PBKDF2 hash in constant time.
    /// </summary>
    public static bool VerifySecret(string secret, string? storedHash)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrWhiteSpace(storedHash))
            return false;

        var parts = storedHash.Split('$');
        if (parts.Length != 5 ||
            !string.Equals(parts[0], "pbkdf2-sha256", StringComparison.Ordinal) ||
            !string.Equals(parts[1], "v1", StringComparison.Ordinal) ||
            !int.TryParse(parts[2], out var iterations) ||
            iterations < 100_000 || iterations > 5_000_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[3]);
            var expectedHash = Convert.FromBase64String(parts[4]);
            if (salt.Length < 16 || expectedHash.Length != 32)
                return false;

            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(secret),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static byte[] EncryptWithPassphrase(byte[] plaintext, string passphrase, byte[]? associatedData = null)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Passphrase cannot be empty.", nameof(passphrase));

        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            outputLength: 32);

        try
        {
            return EncryptAesGcmEnvelope(plaintext, key, salt, keyVersion: 1, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] DecryptWithPassphrase(byte[] envelope, string passphrase, byte[]? associatedData = null)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Passphrase cannot be empty.", nameof(passphrase));

        if (!TryParseEnvelopeHeader(envelope, out var keyVersion, out var salt, out _, out _, out _))
            throw new CryptographicException("Invalid encrypted envelope format.");

        if (keyVersion != 1)
            throw new CryptographicException($"Unsupported envelope key version {keyVersion}.");

        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            outputLength: 32);

        try
        {
            return DecryptAesGcmEnvelope(envelope, key, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] EncryptAesGcmEnvelope(byte[] plaintext, byte[] key32, byte[]? salt16 = null, byte keyVersion = 1, byte[]? associatedData = null)
    {
        if (key32.Length != 32)
            throw new ArgumentException("AES-256-GCM requires a 32-byte key.", nameof(key32));

        var salt = salt16 is { Length: 16 } ? salt16 : RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plaintext.Length];

        using var aes = new AesGcm(key32, tagSizeInBytes: 16);
        aes.Encrypt(nonce, plaintext, cipher, tag, associatedData);

        var headerLen = EncMagic.Length + 1 + salt.Length + nonce.Length + tag.Length;
        var output = new byte[headerLen + cipher.Length];
        var offset = 0;

        Buffer.BlockCopy(EncMagic, 0, output, offset, EncMagic.Length);
        offset += EncMagic.Length;
        output[offset++] = keyVersion;
        Buffer.BlockCopy(salt, 0, output, offset, salt.Length);
        offset += salt.Length;
        Buffer.BlockCopy(nonce, 0, output, offset, nonce.Length);
        offset += nonce.Length;
        Buffer.BlockCopy(tag, 0, output, offset, tag.Length);
        offset += tag.Length;
        Buffer.BlockCopy(cipher, 0, output, offset, cipher.Length);
        return output;
    }

    public static byte[] DecryptAesGcmEnvelope(byte[] envelope, byte[] key32, byte[]? associatedData = null)
    {
        if (key32.Length != 32)
            throw new ArgumentException("AES-256-GCM requires a 32-byte key.", nameof(key32));

        if (!TryParseEnvelopeHeader(envelope, out _, out _, out var nonce, out var tag, out var cipherOffset))
            throw new CryptographicException("Invalid DLENC2 envelope.");

        var cipher = envelope.AsSpan(cipherOffset);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key32, tagSizeInBytes: 16);
        aes.Decrypt(nonce, cipher, tag, plain, associatedData);
        return plain;
    }

    private static bool TryParseEnvelopeHeader(
        byte[] data,
        out byte keyVersion,
        out byte[] salt,
        out byte[] nonce,
        out byte[] tag,
        out int cipherOffset)
    {
        keyVersion = 0;
        salt = [];
        nonce = [];
        tag = [];
        cipherOffset = 0;

        const int minLen = 6 + 1 + 16 + 12 + 16;
        if (data is null || data.Length < minLen)
            return false;

        if (!data.AsSpan(0, EncMagic.Length).SequenceEqual(EncMagic))
            return false;

        var offset = EncMagic.Length;
        keyVersion = data[offset++];
        salt = data.AsSpan(offset, 16).ToArray();
        offset += 16;
        nonce = data.AsSpan(offset, 12).ToArray();
        offset += 12;
        tag = data.AsSpan(offset, 16).ToArray();
        offset += 16;
        cipherOffset = offset;
        return true;
    }

    public static string ComputeHmacSha256Hex(byte[] data, byte[] key)
    {
        var mac = HMACSHA256.HashData(key, data);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool VerifyHmacSha256Hex(byte[] data, byte[] key, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64)
            return false;

        try
        {
            var expectedBytes = Convert.FromHexString(expectedHex.Trim());
            var actualBytes = HMACSHA256.HashData(key, data);
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string ComputeSha256Hex(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string ComputeSha256Hex(string utf8Text)
        => ComputeSha256Hex(Encoding.UTF8.GetBytes(utf8Text));
}