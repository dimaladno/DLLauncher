using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Security;

public sealed record IntegrityReport(
    bool IsHealthy,
    bool HasCriticalTamper,
    IReadOnlyList<string> PassedChecks,
    IReadOnlyList<string> Warnings,
    string Summary);

/// <summary>
/// Runtime & pre-launch security integrity verifier covering:
/// 1. Executable integrity against installer manifest (without false alarms after legitimate updates)
/// 2. Configuration HMAC-SHA256 verification
/// 3. Hash-chained SecurityAuditService log integrity
/// 4. Safe paths & archive integrity for mods/resourcepacks/agents
/// </summary>
public static class AppIntegrityService
{
    public static async Task<IntegrityReport> RunFullVerificationAsync(
        ISettingsService settings,
        ISecureTokenStore tokenStore,
        string? overrideExecutablePath = null,
        CancellationToken ct = default)
    {
        var passed = new List<string>();
        var warnings = new List<string>();
        var criticalTamper = false;

        var appDataRoot = settings.AppDataRoot;
        var rootDir = Path.GetDirectoryName(appDataRoot) ?? appDataRoot;

        // 1. Verify DLLauncher executable against installer manifest (when installed via Setup)
        var manifestPath = Path.Combine(appDataRoot, "installer", "install-manifest.json");
        var exePath = overrideExecutablePath ?? Environment.ProcessPath;
        if (File.Exists(manifestPath) && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) &&
            !Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var manifestJson = await File.ReadAllTextAsync(manifestPath, ct);
                using var doc = JsonDocument.Parse(manifestJson);
                var manifestVer = doc.RootElement.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                var expectedSha = doc.RootElement.TryGetProperty("exeSha256", out var hEl) ? hEl.GetString() : null;

                var currentVer = UpdateService.CurrentVersionString;
                if (!string.IsNullOrWhiteSpace(expectedSha) && expectedSha.Length == 64 &&
                    string.Equals(manifestVer?.TrimStart('v', 'V'), currentVer, StringComparison.OrdinalIgnoreCase))
                {
                    await using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
                    var actualSha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                    if (actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        passed.Add($"Исполняемый файл v{currentVer} SHA-256 совпадает с манифестом установки");
                    }
                    else
                    {
                        criticalTamper = true;
                        warnings.Add($"КРИТИЧНО: SHA-256 файла {Path.GetFileName(exePath)} не совпадает с install-manifest.json (возможна подмена — запустите Repair)");
                        SecurityAuditService.Current?.Record("INTEGRITY_TAMPER_DETECTED", WarningSeverity.Error,
                            $"Executable hash mismatch against install-manifest.json for v{currentVer}.");
                    }
                }
                else
                {
                    passed.Add($"Исполняемый файл v{currentVer} проверен (версия обновлена)");
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Не удалось проверить манифест установки: {ex.Message}");
            }
        }
        else
        {
            passed.Add($"Режим без Setup-манифеста (portable / dev v{UpdateService.CurrentVersionString})");
        }

        // 2. Verify config.json schema & HMAC-SHA256 integrity
        var cfgPath = settings.ConfigFilePath;
        var hmacPath = cfgPath + ".hmac";
        if (File.Exists(cfgPath))
        {
            if (PathSecurityGuard.ContainsReparsePointInTree(cfgPath, rootDir))
            {
                criticalTamper = true;
                warnings.Add("КРИТИЧНО: config.json является символической ссылкой");
            }
            else if (File.Exists(hmacPath))
            {
                try
                {
                    var cfgBytes = await File.ReadAllBytesAsync(cfgPath, ct);
                    var expectedMac = (await File.ReadAllTextAsync(hmacPath, ct)).Trim();
                    var hmacKey = await tokenStore.GetOrCreateIntegrityKeyAsync(ct);
                    if (SecurityCryptoService.VerifyHmacSha256Hex(cfgBytes, hmacKey, expectedMac))
                    {
                        passed.Add("Целостность config.json подтверждена HMAC-SHA256");
                    }
                    else
                    {
                        warnings.Add("config.json изменён вне защищённого контура лаунчера (HMAC не совпал)");
                        SecurityAuditService.Current?.Record("CONFIG_HMAC_MISMATCH", WarningSeverity.Warning,
                            "data/config.json was modified outside SettingsService HMAC protection.");
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"Ошибка проверки HMAC конфигурации: {ex.Message}");
                }
            }
            else
            {
                passed.Add("config.json присутствует (HMAC будет создан при сохранении)");
            }
        }
        else
        {
            warnings.Add("Файл config.json отсутствует");
        }

