using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Security;

/// <summary>
/// Cross-platform encrypted vault stored at data/tokens.vault with key separation & key rotation:
/// - Windows: OS-native DPAPI (CryptProtectData / CryptUnprotectData, scoped to CurrentUser).
/// - Linux/macOS: AES-256-GCM authenticated encryption backed by a random 256-bit master key
///   stored separately in data/vault.key with strict POSIX 0600 permissions (DLV2 envelope),
///   while retaining backwards-compatible decryption of legacy DLV1 vaults for seamless migration.
/// </summary>
public sealed class SecureTokenStore : ISecureTokenStore
{
    private static readonly byte[] VaultEntropy = "DL-Launcher-AuthVault-v2-dimaladno"u8.ToArray();
    private static readonly byte[] LegacyEntropy = "DL-Launcher-AuthVault-v1-dimaladno"u8.ToArray();
    private static readonly byte[] LegacyMagic = "DLV1"u8.ToArray();
    private static readonly byte[] Dlv2Magic = "DLV2"u8.ToArray();

    private readonly string _appDataRoot;
    private readonly string _vaultFilePath;
    private readonly string _posixKeyPath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private sealed class VaultDocument
    {
        [JsonPropertyName("schema")]
        public int Schema { get; set; } = 2;

        [JsonPropertyName("keyVersion")]
        public int KeyVersion { get; set; } = 1;

        [JsonPropertyName("rotatedUtc")]
        public DateTime RotatedUtc { get; set; } = DateTime.UtcNow;

        [JsonPropertyName("accounts")]
        public Dictionary<string, AuthTokens> Accounts { get; set; } = [];

        [JsonPropertyName("secrets")]
        public Dictionary<string, string> Secrets { get; set; } = [];
    }

    public SecureTokenStore(ISettingsService settings) : this(settings.AppDataRoot)
    {
    }

    public SecureTokenStore(string appDataRoot)
    {
        _appDataRoot = Path.GetFullPath(appDataRoot);
        _vaultFilePath = Path.Combine(_appDataRoot, "tokens.vault");
        _posixKeyPath = Path.Combine(_appDataRoot, "vault.key");
    }

    public Task SaveTokensAsync(string accountId, AuthTokens tokens, CancellationToken ct = default)
        => MutateVaultAsync(doc =>
        {
            if (!string.IsNullOrWhiteSpace(accountId))
                doc.Accounts[accountId] = tokens;
        }, ct);

