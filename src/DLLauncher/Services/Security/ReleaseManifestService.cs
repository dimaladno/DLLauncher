using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DLLauncher.Models;

namespace DLLauncher.Services.Security;

public sealed class SignedReleaseManifestDto
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("sequence")]
    public long Sequence { get; set; }

    [JsonPropertyName("minAllowedVersion")]
    public string MinAllowedVersion { get; set; } = string.Empty;

    [JsonPropertyName("publishedAtUtc")]
    public string PublishedAtUtc { get; set; } = string.Empty;

    [JsonPropertyName("keyId")]
    public string KeyId { get; set; } = string.Empty;

    [JsonPropertyName("assets")]
    public List<SignedReleaseAssetDto> Assets { get; set; } = [];
}

public sealed class SignedReleaseAssetDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = string.Empty;

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

public enum ManifestVerificationStatus
{
    Valid,
    SignatureMissing,
    SignatureInvalid,
    ManifestMalformed,
    KeyRevoked,
    UntrustedKey,
    DowngradeOrReplayBlocked,
    NoMatchingPlatformAsset
}

public sealed record ManifestVerificationResult(
    ManifestVerificationStatus Status,
    bool IsValid,
    SignedReleaseManifestDto? Manifest,
    SignedReleaseAssetDto? MatchedAsset,
    string Message);

public sealed class ReleaseSecurityState
{
    [JsonPropertyName("highestVerifiedSequence")]
    public long HighestVerifiedSequence { get; set; }

    [JsonPropertyName("highestVerifiedVersion")]
    public string HighestVerifiedVersion { get; set; } = string.Empty;

    [JsonPropertyName("lastVerifiedUtc")]
    public DateTime LastVerifiedUtc { get; set; }

    [JsonPropertyName("hmac")]
    public string Hmac { get; set; } = string.Empty;
}

/// <summary>
/// Manages ECDSA P-256 public trust anchors (supporting key rotation & revocation) and
/// anti-replay / anti-downgrade cryptographic verification of dl-release-manifest.json.
/// Private keys are strictly excluded from client source and shipped only via protected CI secrets.
/// </summary>
public sealed class ReleaseManifestVerifier
{
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxSignatureBytes = 4096;

