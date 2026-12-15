using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Security;
using Xunit;

namespace DLLauncher.Tests;

public sealed class SecurityOverhaulTests : IDisposable
{
    private readonly string _tempRoot;

    public SecurityOverhaulTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dl-sec-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { /* ignore cleanup lock */ }
    }

    [Fact]
    public async Task Scenario01_TamperedExecutableIsDetected_WhileCleanVersionUpgradeHasNoFalseAlarm()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        var fakeExe = Path.Combine(settings.RootDirectory, "DLLauncher.exe");
        var payload = BuildPe64Payload(1500 * 1024);
        await File.WriteAllBytesAsync(fakeExe, payload);
        var validSha = SecurityCryptoService.ComputeSha256Hex(payload);

        var instDir = Path.Combine(settings.AppDataRoot, "installer");
        Directory.CreateDirectory(instDir);
        var manifestPath = Path.Combine(instDir, "install-manifest.json");

        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
        {
            version = UpdateService.CurrentVersionString,
            exeSha256 = validSha
        }));

        var cleanReport = await AppIntegrityService.RunFullVerificationAsync(settings, settings.TokenStore, fakeExe);
        Assert.False(cleanReport.HasCriticalTamper);
        Assert.True(cleanReport.IsHealthy, cleanReport.Summary);

        // Scenario 1: Corrupt a byte in DLLauncher.exe -> Critical tamper detected!
        payload[512] ^= 0xFF;
        await File.WriteAllBytesAsync(fakeExe, payload);

        var tamperReport = await AppIntegrityService.RunFullVerificationAsync(settings, settings.TokenStore, fakeExe);
        Assert.True(tamperReport.HasCriticalTamper);
        Assert.False(tamperReport.IsHealthy);

        // Scenario 1b: Manifest records a different legitimate version -> NO false tamper alarm
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
        {
            version = "9.9.9",
            exeSha256 = new string('0', 64)
        }));
        var upgradedReport = await AppIntegrityService.RunFullVerificationAsync(settings, settings.TokenStore, fakeExe);
        Assert.False(upgradedReport.HasCriticalTamper);
    }

    [Fact]
    public void Scenario02_And_08_SignedManifestVerifier_RejectsTamper_RevokedKey_UntrustedKey_AndRollback()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiB64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        const string keyId = "dl-test-2026-p256";

        var verifier = new ReleaseManifestVerifier(
            new Dictionary<string, string> { [keyId] = spkiB64 },
            new HashSet<string> { "dl-revoked-old-key" });

        var peHash = new string('a', 64);
        var manifest = new SignedReleaseManifestDto
        {
            SchemaVersion = 1,
            Version = "9.5.0",
            Sequence = 42,
            MinAllowedVersion = "9.0.0",
            PublishedAtUtc = DateTime.UtcNow.ToString("O"),
            KeyId = keyId,
            Assets =
            [
                new SignedReleaseAssetDto
                {
                    Name = "DL-Launcher-Setup.exe",
                    Platform = "windows",
                    Arch = "x64",
                    Size = 2_000_000,
                    Sha256 = peHash
                }
            ]
        };

        var rawManifest = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var sigBytes = ecdsa.SignData(rawManifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var sigB64 = Convert.ToBase64String(sigBytes);

        // Valid signed manifest succeeds
        var ok = verifier.Verify(rawManifest, sigB64, new Version(4, 1, 0), highestVerifiedSequence: 10, "windows", "x64");
        Assert.True(ok.IsValid);
        Assert.Equal(ManifestVerificationStatus.Valid, ok.Status);

        // Missing signature rejected fail-closed
        var missingSig = verifier.Verify(rawManifest, null, new Version(4, 1, 0), 10, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.SignatureMissing, missingSig.Status);

        // Tampered manifest bytes with original signature rejected
        var tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(rawManifest).Replace("9.5.0", "9.9.9"));
        var invalidSig = verifier.Verify(tampered, sigB64, new Version(4, 1, 0), 10, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.SignatureInvalid, invalidSig.Status);

        // Replay / downgrade via monotonic sequence rejected
        var replay = verifier.Verify(rawManifest, sigB64, new Version(4, 1, 0), highestVerifiedSequence: 42, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.DowngradeOrReplayBlocked, replay.Status);

        // Downgrade below current version rejected
        var downgrade = verifier.Verify(rawManifest, sigB64, new Version(9, 6, 0), 10, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.DowngradeOrReplayBlocked, downgrade.Status);

        // Revoked key rejected even before signature math
        manifest.KeyId = "dl-revoked-old-key";
        var revokedBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var revokedSig = Convert.ToBase64String(ecdsa.SignData(revokedBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        var revokedRes = verifier.Verify(revokedBytes, revokedSig, new Version(4, 1, 0), 10, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.KeyRevoked, revokedRes.Status);

        // Unknown / unpinned key rejected
        manifest.KeyId = "evil-unknown-key";
        var unknownBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var unknownSig = Convert.ToBase64String(ecdsa.SignData(unknownBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        var unknownRes = verifier.Verify(unknownBytes, unknownSig, new Version(4, 1, 0), 10, "windows", "x64");
        Assert.Equal(ManifestVerificationStatus.UntrustedKey, unknownRes.Status);
    }

    [Fact]
    public async Task Scenario03_And_09_UpdateService_BlocksTamperedAsset_AndMissingSignature()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiB64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        const string keyId = "dl-test-upd-2026";
        var verifier = new ReleaseManifestVerifier(new Dictionary<string, string> { [keyId] = spkiB64 });

        var goodPe = BuildPe64Payload(1200 * 1024);
        var goodSha = SecurityCryptoService.ComputeSha256Hex(goodPe);
        var badPe = (byte[])goodPe.Clone();
        badPe[300] ^= 0xAA;

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new SignedReleaseManifestDto
        {
            SchemaVersion = 1,
            Version = "9.8.0",
            Sequence = 105,
            MinAllowedVersion = "4.0.0",
            PublishedAtUtc = DateTime.UtcNow.ToString("O"),
            KeyId = keyId,
            Assets =
            [
                new SignedReleaseAssetDto
                {
                    Name = "DL-Launcher-Setup.exe",
                    Platform = "windows",
                    Arch = "x64",
                    Size = goodPe.Length,
                    Sha256 = goodSha
                }
            ]
        });
        var sigB64 = Convert.ToBase64String(
            ecdsa.SignData(manifestBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

        var handler = new StubHttpHandler(req =>
        {
            var u = req.RequestUri!.ToString();
            if (u.EndsWith("dl-release-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) };
            if (u.EndsWith("dl-release-manifest.json.sig", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sigB64) };
            if (u.EndsWith("DL-Launcher-Setup.exe", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(badPe) }; // Tampered payload!
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var upd = new UpdateService(settings, settings.TokenStore, verifier, handler);

        // Missing .sig rejected fail-closed
        var noSigUpdate = new UpdateCheckResult(
            true, "4.1.0", "9.8.0", "", UpdateService.ReleasesPageUrl,
            "https://github.com/dimaladno/DLLauncher/releases/download/v9.8.0/DL-Launcher-Setup.exe",
            "DL-Launcher-Setup.exe", null, goodPe.Length, null,
            "https://github.com/dimaladno/DLLauncher/releases/download/v9.8.0/dl-release-manifest.json",
            null);
        var noSigRes = await upd.DownloadAndApplyUpdateAsync(noSigUpdate);
        Assert.False(noSigRes.Success);
        Assert.False(noSigRes.ShouldExitLauncher);

        // Tampered installer binary rejected on SHA-256 verification
        var signedUpdate = noSigUpdate with
        {
            ManifestSigUrl = "https://github.com/dimaladno/DLLauncher/releases/download/v9.8.0/dl-release-manifest.json.sig"
        };
        var tamperedRes = await upd.DownloadAndApplyUpdateAsync(signedUpdate);
        Assert.False(tamperedRes.Success);
        Assert.False(tamperedRes.ShouldExitLauncher);
        Assert.Contains("SHA-256", tamperedRes.Message, StringComparison.OrdinalIgnoreCase);

        // Verify security-state sequence floor wasn't bumped on failed install
        var seq = await ReleaseManifestVerifier.LoadHighestVerifiedSequenceAsync(settings.AppDataRoot, settings.TokenStore);
        Assert.Equal(0L, seq);

        // Save sequence 105 -> subsequent replay must fail!
        await ReleaseManifestVerifier.SaveHighestVerifiedSequenceAsync(settings.AppDataRoot, settings.TokenStore, 105, "9.8.0");
        var replayRes = await upd.DownloadAndApplyUpdateAsync(signedUpdate);
        Assert.False(replayRes.Success);
        Assert.Contains("повторного воспроизведения", replayRes.Message, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public async Task Scenario04_05_06_ModpackAndPathSecurity_BlockCorruptZip_ZipSlip_Symlinks_Executables_AndZipBombs()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();
        var modpackSvc = new ModpackService(settings);

        // 1. Corrupt archive rejected safely
        var corruptPack = Path.Combine(_tempRoot, "corrupt.dlpack");
        await File.WriteAllBytesAsync(corruptPack, new byte[] { 0x00, 0x01, 0x02, 0xFF, 0xFE });
        var corruptRes = await modpackSvc.ImportDlPackAsync(corruptPack);
        Assert.False(corruptRes.Success);

        // 2. ZipSlip + UNIX Symlink + dangerous executable dropper + valid config inside .dlpack
        var craftedPack = Path.Combine(_tempRoot, "crafted.dlpack");
        using (var zip = ZipFile.Open(craftedPack, ZipArchiveMode.Create))
        {
            var m = zip.CreateEntry("dlpack.json");
            using (var sw = new StreamWriter(m.Open()))
            {
                sw.Write(JsonSerializer.Serialize(new DlPackManifest
                {
                    FormatVersion = 1,
                    PackName = "AuditPack",
                    MinecraftVersion = "1.21.4",
                    PrimaryLoader = LoaderType.Fabric
                }));
            }

            // ZipSlip attempt outside targetRoot
            var slip = zip.CreateEntry("overrides/../../escaped.txt");
            using (var sw = new StreamWriter(slip.Open())) sw.Write("pwned");

            // Dangerous Windows executable dropper inside mods
            var exe = zip.CreateEntry("overrides/mods/dropper.bat");
            using (var sw = new StreamWriter(exe.Open())) sw.Write("@echo evil");

            // Unix symlink entry (S_IFLNK = 0xA000 << 16)
            var sym = zip.CreateEntry("overrides/config/evil_symlink.txt");
            sym.ExternalAttributes = unchecked((int)(0xA000u << 16));
            using (var sw = new StreamWriter(sym.Open())) sw.Write("/etc/passwd");

            // Legitimate config file MUST extract safely
            var ok = zip.CreateEntry("overrides/config/sodium.json");
            using (var sw = new StreamWriter(ok.Open())) sw.Write("{\"vsync\":true}");
        }

        var importRes = await modpackSvc.ImportDlPackAsync(craftedPack);
        Assert.True(importRes.Success, importRes.Message);
        Assert.NotNull(importRes.Profile);

        Assert.False(File.Exists(Path.Combine(settings.RootDirectory, "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(_tempRoot, "escaped.txt")));
        var profDir = settings.GetProfileDirectory(importRes.Profile!);
        Assert.False(File.Exists(Path.Combine(profDir, "mods", "dropper.bat")));
        Assert.False(File.Exists(Path.Combine(profDir, "config", "evil_symlink.txt")));
        Assert.True(File.Exists(Path.Combine(profDir, "config", "sodium.json")));

        // 3. Real decompression byte-counting limits block ZIP bombs regardless of header
        var bombZip = Path.Combine(_tempRoot, "bomb.zip");
        using (var zip = ZipFile.Open(bombZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("big.txt");
            using var s = entry.Open();
            var big = new byte[128 * 1024];
            s.Write(big);
        }
        var bombDest = Path.Combine(_tempRoot, "bomb_out");
        using (var zip = ZipFile.OpenRead(bombZip))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                PathSecurityGuard.ExtractArchiveSafelyAsync(zip, bombDest, maxTotalBytes: 64 * 1024, maxEntryBytes: 64 * 1024));
        }

        // 4. Path traversal guards for remote mod filenames, Java main class, URL schemes, and Version IDs
        Assert.False(PathSecurityGuard.IsSafeSingleFileName("../../evil.jar", ".jar"));
        Assert.False(PathSecurityGuard.IsSafeSingleFileName("CON.jar", ".jar"));
        Assert.True(PathSecurityGuard.IsSafeSingleFileName("sodium-fabric-0.6.5.jar", ".jar"));
        Assert.False(PathSecurityGuard.IsSafeJavaMainClass("net.minecraft.Main; calc"));
        Assert.True(PathSecurityGuard.IsSafeJavaMainClass("net.fabricmc.loader.impl.launch.knot.KnotClient"));
        Assert.False(PathSecurityGuard.IsSafeIdentifier("../1.21.4"));
        Assert.False(UrlSecurityGuard.ValidateHttpsUrl("javascript:alert(1)"));
        Assert.False(UrlSecurityGuard.ValidateHttpsUrl("http://remote-auth.example.com", allowLoopbackHttp: true));
        Assert.False(UrlSecurityGuard.ValidateHttpsUrl("https://user:pass@github.com/dimaladno/DLLauncher"));
        Assert.True(UrlSecurityGuard.ValidateHttpsUrl("http://127.0.0.1:5180", allowLoopbackHttp: true));
    }

    [Fact]
    public async Task Scenario06_TamperedModpackModSha256_IsBlockedOnImport()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();
        var modpackSvc = new ModpackService(settings);

        var dlPack = Path.Combine(_tempRoot, "tampered-mod.dlpack");
        using (var zip = ZipFile.Open(dlPack, ZipArchiveMode.Create))
        {
            var manifestEntry = zip.CreateEntry("dlpack.json");
            using (var sw = new StreamWriter(manifestEntry.Open()))
            {
                sw.Write(JsonSerializer.Serialize(new DlPackManifest
                {
                    FormatVersion = 1,
                    PackName = "HashCheckPack",
                    MinecraftVersion = "1.21.4",
                    Mods =
                    [
                        new DlPackModEntry
                        {
                            FileName = "mod-a.jar",
                            SizeBytes = 12,
                            Sha256 = new string('f', 64)
                        }
                    ]
                }));
            }

            var modEntry = zip.CreateEntry("overrides/mods/mod-a.jar");
            using (var bw = modEntry.Open())
                bw.Write(Encoding.UTF8.GetBytes("tampered-jar"));
        }

        var res = await modpackSvc.ImportDlPackAsync(dlPack);
        Assert.False(res.Success);
        Assert.Contains("SHA-256", res.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Scenario07_AuthRateLimiter_ThrottlesBruteForceAndResetsOnSuccess()
    {
        var clock = DateTime.UtcNow;
        var limiter = new AuthRateLimiter(maxFailuresBeforeLock: 5, window: TimeSpan.FromMinutes(3), () => clock);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(limiter.TryCheckAllowed("ElyBy:player", out _));
            limiter.RecordFailure("ElyBy:player");
        }

        // 6th attempt is throttled
        Assert.False(limiter.TryCheckAllowed("ElyBy:player", out var retry));
        Assert.True(retry.TotalSeconds >= 10);

        // Separate user key unaffected
        Assert.True(limiter.TryCheckAllowed("ElyBy:other", out _));

        // After advancing past cooldown and recording success, limiter resets cleanly
        clock = clock.AddSeconds(30);
        Assert.True(limiter.TryCheckAllowed("ElyBy:player", out _));
        limiter.RecordSuccess("ElyBy:player");
        for (var i = 0; i < 5; i++)
        {
            Assert.True(limiter.TryCheckAllowed("ElyBy:player", out _));
            limiter.RecordFailure("ElyBy:player");
        }
        Assert.False(limiter.TryCheckAllowed("ElyBy:player", out _));
    }

    [Fact]
    public async Task Scenario10_And_11_SecretsScrubbedFromDisk_VaultKeyRotation_EncryptedBackup_AndLogRedaction()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        // Store sensitive API key + account token
        settings.Config.Appearance.Theme = ThemeType.Aurora;
        settings.Config.Launcher.CurseForgeApiKey = "cf-ultra-secret-api-key-987654";
        await settings.SaveAsync();

        // Secrets must NOT appear in plaintext on disk config.json or .bak
        var onDiskJson = await File.ReadAllTextAsync(settings.ConfigFilePath);
        Assert.DoesNotContain("cf-ultra-secret-api-key-987654", onDiskJson);
        Assert.True(File.Exists(settings.ConfigFilePath + ".hmac"));

        // Hydrated seamlessly back from encrypted vault when reloading SettingsService
        var reloaded = new SettingsService(_tempRoot);
        await reloaded.LoadAsync();
        Assert.Equal("cf-ultra-secret-api-key-987654", reloaded.Config.Launcher.CurseForgeApiKey);

        // Vault Key Rotation preserves both accounts and API secrets across versions
        await reloaded.TokenStore.SaveTokensAsync("acc-ms-1", new AuthTokens { AccessToken = "tok-abc-123" });
        var verBefore = 1;
        var rotatedVer = await reloaded.TokenStore.RotateVaultKeyAsync();
        Assert.True(rotatedVer > verBefore);
        var tokAfter = await reloaded.TokenStore.GetTokensAsync("acc-ms-1");
        Assert.Equal("tok-abc-123", tokAfter?.AccessToken);
        Assert.Equal("cf-ultra-secret-api-key-987654", await reloaded.TokenStore.GetSecretAsync("service:curseforge"));

        // PBKDF2-SHA256 password hashing verification
        var hashed = SecurityCryptoService.HashSecret("MyStrongPass!42");
        Assert.StartsWith("pbkdf2-sha256$v1$600000$", hashed);
        Assert.True(SecurityCryptoService.VerifySecret("MyStrongPass!42", hashed));
        Assert.False(SecurityCryptoService.VerifySecret("WrongPass", hashed));

        // AES-256-GCM encrypted backup roundtrip + wrong passphrase + tamper rejection
        var encPath = Path.Combine(_tempRoot, "settings.dlbackup");
        await reloaded.ExportEncryptedBackupAsync(encPath, "StrongPass#2026");
        var encBytes = await File.ReadAllBytesAsync(encPath);
        Assert.DoesNotContain("cf-ultra-secret-api-key-987654", Encoding.UTF8.GetString(encBytes));

        var wrongPassRes = await reloaded.ImportEncryptedBackupAsync(encPath, "WrongPassword#2026");
        Assert.False(wrongPassRes.Success);

        var tamperedEnc = (byte[])encBytes.Clone();
        tamperedEnc[^1] ^= 0x55;
        var tamperedEncPath = Path.Combine(_tempRoot, "tampered.dlbackup");
        await File.WriteAllBytesAsync(tamperedEncPath, tamperedEnc);
        var tamperDecRes = await reloaded.ImportEncryptedBackupAsync(tamperedEncPath, "StrongPass#2026");
        Assert.False(tamperDecRes.Success);

        await reloaded.ResetToDefaultsAsync();
        var goodRestore = await reloaded.ImportEncryptedBackupAsync(encPath, "StrongPass#2026");
        Assert.True(goodRestore.Success, goodRestore.Message);
        Assert.Equal(ThemeType.Aurora, reloaded.Config.Appearance.Theme);
        Assert.Equal("cf-ultra-secret-api-key-987654", reloaded.Config.Launcher.CurseForgeApiKey);

        // Log redaction strips tokens/Bearer/passwords/URL query codes
        var rawLog = "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig url=https://site/cb?code=secret123&state=ok --accessToken myTok {\"password\":\"hunter2\"}";
        var redacted = SensitiveDataRedactor.Redact(rawLog);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", redacted);
        Assert.DoesNotContain("secret123", redacted);
        Assert.DoesNotContain("myTok", redacted);
        Assert.DoesNotContain("hunter2", redacted);
    }

    [Fact]
    public async Task Scenario12_SecurityAuditLog_DetectsTamperAndMaintainsHashChain()
    {
        var logDir = Path.Combine(_tempRoot, "audit-logs");
        var audit = new SecurityAuditService(logDir, registerAsCurrent: false);
        audit.Record("AUTH_SUCCESS", WarningSeverity.Info, "Player test logged in.");
        audit.Record("UPDATE_VERIFIED_AND_STAGED", WarningSeverity.Info, "Verified v4.2.0");

        var okCheck = audit.VerifyChain();
        Assert.True(okCheck.IsIntact, okCheck.Summary);
        Assert.Equal(2, okCheck.TotalEntries);

        // Tamper one character in the JSONL audit log -> broken hash chain detected
        var text = await File.ReadAllTextAsync(audit.AuditFilePath);
        await File.WriteAllTextAsync(audit.AuditFilePath, text.Replace("Player test", "Player evil"));

        var badCheck = audit.VerifyChain();
        Assert.False(badCheck.IsIntact);
        Assert.Equal(1, badCheck.InvalidLineNumber);
    }

    private static byte[] BuildPe64Payload(int size)
    {
        var buf = new byte[size];
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        buf[0x3C] = 0x80;
        buf[0x80] = (byte)'P';
        buf[0x81] = (byte)'E';
        buf[0x84] = 0x64;
        buf[0x85] = 0x86;
        return buf;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}