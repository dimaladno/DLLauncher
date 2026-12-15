using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

public sealed class VersionService : IVersionService
{
    public const string MojangManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    public const string MojangLibrariesBaseUrl = "https://libraries.minecraft.net/";
    public const string MojangAssetsBaseUrl = "https://resources.download.minecraft.net/";

    private readonly IDownloadService _downloads;
    private readonly ISettingsService _settings;

    private IReadOnlyList<MinecraftVersionEntry>? _memoryCache;

    public VersionService(IDownloadService downloads, ISettingsService settings)
    {
        _downloads = downloads;
        _settings = settings;
    }

    public async Task<IReadOnlyList<MinecraftVersionEntry>> GetVersionsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _memoryCache is { Count: > 0 })
            return _memoryCache;

        var versionsDir = Path.Combine(_settings.Config.Game.GameDirectory, "versions");

        try
        {
            var maxAge = forceRefresh ? TimeSpan.Zero : TimeSpan.FromHours(4);
            var json = await _downloads.GetStringCachedAsync(MojangManifestUrl, "mojang-version-manifest-v2", maxAge, ct);
            var manifest = JsonSerializer.Deserialize<PistonManifestDto>(json)
                           ?? throw new InvalidDataException("Invalid Mojang version manifest JSON.");

            var list = manifest.Versions.Select(v => new MinecraftVersionEntry
            {
                Id = v.Id,
                Type = v.Type switch
                {
                    "release" => VersionType.Release,
                    "snapshot" => VersionType.Snapshot,
                    "old_beta" => VersionType.OldBeta,
                    "old_alpha" => VersionType.OldAlpha,
                    _ => VersionType.Snapshot
                },
                Url = v.Url,
                ReleaseTime = v.ReleaseTime,
                Sha1 = v.Sha1,
                IsInstalled = File.Exists(Path.Combine(versionsDir, v.Id, $"{v.Id}.jar"))
            }).ToList();

            _memoryCache = list;
            return list;
        }
        catch when (!ct.IsCancellationRequested)
        {
            // Offline fallback: return locally installed versions from versions/ so offline play never breaks
            var localList = ScanLocalInstalledVersions(versionsDir);
            if (localList.Count > 0)
            {
                _memoryCache = localList;
                return localList;
            }
            throw;
        }
    }

    private static List<MinecraftVersionEntry> ScanLocalInstalledVersions(string versionsDir)
    {
        var result = new List<MinecraftVersionEntry>();
        if (!Directory.Exists(versionsDir)) return result;

        foreach (var dir in Directory.EnumerateDirectories(versionsDir))
        {
            var id = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(id)) continue;
            var jsonFile = Path.Combine(dir, $"{id}.json");
            if (!File.Exists(jsonFile)) continue;

            result.Add(new MinecraftVersionEntry
            {
                Id = id,
                Type = VersionType.Release,
                Url = string.Empty,
                ReleaseTime = File.GetLastWriteTimeUtc(jsonFile),
                IsInstalled = true
            });
        }

        return result.OrderByDescending(v => v.ReleaseTime).ToList();
    }

    public async Task<VersionDetailsDto?> GetVersionDetailsAsync(string versionId, CancellationToken ct = default)
    {
        if (!PathSecurityGuard.IsSafeIdentifier(versionId, 96))
            return null;

        var versionsRoot = Path.Combine(_settings.Config.Game.GameDirectory, "versions");
        var versionsDir = Path.Combine(versionsRoot, versionId.Trim());
        if (!PathSecurityGuard.IsPathInside(versionsRoot, versionsDir))
            return null;
        var localJsonPath = Path.Combine(versionsDir, $"{versionId.Trim()}.json");

        if (File.Exists(localJsonPath))
        {
            try
            {
                var localJson = await File.ReadAllTextAsync(localJsonPath, ct);
                var localDto = JsonSerializer.Deserialize<VersionDetailsDto>(localJson);
                if (localDto is not null)
                    return localDto;
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                LauncherLogger.Current?.Warn("Versions", $"Повреждённый локальный манифест {versionId}.json — загружаю заново: {ex.Message}");
            }
        }

        var versions = await GetVersionsAsync(false, ct);
        var entry = versions.FirstOrDefault(v => string.Equals(v.Id, versionId, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var json = await _downloads.GetStringCachedAsync(entry.Url, $"mc-version-json-{versionId}", TimeSpan.FromDays(7), ct);
        Directory.CreateDirectory(versionsDir);
        await File.WriteAllTextAsync(localJsonPath, json, ct);

        return JsonSerializer.Deserialize<VersionDetailsDto>(json);
    }

    public async Task<string> EnsureClientInstalledAsync(
        VersionDetailsDto details,
        string gameDir,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var versionDir = Path.Combine(gameDir, "versions", details.Id);
        Directory.CreateDirectory(versionDir);

        var clientJarPath = Path.Combine(versionDir, $"{details.Id}.jar");
        var downloadQueue = new List<DownloadItem>();

        // 1. Client JAR
        if (details.Downloads?.Client is { Url.Length: > 0 } clientDl)
        {
            downloadQueue.Add(new DownloadItem
            {
                Url = clientDl.Url,
                DestinationPath = clientJarPath,
                ExpectedSha1 = clientDl.Sha1,
                ExpectedSize = clientDl.Size,
                DisplayName = $"{details.Id}.jar"
            });
        }

        // 2. Libraries + Natives
        var librariesDir = Path.Combine(gameDir, "libraries");
        var libs = ResolveLibraries(details);
        foreach (var lib in libs)
        {
            if (string.IsNullOrWhiteSpace(lib.Url)) continue;
            downloadQueue.Add(new DownloadItem
            {
                Url = lib.Url,
                DestinationPath = PathSecurityGuard.IsPathInside(librariesDir, Path.Combine(librariesDir, lib.RelativePath.Replace('/', Path.DirectorySeparatorChar)))
                    ? Path.Combine(librariesDir, lib.RelativePath.Replace('/', Path.DirectorySeparatorChar))
                    : throw new InvalidOperationException($"Unsafe library path rejected: {lib.RelativePath}"),
                ExpectedSha1 = lib.Sha1,
                ExpectedSize = lib.Size,
                DisplayName = lib.Name
            });
        }

        if (downloadQueue.Count > 0)
        {
            await _downloads.DownloadBatchAsync(downloadQueue, $"Библиотеки и клиент {details.Id}", progress, ct);
        }

        // 3. Asset index & Asset objects
        if (details.AssetIndex is { Url.Length: > 0 } assetIdx)
        {
            var indexesDir = Path.Combine(gameDir, "assets", "indexes");
            Directory.CreateDirectory(indexesDir);
            var indexPath = Path.Combine(indexesDir, $"{assetIdx.Id}.json");

            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = assetIdx.Url,
                DestinationPath = indexPath,
                ExpectedSha1 = assetIdx.Sha1,
                ExpectedSize = assetIdx.Size,
                DisplayName = $"asset-index-{assetIdx.Id}.json"
            }, progress, ct);

            var indexJson = await File.ReadAllTextAsync(indexPath, ct);
            var assetIndex = JsonSerializer.Deserialize<AssetObjectsIndexDto>(indexJson);

            if (assetIndex is { Objects.Count: > 0 })
            {
                var objectsDir = Path.Combine(gameDir, "assets", "objects");
                var assetDownloads = new List<DownloadItem>();

                foreach (var (logicalName, obj) in assetIndex.Objects)
                {
                    if (string.IsNullOrWhiteSpace(obj.Hash) || obj.Hash.Length < 2) continue;
                    var prefix = obj.Hash[..2];
                    var target = Path.Combine(objectsDir, prefix, obj.Hash);
                    if (File.Exists(target) && new FileInfo(target).Length == obj.Size)
                        continue;

                    assetDownloads.Add(new DownloadItem
                    {
                        Url = $"{MojangAssetsBaseUrl}{prefix}/{obj.Hash}",
                        DestinationPath = target,
                        ExpectedSha1 = obj.Hash,
                        ExpectedSize = obj.Size,
                        DisplayName = logicalName
                    });
                }

                if (assetDownloads.Count > 0)
                {
                    await _downloads.DownloadBatchAsync(assetDownloads, $"Ассеты Minecraft ({assetDownloads.Count})", progress, ct);
                }
            }
        }

        return clientJarPath;
    }

    public IReadOnlyList<ResolvedLibrary> ResolveLibraries(VersionDetailsDto details)
    {
        var result = new List<ResolvedLibrary>();
        var currentOs = GetMojangOsName();

        foreach (var lib in details.Libraries)
        {
            if (!EvaluateRules(lib.Rules, currentOs))
                continue;

            // Main artifact
            if (lib.Downloads?.Artifact is { Url.Length: > 0 } artifact)
            {
                var relPath = !string.IsNullOrWhiteSpace(artifact.Path)
                    ? artifact.Path
                    : MavenCoordinateToPath(lib.Name);

                result.Add(new ResolvedLibrary
                {
                    Name = lib.Name,
                    RelativePath = relPath,
                    Url = artifact.Url,
                    Sha1 = artifact.Sha1,
                    Size = artifact.Size,
                    IsNative = false
                });
            }
            else if (!string.IsNullOrWhiteSpace(lib.Name))
            {
                // Mod loaders (Fabric/Quilt/Forge) often specify Maven name + base url
                var relPath = MavenCoordinateToPath(lib.Name);
                var baseUrl = string.IsNullOrWhiteSpace(lib.Url) ? MojangLibrariesBaseUrl : lib.Url;
                if (!baseUrl.EndsWith('/')) baseUrl += "/";

                result.Add(new ResolvedLibrary
                {
                    Name = lib.Name,
                    RelativePath = relPath,
                    Url = baseUrl + relPath,
                    IsNative = false
                });
            }

            // Native classifier artifact (legacy / LWJGL natives)
            if (lib.Natives is not null &&
                lib.Natives.TryGetValue(currentOs, out var classifierTemplate) &&
                lib.Downloads?.Classifiers is not null)
            {
                var archBits = Environment.Is64BitOperatingSystem ? "64" : "32";
                var classifier = classifierTemplate.Replace("${arch}", archBits, StringComparison.Ordinal);
                if (lib.Downloads.Classifiers.TryGetValue(classifier, out var nativeArtifact) &&
                    !string.IsNullOrWhiteSpace(nativeArtifact.Url))
                {
                    var relPath = !string.IsNullOrWhiteSpace(nativeArtifact.Path)
                        ? nativeArtifact.Path
                        : MavenCoordinateToPath(lib.Name, classifier);

                    result.Add(new ResolvedLibrary
                    {
                        Name = $"{lib.Name}:{classifier}",
                        RelativePath = relPath,
                        Url = nativeArtifact.Url,
                        Sha1 = nativeArtifact.Sha1,
                        Size = nativeArtifact.Size,
                        IsNative = true
                    });
                }
            }
        }

        return result;
    }

    public static string MavenCoordinateToPath(string coordinate, string? classifierOverride = null)
    {
        // Format: group:artifact:version[:classifier][@ext]
        var ext = "jar";
        var main = coordinate;
        var atIndex = main.IndexOf('@');
        if (atIndex >= 0)
        {
            ext = main[(atIndex + 1)..];
            main = main[..atIndex];
        }

        var parts = main.Split(':');
        if (parts.Length < 3) return coordinate;

        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = classifierOverride ?? (parts.Length >= 4 ? parts[3] : null);

        var fileName = string.IsNullOrWhiteSpace(classifier)
            ? $"{artifact}-{version}.{ext}"
            : $"{artifact}-{version}-{classifier}.{ext}";

        return $"{group}/{artifact}/{version}/{fileName}";
    }

    public static string GetMojangOsName()
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "osx";
        return "linux";
    }

    public static bool EvaluateRules(List<LibraryRuleDto>? rules, string currentOs)
    {
        if (rules is null || rules.Count == 0)
            return true;

        var allowed = false;
        var isX86 = RuntimeInformation.OSArchitecture == Architecture.X86;

        foreach (var rule in rules)
        {
            var matches = true;
            if (rule.Os is not null)
            {
                if (!string.IsNullOrWhiteSpace(rule.Os.Name) &&
                    !string.Equals(rule.Os.Name, currentOs, StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                }

                if (!string.IsNullOrWhiteSpace(rule.Os.Arch))
                {
                    var wantsX86 = string.Equals(rule.Os.Arch, "x86", StringComparison.OrdinalIgnoreCase);
                    if (wantsX86 != isX86)
                        matches = false;
                }
            }

            if (matches)
                allowed = string.Equals(rule.Action, "allow", StringComparison.OrdinalIgnoreCase);
        }

        return allowed;
    }
}
