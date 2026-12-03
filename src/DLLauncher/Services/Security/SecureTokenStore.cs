using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Security;

/// <summary>
/// Cross-platform encrypted token vault stored at %APPDATA%\DLLauncher\tokens.vault.
/// - Windows: OS-native Windows DPAPI (CryptProtectData / CryptUnprotectData, scoped to current user).
/// - Linux/macOS: AES-256-GCM authenticated encryption with PBKDF2-derived machine/user key and 0600 permissions.
/// </summary>
public sealed class SecureTokenStore : ISecureTokenStore
{
    private static readonly byte[] VaultEntropy = "DL-Launcher-AuthVault-v1-dimaladno"u8.ToArray();
    private static readonly byte[] AesMagic = "DLV1"u8.ToArray();

    private readonly string _vaultFilePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public SecureTokenStore(ISettingsService settings)
    {
        _vaultFilePath = Path.Combine(settings.AppDataRoot, "tokens.vault");
    }

    public async Task SaveTokensAsync(string accountId, AuthTokens tokens, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;

        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadVaultInternalAsync(ct);
            map[accountId] = tokens;
            await SaveVaultInternalAsync(map, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AuthTokens?> GetTokensAsync(string accountId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return null;

        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadVaultInternalAsync(ct);
            return map.TryGetValue(accountId, out var tokens) ? tokens : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteTokensAsync(string accountId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;

        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadVaultInternalAsync(ct);
            if (map.Remove(accountId))
                await SaveVaultInternalAsync(map, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Dictionary<string, AuthTokens>> LoadVaultInternalAsync(CancellationToken ct)
    {
        if (!File.Exists(_vaultFilePath))
            return [];

        try
        {
            var protectedBytes = await File.ReadAllBytesAsync(_vaultFilePath, ct);
            if (protectedBytes.Length == 0)
                return [];

            var plainBytes = UnprotectBytes(protectedBytes);
            var json = Encoding.UTF8.GetString(plainBytes);
            return JsonSerializer.Deserialize<Dictionary<string, AuthTokens>>(json) ?? [];
        }
        catch
        {
            // Corrupted vault or migrated machine: start cleanly rather than crashing startup
            return [];
        }
    }

    private async Task SaveVaultInternalAsync(Dictionary<string, AuthTokens> map, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_vaultFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(map);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectBytes(plainBytes);

        var tempPath = _vaultFilePath + ".tmp";
        await File.WriteAllBytesAsync(tempPath, protectedBytes, ct);
        File.Move(tempPath, _vaultFilePath, overwrite: true);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(_vaultFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { /* non-fatal on filesystems without POSIX perms */ }
        }
    }

    private static byte[] ProtectBytes(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
            return WindowsDpapi.Protect(plain, VaultEntropy);

        return ProtectAesGcm(plain);
    }

    private static byte[] UnprotectBytes(byte[] cipher)
    {
        if (OperatingSystem.IsWindows())
            return WindowsDpapi.Unprotect(cipher, VaultEntropy);

        return UnprotectAesGcm(cipher);
    }

    private static byte[] DeriveFallbackKey()
    {
        var material = $"{Environment.MachineName}|{Environment.UserName}|{Environment.OSVersion.Platform}|DLLauncher";
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(material),
            VaultEntropy,
            iterations: 100_000,
            HashAlgorithmName.SHA256,
            outputLength: 32);
    }

    private static byte[] ProtectAesGcm(byte[] plain)
    {
        var key = DeriveFallbackKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];

        using var aes = new AesGcm(key, tagSizeInBytes: 16);
        aes.Encrypt(nonce, plain, cipher, tag, VaultEntropy);

        var output = new byte[AesMagic.Length + nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(AesMagic, 0, output, 0, AesMagic.Length);
        Buffer.BlockCopy(nonce, 0, output, AesMagic.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, AesMagic.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, output, AesMagic.Length + nonce.Length + tag.Length, cipher.Length);
        return output;
    }

    private static byte[] UnprotectAesGcm(byte[] data)
    {
        if (data.Length < AesMagic.Length + 12 + 16)
            throw new CryptographicException("Invalid vault payload.");

        var key = DeriveFallbackKey();
        var nonce = data.AsSpan(AesMagic.Length, 12);
        var tag = data.AsSpan(AesMagic.Length + 12, 16);
        var cipher = data.AsSpan(AesMagic.Length + 28);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, tagSizeInBytes: 16);
        aes.Decrypt(nonce, cipher, tag, plain, VaultEntropy);
        return plain;
    }

    /// <summary>
    /// Direct P/Invoke wrapper for Windows Crypt32 DPAPI (avoids extra System.Security.Cryptography.ProtectedData NuGet).
    /// </summary>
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
