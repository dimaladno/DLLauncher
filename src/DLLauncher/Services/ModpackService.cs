using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

public sealed class DlPackManifest
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; set; } = 1;

    [JsonPropertyName("packName")]
    public string PackName { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = "DL Player";

    [JsonPropertyName("createdUtc")]
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("minecraftVersion")]
    public string MinecraftVersion { get; set; } = "1.21.1";

    [JsonPropertyName("primaryLoader")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoaderType PrimaryLoader { get; set; } = LoaderType.Fabric;

    [JsonPropertyName("primaryLoaderVersion")]
    public string? PrimaryLoaderVersion { get; set; }

    [JsonPropertyName("secondaryLoader")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoaderType? SecondaryLoader { get; set; }

    [JsonPropertyName("secondaryLoaderVersion")]
    public string? SecondaryLoaderVersion { get; set; }

    [JsonPropertyName("recommendedRamMb")]
    public int RecommendedRamMb { get; set; } = 4096;

    [JsonPropertyName("mods")]
    public List<DlPackModEntry> Mods { get; set; } = [];
}

public sealed class DlPackModEntry
{
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class ModpackService
{
    private const long MaxSingleOverrideFileBytes = 25 * 1024 * 1024;   // 25 MB per non-mod file
    private const long MaxTotalPackPayloadBytes = 250 * 1024 * 1024;    // 250 MB export safety cap
    private const long MaxTotalExtractedBytes = 512 * 1024 * 1024;      // 512 MB zip-bomb guard on import

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly ISettingsService _settings;

    public ModpackService(ISettingsService settings)
    {
        _settings = settings;
    }

    public async Task<(bool Success, int ModCount, string Message)> ExportProfileAsync(
        LaunchProfile profile,
        string outputDlPackPath,
        string author,
        CancellationToken ct = default)
    {
        try
        {
            var profileDir = _settings.GetProfileDirectory(profile);
            var outDir = Path.GetDirectoryName(outputDlPackPath);
            if (!string.IsNullOrWhiteSpace(outDir))
                Directory.CreateDirectory(outDir);

            var tmpPath = outputDlPackPath + ".tmp";
            if (File.Exists(tmpPath)) File.Delete(tmpPath);

            var manifest = new DlPackManifest
            {
                FormatVersion = 1,
                PackName = profile.Name,
                Author = string.IsNullOrWhiteSpace(author) ? "DL Player" : author,
                CreatedUtc = DateTime.UtcNow,
                MinecraftVersion = profile.MinecraftVersion,
                PrimaryLoader = profile.PrimaryLoader,
                PrimaryLoaderVersion = profile.PrimaryLoaderVersion,
                SecondaryLoader = profile.SecondaryLoader,
                SecondaryLoaderVersion = profile.SecondaryLoaderVersion,
                RecommendedRamMb = profile.CustomMaxRamMb ?? _settings.Config.Game.MaxRamMb
            };

            long totalBytes = 0;
            var modCount = 0;

            using (var zip = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
            {
                // 1. Package mods/
                var modsDir = Path.Combine(profileDir, "mods");
                if (Directory.Exists(modsDir))
                {
                    foreach (var file in Directory.EnumerateFiles(modsDir))
                    {
                        ct.ThrowIfCancellationRequested();
                        var ext = Path.GetExtension(file).ToLowerInvariant();
                        if (ext is not (".jar" or ".disabled")) continue;

                        var info = new FileInfo(file);
                        if (totalBytes + info.Length > MaxTotalPackPayloadBytes) break;

                        var hash = await ComputeSha256Async(file, ct);
                        manifest.Mods.Add(new DlPackModEntry
                        {
                            FileName = info.Name,
                            SizeBytes = info.Length,
                            Sha256 = hash
                        });

                        zip.CreateEntryFromFile(file, $"overrides/mods/{info.Name}", CompressionLevel.Optimal);
                        totalBytes += info.Length;
                        modCount++;
                    }
                }

                // 2. Package config/, resourcepacks/, shaderpacks/
                foreach (var subDirName in new[] { "config", "resourcepacks", "shaderpacks" })
                {
                    var subDir = Path.Combine(profileDir, subDirName);
                    if (!Directory.Exists(subDir)) continue;

                    foreach (var file in Directory.EnumerateFiles(subDir, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        var info = new FileInfo(file);
                        if (info.Length > MaxSingleOverrideFileBytes) continue;
                        if (totalBytes + info.Length > MaxTotalPackPayloadBytes) break;

                        var rel = Path.GetRelativePath(profileDir, file).Replace('\\', '/');
                        zip.CreateEntryFromFile(file, $"overrides/{rel}", CompressionLevel.Optimal);
                        totalBytes += info.Length;
                    }
                }

                // 3. Write dlpack.json manifest at root
                var manifestEntry = zip.CreateEntry("dlpack.json", CompressionLevel.Optimal);
                await using var ms = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(ms, manifest, JsonOpts, ct);
            }

            File.Move(tmpPath, outputDlPackPath, overwrite: true);
            var sizeMb = new FileInfo(outputDlPackPath).Length / (1024.0 * 1024.0);
            return (true, modCount, $"Сборка «{profile.Name}» экспортирована в .dlpack ({modCount} мод., {sizeMb:F1} МБ).");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(outputDlPackPath + ".tmp")) File.Delete(outputDlPackPath + ".tmp"); } catch { /* ignore */ }
            return (false, 0, $"Ошибка экспорта .dlpack: {ex.Message}");
        }
    }

    public async Task<(bool Success, LaunchProfile? Profile, int ExtractedCount, string Message)> ImportDlPackAsync(
        string dlPackPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(dlPackPath))
            return (false, null, 0, "Файл .dlpack не найден.");

        try
        {
            using var zip = ZipFile.OpenRead(dlPackPath);
            DlPackManifest? manifest = null;

            var manifestEntry = zip.GetEntry("dlpack.json");
            if (manifestEntry is not null)
            {
                await using var s = manifestEntry.Open();
                manifest = await JsonSerializer.DeserializeAsync<DlPackManifest>(s, JsonOpts, ct);
            }
            else if (zip.GetEntry("modrinth.index.json") is { } mrEntry)
            {
                // Native .mrpack (Modrinth modpack) manifest support
                await using var s = mrEntry.Open();
                using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
                var root = doc.RootElement;
                var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                string mcVer = "1.21.4";
                var loader = LoaderType.Fabric;
                string? loaderVer = null;

                if (root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    if (deps.TryGetProperty("minecraft", out var mv)) mcVer = mv.GetString() ?? mcVer;
                    if (deps.TryGetProperty("fabric-loader", out var fl)) { loader = LoaderType.Fabric; loaderVer = fl.GetString(); }
                    else if (deps.TryGetProperty("neoforge", out var nf)) { loader = LoaderType.NeoForge; loaderVer = nf.GetString(); }
                    else if (deps.TryGetProperty("forge", out var fg)) { loader = LoaderType.Forge; loaderVer = fg.GetString(); }
                    else if (deps.TryGetProperty("quilt-loader", out var ql)) { loader = LoaderType.Quilt; loaderVer = ql.GetString(); }
                    else loader = LoaderType.Vanilla;
                }

                manifest = new DlPackManifest
                {
                    FormatVersion = 1,
                    PackName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(dlPackPath) : name!,
                    Author = "Modrinth",
                    MinecraftVersion = mcVer,
                    PrimaryLoader = loader,
                    PrimaryLoaderVersion = loaderVer
                };
            }
            else
            {
                return (false, null, 0, "Файл не является корректным .dlpack или .mrpack (нет манифеста).");
            }

            if (manifest is null || !PathSecurityGuard.IsSafeIdentifier(manifest.MinecraftVersion, 64))
                return (false, null, 0, "Повреждённый или небезопасный манифест модпака.");

            if (!string.IsNullOrWhiteSpace(manifest.PrimaryLoaderVersion) &&
                !PathSecurityGuard.IsSafeIdentifier(manifest.PrimaryLoaderVersion, 64))
            {
                return (false, null, 0, "Некорректная версия загрузчика в манифесте модпака.");
            }

            if (!string.IsNullOrWhiteSpace(manifest.SecondaryLoaderVersion) &&
                !PathSecurityGuard.IsSafeIdentifier(manifest.SecondaryLoaderVersion, 64))
            {
                return (false, null, 0, "Некорректная версия дополнительного загрузчика в модпаке.");
            }

            var rawBase = string.IsNullOrWhiteSpace(manifest.PackName)
                ? Path.GetFileNameWithoutExtension(dlPackPath)
                : manifest.PackName.Trim();
            var baseName = new string(rawBase.Where(c => !char.IsControl(c)).Take(48).ToArray()).Trim();
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "Imported Modpack";

            var finalName = baseName;
            var idx = 2;
            while (_settings.Config.Profiles.Any(p => string.Equals(p.Name, finalName, StringComparison.OrdinalIgnoreCase)))
            {
                finalName = $"{baseName} ({idx++})";
            }

            var packId = $"pack-{Guid.NewGuid():N}"[..16];
            var newProfile = new LaunchProfile
            {
                Id = packId,
                Name = finalName,
                MinecraftVersion = manifest.MinecraftVersion.Trim(),
                PrimaryLoader = manifest.PrimaryLoader,
                PrimaryLoaderVersion = manifest.PrimaryLoaderVersion?.Trim(),
                SecondaryLoader = manifest.SecondaryLoader,
                SecondaryLoaderVersion = manifest.SecondaryLoaderVersion?.Trim(),
                CustomMaxRamMb = manifest.RecommendedRamMb > 0 ? Math.Clamp(manifest.RecommendedRamMb, 512, 65536) : null,
                ProfileDirectoryName = packId
            };

            var targetRoot = Path.GetFullPath(_settings.GetProfileDirectory(newProfile));
            var (extracted, blocked, _) = await PathSecurityGuard.ExtractArchiveSafelyAsync(
                zip,
                targetRoot,
                stripPrefix: "overrides/",
                entryFilter: e => e.FullName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase),
                maxTotalBytes: MaxTotalExtractedBytes,
                maxEntryBytes: MaxSingleOverrideFileBytes,
                maxEntries: 8192,
                blockExecutables: true,
                ct: ct);

            // Verify SHA-256 of extracted mods declared in manifest.Mods
            if (manifest.Mods is { Count: > 0 })
            {
                var modsDir = Path.Combine(targetRoot, "mods");
                foreach (var modEntry in manifest.Mods)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!PathSecurityGuard.IsSafeSingleFileName(modEntry.FileName, ".jar", ".disabled"))
                        return (false, null, 0, $"Небезопасное имя мода в манифесте модпака: {modEntry.FileName}");

                    if (!string.IsNullOrWhiteSpace(modEntry.Sha256) && modEntry.Sha256.Trim().Length == 64)
                    {
                        var modPath = Path.Combine(modsDir, modEntry.FileName);
                        if (File.Exists(modPath))
                        {
                            var actualSha = await ComputeSha256Async(modPath, ct);
                            if (!actualSha.Equals(modEntry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                try { File.Delete(modPath); } catch { }
                                SecurityAuditService.Current?.Record("MODPACK_HASH_MISMATCH", WarningSeverity.Error,
                                    $"Modpack import aborted: SHA-256 mismatch for '{modEntry.FileName}'.");
                                return (false, null, 0,
                                    $"Нарушена контрольная сумма SHA-256 файла «{modEntry.FileName}» — импорт прерван.");
                            }
                        }
                    }
                }
            }

            _settings.Config.Profiles.Add(newProfile);
            _settings.Config.SelectedProfileId = newProfile.Id;
            await _settings.SaveAsync(ct);

            var blockedNote = blocked > 0 ? $" (заблокировано опасных/выходящих записей: {blocked})" : string.Empty;
            return (true, newProfile, extracted,
                $"Модпак «{finalName}» ({newProfile.MinecraftVersion} / {newProfile.PrimaryLoader}) импортирован ({extracted} файлов){blockedNote}!");
        }
        catch (Exception ex)
        {
            return (false, null, 0, $"Ошибка импорта .dlpack: {ex.Message}");
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