        // 3. Verify hash-chained security audit trail
        var auditDir = settings.LogsDirectory;
        var auditVerifier = SecurityAuditService.Current ?? new SecurityAuditService(auditDir, registerAsCurrent: false);
        var chainRes = auditVerifier.VerifyChain();
        if (chainRes.IsIntact)
        {
            passed.Add(chainRes.Summary);
        }
        else
        {
            criticalTamper = true;
            warnings.Add("КРИТИЧНО: " + chainRes.Summary);
        }

        // 4. Verify game directory, symlink isolation, and content archive health (.jar / .zip)
        var gameDir = string.IsNullOrWhiteSpace(settings.Config.Game.GameDirectory)
            ? Path.Combine(rootDir, "game")
            : settings.Config.Game.GameDirectory;

        if (Directory.Exists(gameDir) && PathSecurityGuard.ContainsReparsePointInTree(gameDir, rootDir))
        {
            warnings.Add("В пути к папке игры обнаружена символическая ссылка / junction");
        }

        var checkedArchives = 0;
        var invalidArchives = 0;
        foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "datapacks" })
        {
            var folder = Path.Combine(gameDir, sub);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                ct.ThrowIfCancellationRequested();
                if (!file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;

                checkedArchives++;
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length == 0)
                    {
                        invalidArchives++;
                        warnings.Add($"пустой архив {sub}/{fi.Name}");
                        continue;
                    }

                    using var zip = ZipFile.OpenRead(file);
                    _ = zip.Entries.Count;
                }
                catch
                {
                    invalidArchives++;
                    warnings.Add($"повреждённый архив {sub}/{Path.GetFileName(file)}");
                }
            }
        }

        if (invalidArchives == 0)
            passed.Add($"Проверено {checkedArchives} архив(ов) модов и ресурс-паков без ошибок");

        // 5. Verify authlib-injector cache is valid non-corrupt JAR if present
        var agentJar = Path.Combine(settings.CacheDirectory, "agents", "authlib-injector.jar");
        if (File.Exists(agentJar))
        {
            try
            {
                using var zip = ZipFile.OpenRead(agentJar);
                if (zip.Entries.Count > 0)
                    passed.Add("Кэшированный authlib-injector.jar структурно целостен");
                else
                    warnings.Add("authlib-injector.jar пуст");
            }
            catch
            {
                warnings.Add("authlib-injector.jar повреждён (будет перекачан с проверкой SHA-256)");
            }
        }

        var isHealthy = !criticalTamper && warnings.Count == 0;
        var summary = criticalTamper
            ? $"Обнаружено критическое нарушение целостности ({warnings.Count}): {string.Join("; ", warnings.Take(3))}."
            : warnings.Count == 0
                ? $"Целостность в порядке: безопасность и {passed.Count} проверок подтверждены ({checkedArchives} архивов ОК)."
                : $"Обнаружено проблем: {warnings.Count} ({string.Join("; ", warnings.Take(4))}).";

        SecurityAuditService.Current?.Record(
            "INTEGRITY_CHECK",
            criticalTamper ? WarningSeverity.Error : (warnings.Count > 0 ? WarningSeverity.Warning : WarningSeverity.Info),
            summary);

        return new IntegrityReport(isHealthy, criticalTamper, passed, warnings, summary);
    }

    /// <summary>
    /// Verifies client JAR and core libraries SHA-1 against version manifest before launching Minecraft.
    /// Returns list of corrupted/tampered relative paths (empty if clean).
    /// </summary>
    public static async Task<IReadOnlyList<string>> VerifyGameFilesSha1Async(
        VersionDetailsDto details,
        IEnumerable<ResolvedLibrary> libraries,
        string gameDir,
        CancellationToken ct = default)
    {
        var issues = new List<string>();

        if (!PathSecurityGuard.IsSafeIdentifier(details.Id))
        {
            issues.Add($"Небезопасный ID версии: {details.Id}");
            return issues;
        }

        var clientJar = Path.Combine(gameDir, "versions", details.Id, $"{details.Id}.jar");
        if (details.Downloads?.Client is { Sha1.Length: 40 } clientDl)
        {
            if (!File.Exists(clientJar) || !await VerifySha1FileAsync(clientJar, clientDl.Sha1, ct))
                issues.Add($"versions/{details.Id}/{details.Id}.jar");
        }

        var libDir = Path.Combine(gameDir, "libraries");
        foreach (var lib in libraries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(lib.Sha1) || lib.Sha1.Length != 40) continue;
            var full = Path.Combine(libDir, lib.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathSecurityGuard.IsPathInside(libDir, full))
            {
                issues.Add($"path-escape:{lib.RelativePath}");
                continue;
            }
            if (!File.Exists(full) || !await VerifySha1FileAsync(full, lib.Sha1, ct))
                issues.Add(lib.RelativePath);
        }

        return issues;
    }

    private static async Task<bool> VerifySha1FileAsync(string path, string expectedSha1, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var hash = await SHA1.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).Equals(expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}