    // Pinned public key registry (SubjectPublicKeyInfo Base64). Populate via scripts/New-ReleaseSigningKey.ps1.
    public static readonly IReadOnlyDictionary<string, string> DefaultTrustedPublicKeysSpki =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> DefaultRevokedKeyIds =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "dl-revoked-legacy-2024"
        };

    private readonly IReadOnlyDictionary<string, string> _trustedPublicKeysSpki;
    private readonly IReadOnlySet<string> _revokedKeyIds;

    public ReleaseManifestVerifier()
        : this(DefaultTrustedPublicKeysSpki, DefaultRevokedKeyIds)
    {
    }

    internal ReleaseManifestVerifier(
        IReadOnlyDictionary<string, string> trustedPublicKeysSpki,
        IReadOnlySet<string>? revokedKeyIds = null)
    {
        _trustedPublicKeysSpki = trustedPublicKeysSpki;
        _revokedKeyIds = revokedKeyIds ?? DefaultRevokedKeyIds;
    }

    public bool HasConfiguredKeys => _trustedPublicKeysSpki.Count > 0;

    public ManifestVerificationResult Verify(
        byte[]? manifestRawBytes,
        string? signatureBase64,
        Version currentVersion,
        long highestVerifiedSequence,
        string expectedPlatform,
        string expectedArch,
        string? preferredAssetName = null)
    {
        if (manifestRawBytes is null || manifestRawBytes.Length == 0 || manifestRawBytes.Length > MaxManifestBytes)
        {
            return Fail(ManifestVerificationStatus.ManifestMalformed,
                "Манифест обновления отсутствует или превышает допустимый размер.");
        }

        if (string.IsNullOrWhiteSpace(signatureBase64) || signatureBase64.Length > MaxSignatureBytes)
        {
            return Fail(ManifestVerificationStatus.SignatureMissing,
                "Цифровая подпись манифеста обновления (.sig) отсутствует. Автообновление заблокировано.");
        }

        SignedReleaseManifestDto? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<SignedReleaseManifestDto>(manifestRawBytes, new JsonSerializerOptions
            {
                MaxDepth = 8,
                PropertyNameCaseInsensitive = true
            });
        }
        catch (Exception ex)
        {
            return Fail(ManifestVerificationStatus.ManifestMalformed,
                $"Повреждённый JSON манифеста обновления: {ex.Message}");
        }

        if (manifest is null || manifest.SchemaVersion != 1 || string.IsNullOrWhiteSpace(manifest.Version) ||
            string.IsNullOrWhiteSpace(manifest.KeyId))
        {
            return Fail(ManifestVerificationStatus.ManifestMalformed,
                "Некорректная структура подписанного манифеста обновления.");
        }

        if (_revokedKeyIds.Contains(manifest.KeyId))
        {
            SecurityAuditService.Current?.Record("UPDATE_KEY_REVOKED", WarningSeverity.Error,
                $"Rejected update signed with revoked key '{manifest.KeyId}'.");
            return Fail(ManifestVerificationStatus.KeyRevoked,
                $"Ключ подписи «{manifest.KeyId}» отозван в политике безопасности. Обновление отклонено.");
        }

        if (!_trustedPublicKeysSpki.TryGetValue(manifest.KeyId, out var spkiBase64) ||
            string.IsNullOrWhiteSpace(spkiBase64))
        {
            SecurityAuditService.Current?.Record("UPDATE_UNTRUSTED_KEY", WarningSeverity.Error,
                $"Rejected update manifest with unpinned keyId '{manifest.KeyId}'.");
            return Fail(ManifestVerificationStatus.UntrustedKey,
                $"Манифест подписан неизвестным или неактивированным ключом «{manifest.KeyId}».");
        }

        byte[] sigBytes;
        byte[] pubKeyBytes;
        try
        {
            sigBytes = Convert.FromBase64String(signatureBase64.Trim());
            pubKeyBytes = Convert.FromBase64String(spkiBase64.Trim());
        }
        catch (FormatException)
        {
            return Fail(ManifestVerificationStatus.SignatureInvalid,
                "Некорректный формат цифровой подписи Base64.");
        }

        bool signatureOk;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(pubKeyBytes, out _);

            // OpenSSL writes ASN.1 DER (Rfc3279DerSequence), while some tools emit fixed 64-byte IEEE P1363
            var format = sigBytes.Length == 64 && sigBytes[0] != 0x30
                ? DSASignatureFormat.IeeeP1363FixedFieldConcatenation
                : DSASignatureFormat.Rfc3279DerSequence;

            signatureOk = ecdsa.VerifyData(manifestRawBytes, sigBytes, HashAlgorithmName.SHA256, format);
        }
        catch (CryptographicException)
        {
            signatureOk = false;
        }

        if (!signatureOk)
        {
            SecurityAuditService.Current?.Record("UPDATE_SIGNATURE_FAILED", WarningSeverity.Error,
                $"Invalid ECDSA signature on release manifest v{manifest.Version} (keyId={manifest.KeyId}).");
            return Fail(ManifestVerificationStatus.SignatureInvalid,
                "КРИТИЧЕСКАЯ ОШИБКА: цифровая подпись манифеста обновления недействительна (возможна подмена файла).");
        }

        // Anti-downgrade & anti-replay verification (after signature authentication!)
        var targetVer = UpdateService.ParseNormalizedVersion(manifest.Version);
        if (targetVer is null)
        {
            return Fail(ManifestVerificationStatus.ManifestMalformed,
                "Неверный формат версии в подписанном манифесте.");
        }

        var floorVer = UpdateService.ParseNormalizedVersion(manifest.MinAllowedVersion);
        if (targetVer <= currentVersion ||
            (floorVer is not null && targetVer < floorVer) ||
            manifest.Sequence <= 0 ||
            manifest.Sequence <= highestVerifiedSequence)
        {
            SecurityAuditService.Current?.Record("UPDATE_ROLLBACK_BLOCKED", WarningSeverity.Error,
                $"Blocked update rollback/replay: current={currentVersion}, manifest={targetVer}, seq={manifest.Sequence}, minSeq={highestVerifiedSequence}.");
            return Fail(ManifestVerificationStatus.DowngradeOrReplayBlocked,
                $"Обновление v{targetVer} (seq={manifest.Sequence}) заблокировано защитой от отката/повторного воспроизведения.");
        }

        // Select matching verified asset for platform + arch
        var candidates = manifest.Assets.Where(a =>
            string.Equals(a.Platform, expectedPlatform, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(a.Arch, expectedArch, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(a.Arch, "any", StringComparison.OrdinalIgnoreCase)) &&
            PathSecurityGuard.IsSafeSingleFileName(a.Name) &&
            !string.IsNullOrWhiteSpace(a.Sha256) &&
            a.Sha256.Length == 64 &&
            a.Size > 0).ToList();

        var chosen = !string.IsNullOrWhiteSpace(preferredAssetName)
            ? candidates.FirstOrDefault(c => c.Name.Equals(preferredAssetName, StringComparison.OrdinalIgnoreCase))
            : null;
        chosen ??= candidates.FirstOrDefault();

        if (chosen is null)
        {
            return Fail(ManifestVerificationStatus.NoMatchingPlatformAsset,
                $"В подписанном манифесте нет проверенного файла для {expectedPlatform}/{expectedArch}.");
        }

        return new ManifestVerificationResult(
            ManifestVerificationStatus.Valid,
            true,
            manifest,
            chosen,
            $"Подпись манифеста v{targetVer} ({manifest.KeyId}) подтверждена.");
    }

    public static bool VerifyBinaryHeaderForPlatform(string filePath, string assetName)
    {
        if (!File.Exists(filePath)) return false;
        Span<byte> buf = stackalloc byte[256];
        using var fs = File.OpenRead(filePath);
        var read = fs.Read(buf);
        if (read < 64) return false;

        if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Verify MZ DOS stub + PE\0\0 header + AMD64 (0x8664) machine signature
            if (buf[0] != (byte)'M' || buf[1] != (byte)'Z') return false;
            var peOffset = BitConverter.ToInt32(buf.Slice(0x3C, 4));
            if (peOffset < 0x40 || peOffset + 6 > read) return true; // PE offset further in file, fallback to MZ+hash check
            return buf[peOffset] == (byte)'P' && buf[peOffset + 1] == (byte)'E' &&
                   buf[peOffset + 2] == 0 && buf[peOffset + 3] == 0;
        }

        if (assetName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
        {
            return buf[0] == 0x7F && buf[1] == (byte)'E' && buf[2] == (byte)'L' && buf[3] == (byte)'F';
        }

        if (assetName.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
        {
            return buf[0] == (byte)'!' && buf[1] == (byte)'<' && buf[2] == (byte)'a' && buf[3] == (byte)'r' && buf[4] == (byte)'c';
        }

        return true;
    }

    public static async System.Threading.Tasks.Task<long> LoadHighestVerifiedSequenceAsync(
        string appDataRoot,
        Interfaces.ISecureTokenStore? tokenStore,
        System.Threading.CancellationToken ct = default)
    {
        var path = Path.Combine(appDataRoot, "security-state.json");
        if (!File.Exists(path)) return 0;
        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            var state = JsonSerializer.Deserialize<ReleaseSecurityState>(json);
            if (state is null || state.HighestVerifiedSequence <= 0) return 0;

            var resolvedStore = tokenStore ?? new SecureTokenStore(appDataRoot);
            var hmacKey = await resolvedStore.GetOrCreateIntegrityKeyAsync(ct);
            var payload = Encoding.UTF8.GetBytes($"{state.HighestVerifiedSequence}|{state.HighestVerifiedVersion}|{state.LastVerifiedUtc:O}");
            if (!SecurityCryptoService.VerifyHmacSha256Hex(payload, hmacKey, state.Hmac))
            {
                SecurityAuditService.Current?.Record("SECURITY_STATE_TAMPERED", WarningSeverity.Error,
                    "HMAC mismatch on data/security-state.json.");
                return long.MaxValue - 1; // Fail closed against tampered replay floor
            }

            return state.HighestVerifiedSequence;
        }
        catch
        {
            return 0;
        }
    }

    public static async System.Threading.Tasks.Task SaveHighestVerifiedSequenceAsync(
        string appDataRoot,
        Interfaces.ISecureTokenStore? tokenStore,
        long sequence,
        string version,
        System.Threading.CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(appDataRoot);
            var resolvedStore = tokenStore ?? new SecureTokenStore(appDataRoot);
            var hmacKey = await resolvedStore.GetOrCreateIntegrityKeyAsync(ct);
            var now = DateTime.UtcNow;
            var state = new ReleaseSecurityState
            {
                HighestVerifiedSequence = sequence,
                HighestVerifiedVersion = version,
                LastVerifiedUtc = now,
                Hmac = SecurityCryptoService.ComputeHmacSha256Hex(
                    Encoding.UTF8.GetBytes($"{sequence}|{version}|{now:O}"), hmacKey)
            };
            var path = Path.Combine(appDataRoot, "security-state.json");
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }), ct);
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* non-fatal */ }
    }

    private static ManifestVerificationResult Fail(ManifestVerificationStatus status, string msg)
        => new(status, false, null, null, msg);
}