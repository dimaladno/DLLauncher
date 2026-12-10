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

            if (manifest is null || string.IsNullOrWhiteSpace(manifest.MinecraftVersion))
                return (false, null, 0, "Повреждённый манифест модпака.");

            var baseName = string.IsNullOrWhiteSpace(manifest.PackName)
                ? Path.GetFileNameWithoutExtension(dlPackPath)
                : manifest.PackName.Trim();

            // Create unique profile name so existing user profiles aren't overwritten unexpectedly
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
                MinecraftVersion = manifest.MinecraftVersion,
                PrimaryLoader = manifest.PrimaryLoader,
                PrimaryLoaderVersion = manifest.PrimaryLoaderVersion,
                SecondaryLoader = manifest.SecondaryLoader,
                SecondaryLoaderVersion = manifest.SecondaryLoaderVersion,
                CustomMaxRamMb = manifest.RecommendedRamMb > 0 ? manifest.RecommendedRamMb : null,
                ProfileDirectoryName = packId
            };

            var targetRoot = Path.GetFullPath(_settings.GetProfileDirectory(newProfile));
            if (!targetRoot.EndsWith(Path.DirectorySeparatorChar))
                targetRoot += Path.DirectorySeparatorChar;
            Directory.CreateDirectory(targetRoot);

            var extracted = 0;
            long extractedBytes = 0;
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                if (!entry.FullName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Length < 0 || extractedBytes + entry.Length > MaxTotalExtractedBytes) continue;

                var relPath = entry.FullName["overrides/".Length..].Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(relPath)) continue;
                var destPath = Path.GetFullPath(Path.Combine(targetRoot, relPath));

                // ZipSlip traversal protection
                if (!destPath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                var parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(parentDir))
                    Directory.CreateDirectory(parentDir);

                entry.ExtractToFile(destPath, overwrite: true);
                extractedBytes += entry.Length;
                extracted++;
            }

            _settings.Config.Profiles.Add(newProfile);
            _settings.Config.SelectedProfileId = newProfile.Id;
            await _settings.SaveAsync(ct);

            return (true, newProfile, extracted,
                $"Модпак «{finalName}» ({manifest.MinecraftVersion} / {manifest.PrimaryLoader}) импортирован ({extracted} файлов)!");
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