    public async Task<AuthTokens?> GetTokensAsync(string accountId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return null;
        await _lock.WaitAsync(ct);
        try
        {
            var doc = await LoadVaultInternalAsync(ct);
            return doc.Accounts.TryGetValue(accountId, out var tokens) ? tokens : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task DeleteTokensAsync(string accountId, CancellationToken ct = default)
        => MutateVaultIfChangedAsync(doc => !string.IsNullOrWhiteSpace(accountId) && doc.Accounts.Remove(accountId), ct);

    public Task SaveSecretAsync(string secretKey, string secretValue, CancellationToken ct = default)
        => MutateVaultAsync(doc =>
        {
            if (string.IsNullOrWhiteSpace(secretKey)) return;
            if (string.IsNullOrEmpty(secretValue))
                doc.Secrets.Remove(secretKey);
            else
                doc.Secrets[secretKey] = secretValue;
        }, ct);

    public async Task<string?> GetSecretAsync(string secretKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(secretKey)) return null;
        await _lock.WaitAsync(ct);
        try
        {
            var doc = await LoadVaultInternalAsync(ct);
            return doc.Secrets.TryGetValue(secretKey, out var value) ? value : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task DeleteSecretAsync(string secretKey, CancellationToken ct = default)
        => MutateVaultIfChangedAsync(doc => !string.IsNullOrWhiteSpace(secretKey) && doc.Secrets.Remove(secretKey), ct);

    public async Task<byte[]> GetOrCreateIntegrityKeyAsync(CancellationToken ct = default)
    {
        const string keyName = "__system_config_hmac_key_v1";
        var existingB64 = await GetSecretAsync(keyName, ct);
        if (!string.IsNullOrWhiteSpace(existingB64))
        {
            try
            {
                var decoded = Convert.FromBase64String(existingB64);
                if (decoded.Length == 32) return decoded;
            }
            catch { /* regenerate below */ }
        }

        var fresh = RandomNumberGenerator.GetBytes(32);
        await SaveSecretAsync(keyName, Convert.ToBase64String(fresh), ct);
        return fresh;
    }

    public async Task<int> RotateVaultKeyAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var doc = await LoadVaultInternalAsync(ct);
            doc.KeyVersion = Math.Max(1, doc.KeyVersion) + 1;
            doc.RotatedUtc = DateTime.UtcNow;

            if (!OperatingSystem.IsWindows())
                RegeneratePosixMasterKey();

            await SaveVaultInternalAsync(doc, ct);
            SecurityAuditService.Current?.Record(
                "VAULT_KEY_ROTATED",
                WarningSeverity.Info,
                $"Rotated vault encryption key to keyVersion={doc.KeyVersion}.");
            return doc.KeyVersion;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task MutateVaultAsync(Action<VaultDocument> mutate, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var doc = await LoadVaultInternalAsync(ct);
            mutate(doc);
            await SaveVaultInternalAsync(doc, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task MutateVaultIfChangedAsync(Func<VaultDocument, bool> mutate, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var doc = await LoadVaultInternalAsync(ct);
            if (mutate(doc))
                await SaveVaultInternalAsync(doc, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<VaultDocument> LoadVaultInternalAsync(CancellationToken ct)
    {
        if (!File.Exists(_vaultFilePath))
            return new VaultDocument();

        try
        {
            var protectedBytes = await File.ReadAllBytesAsync(_vaultFilePath, ct);
            if (protectedBytes.Length == 0)
                return new VaultDocument();

            var plainBytes = UnprotectBytes(protectedBytes);
            var json = Encoding.UTF8.GetString(plainBytes);

            // Detect v2 envelope format vs legacy DLV1 dictionary format
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("accounts", out _))
            {
                return JsonSerializer.Deserialize<VaultDocument>(json) ?? new VaultDocument();
            }

            var legacyMap = JsonSerializer.Deserialize<Dictionary<string, AuthTokens>>(json) ?? [];
            return new VaultDocument { Accounts = legacyMap };
        }
        catch
        {
            return new VaultDocument();
        }
    }

    private async Task SaveVaultInternalAsync(VaultDocument doc, CancellationToken ct)
    {
        Directory.CreateDirectory(_appDataRoot);

        var json = JsonSerializer.Serialize(doc);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        byte[] protectedBytes;
        try
        {
            protectedBytes = ProtectBytes(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

        var tempPath = $"{_vaultFilePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(tempPath, protectedBytes, ct);
        File.Move(tempPath, _vaultFilePath, overwrite: true);

        ApplyRestrictedPosixPermissions(_vaultFilePath);
    }

    private byte[] ProtectBytes(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
            return WindowsDpapi.Protect(plain, VaultEntropy);

        return ProtectAesGcmDlv2(plain);
    }

    private byte[] UnprotectBytes(byte[] cipher)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return WindowsDpapi.Unprotect(cipher, VaultEntropy);
            }
            catch (CryptographicException)
            {
                // Seamless migration from v1 vault entropy
                return WindowsDpapi.Unprotect(cipher, LegacyEntropy);
            }
        }

        if (cipher.Length >= Dlv2Magic.Length && cipher.AsSpan(0, Dlv2Magic.Length).SequenceEqual(Dlv2Magic))
            return UnprotectAesGcmDlv2(cipher);

        return UnprotectLegacyPosixAesGcm(cipher);
    }

    private byte[] GetOrCreatePosixMasterKey()
    {
        if (File.Exists(_posixKeyPath))
        {
            var raw = File.ReadAllBytes(_posixKeyPath);
            if (raw.Length == 32)
                return raw;
        }

        return RegeneratePosixMasterKey();
    }

    private byte[] RegeneratePosixMasterKey()
    {
        Directory.CreateDirectory(_appDataRoot);
        var key = RandomNumberGenerator.GetBytes(32);
        var tmp = $"{_posixKeyPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, key);
        ApplyRestrictedPosixPermissions(tmp);
        File.Move(tmp, _posixKeyPath, overwrite: true);
        ApplyRestrictedPosixPermissions(_posixKeyPath);
        return key;
    }

    private byte[] ProtectAesGcmDlv2(byte[] plain)
    {
        var key = GetOrCreatePosixMasterKey();
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var cipher = new byte[plain.Length];

            using var aes = new AesGcm(key, tagSizeInBytes: 16);
            aes.Encrypt(nonce, plain, cipher, tag, VaultEntropy);

            var output = new byte[Dlv2Magic.Length + nonce.Length + tag.Length + cipher.Length];
            Buffer.BlockCopy(Dlv2Magic, 0, output, 0, Dlv2Magic.Length);
            Buffer.BlockCopy(nonce, 0, output, Dlv2Magic.Length, nonce.Length);
            Buffer.BlockCopy(tag, 0, output, Dlv2Magic.Length + nonce.Length, tag.Length);
            Buffer.BlockCopy(cipher, 0, output, Dlv2Magic.Length + nonce.Length + tag.Length, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private byte[] UnprotectAesGcmDlv2(byte[] data)
    {
        if (data.Length < Dlv2Magic.Length + 12 + 16)
            throw new CryptographicException("Invalid DLV2 vault payload.");

        var key = GetOrCreatePosixMasterKey();
        try
        {
            var nonce = data.AsSpan(Dlv2Magic.Length, 12);
            var tag = data.AsSpan(Dlv2Magic.Length + 12, 16);
            var cipher = data.AsSpan(Dlv2Magic.Length + 28);
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(key, tagSizeInBytes: 16);
            aes.Decrypt(nonce, cipher, tag, plain, VaultEntropy);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DeriveLegacyFallbackKey()
    {
        var material = $"{Environment.MachineName}|{Environment.UserName}|{Environment.OSVersion.Platform}|DLLauncher";
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(material),
            LegacyEntropy,
            iterations: 100_000,
            HashAlgorithmName.SHA256,
            outputLength: 32);
    }

    private static byte[] UnprotectLegacyPosixAesGcm(byte[] data)
    {
        if (data.Length < LegacyMagic.Length + 12 + 16)
            throw new CryptographicException("Invalid vault payload.");

        var key = DeriveLegacyFallbackKey();
        try
        {
            var nonce = data.AsSpan(LegacyMagic.Length, 12);
            var tag = data.AsSpan(LegacyMagic.Length + 12, 16);
            var cipher = data.AsSpan(LegacyMagic.Length + 28);
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(key, tagSizeInBytes: 16);
            aes.Decrypt(nonce, cipher, tag, plain, LegacyEntropy);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void ApplyRestrictedPosixPermissions(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { /* non-fatal on filesystems without POSIX permissions */ }
    }

    private static class WindowsDpapi
    {
        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public nint pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            ref DataBlob pOptionalEntropy,
            nint pvReserved,
            nint pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            nint ppszDataDescr,
            ref DataBlob pOptionalEntropy,
            nint pvReserved,
            nint pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint LocalFree(nint hMem);

        public static byte[] Protect(byte[] plain, byte[] entropy)
        {
            var inBlob = ToBlob(plain);
            var entropyBlob = ToBlob(entropy);
            var outBlob = default(DataBlob);
            try
            {
                if (!CryptProtectData(ref inBlob, "DLLauncherVault", ref entropyBlob, 0, 0, CryptProtectUiForbidden, out outBlob))
                    throw new CryptographicException($"DPAPI CryptProtectData failed (Win32 {Marshal.GetLastWin32Error()}).");

                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                FreeHGlobal(inBlob);
                FreeHGlobal(entropyBlob);
                if (outBlob.pbData != 0) LocalFree(outBlob.pbData);
            }
        }

        public static byte[] Unprotect(byte[] cipher, byte[] entropy)
        {
            var inBlob = ToBlob(cipher);
            var entropyBlob = ToBlob(entropy);
            var outBlob = default(DataBlob);
            try
            {
                if (!CryptUnprotectData(ref inBlob, 0, ref entropyBlob, 0, 0, CryptProtectUiForbidden, out outBlob))
                    throw new CryptographicException($"DPAPI CryptUnprotectData failed (Win32 {Marshal.GetLastWin32Error()}).");

                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                FreeHGlobal(inBlob);
                FreeHGlobal(entropyBlob);
                if (outBlob.pbData != 0) LocalFree(outBlob.pbData);
            }
        }

        private static DataBlob ToBlob(byte[] bytes)
        {
            var ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }

        private static void FreeHGlobal(DataBlob blob)
        {
            if (blob.pbData != 0) Marshal.FreeHGlobal(blob.pbData);
        }
    }
}