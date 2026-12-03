using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Loaders;

public sealed class FabricProvider : ILoaderProvider
{
    private const string MetaBaseUrl = "https://meta.fabricmc.net/v2";

    private readonly IDownloadService _downloads;
    private readonly IVersionService _versions;

    public LoaderType LoaderType => LoaderType.Fabric;
    public string DisplayName => "Fabric";
    public string Description => "Лёгкий и быстрый модульный загрузчик через Fabric Meta API с поддержкой Yarn.";
    public bool SupportsClient => true;
    public bool SupportsServer => true;

    public FabricProvider(IDownloadService downloads, IVersionService versions)
    {
        _downloads = downloads;
        _versions = versions;
    }

    public bool CanStackWith(LoaderType primaryLoader) => false;

    public async Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        try
        {
            var url = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}";
            var json = await _downloads.GetStringCachedAsync(url, $"fabric-loader-{mcVersion}", TimeSpan.FromHours(2), ct);
            var entries = JsonSerializer.Deserialize<List<FabricLoaderEntryDto>>(json) ?? [];

            return entries.Select((e, index) => new LoaderVersionInfo
            {
                Loader = LoaderType.Fabric,
                MinecraftVersion = mcVersion,
                LoaderVersion = e.Loader.Version,
                DisplayName = $"Fabric {e.Loader.Version}" + (e.Loader.Stable ? "" : " (beta)"),
                Channel = e.Loader.Stable ? "Stable" : "Beta",
                IsRecommended = index == 0 && e.Loader.Stable,
                IsCompatible = true,
                MetadataUrl = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(e.Loader.Version)}/profile/json",
                ExtraInfo = e.Intermediary?.Version
            }).ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<string>> GetMappingsAsync(string mcVersion, CancellationToken ct = default)
    {
        try
        {
            var url = $"{MetaBaseUrl}/versions/yarn/{Uri.EscapeDataString(mcVersion)}";
            var json = await _downloads.GetStringCachedAsync(url, $"fabric-yarn-{mcVersion}", TimeSpan.FromHours(6), ct);
            var yarns = JsonSerializer.Deserialize<List<FabricYarnDto>>(json) ?? [];
            return yarns.Select(y => y.Version).Take(25).ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task<LoaderInstallResult> InstallAsync(
        LoaderInstallRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var mcVersion = request.MinecraftVersion;
        var loaderVersion = request.SelectedLoader.LoaderVersion;

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            var available = await GetAvailableVersionsAsync(mcVersion, ct);
            loaderVersion = available.FirstOrDefault()?.LoaderVersion ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Fabric не поддерживает версию Minecraft {mcVersion}."
            };
        }

        var profileUrl = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        var profileJson = await _downloads.GetStringCachedAsync(
            profileUrl,
            $"fabric-profile-{mcVersion}-{loaderVersion}",
            TimeSpan.FromDays(14),
            ct);

        var profileDetails = JsonSerializer.Deserialize<VersionDetailsDto>(profileJson);
        if (profileDetails is null)
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = "Не удалось разобрать профиль Fabric Meta API."
            };
        }

        var versionId = string.IsNullOrWhiteSpace(profileDetails.Id)
            ? $"fabric-loader-{loaderVersion}-{mcVersion}"
            : profileDetails.Id;

        var versionDir = Path.Combine(request.GameDirectory, "versions", versionId);
        Directory.CreateDirectory(versionDir);
        var jsonPath = Path.Combine(versionDir, $"{versionId}.json");
        await File.WriteAllTextAsync(jsonPath, profileJson, ct);

        var resolvedLibs = _versions.ResolveLibraries(profileDetails).ToList();

        // Optional Yarn mapping artifact if explicitly selected by user
        if (!string.IsNullOrWhiteSpace(request.YarnVersion))
        {
            var yarnCoord = $"net.fabricmc:yarn:{request.YarnVersion}:v2";
            var yarnPath = VersionService.MavenCoordinateToPath(yarnCoord);
            resolvedLibs.Add(new ResolvedLibrary
            {
                Name = yarnCoord,
                RelativePath = yarnPath,
                Url = $"https://maven.fabricmc.net/{yarnPath}"
            });
        }

        var librariesDir = Path.Combine(request.GameDirectory, "libraries");
        var downloadItems = resolvedLibs.Select(l => new DownloadItem
        {
            Url = l.Url,
            DestinationPath = Path.Combine(librariesDir, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
            ExpectedSha1 = l.Sha1,
            ExpectedSize = l.Size,
            DisplayName = l.Name
        }).ToList();

        await _downloads.DownloadBatchAsync(downloadItems, $"Библиотеки Fabric {loaderVersion}", progress, ct);

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = versionId,
            VersionJsonPath = jsonPath,
            MainClass = profileDetails.MainClass,
            Libraries = resolvedLibs
        };
    }

    public async Task<string?> PrepareServerJarAsync(
        string mcVersion,
        string? loaderVersion,
        string serverDirectory,
        string? javaExecutable,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            var versions = await GetAvailableVersionsAsync(mcVersion, ct);
            loaderVersion = versions.FirstOrDefault()?.LoaderVersion;
            if (string.IsNullOrWhiteSpace(loaderVersion)) return null;
        }

        var installersJson = await _downloads.GetStringCachedAsync(
            $"{MetaBaseUrl}/versions/installer",
            "fabric-installers",
            TimeSpan.FromHours(12),
            ct);
        var installers = JsonSerializer.Deserialize<List<FabricInstallerDto>>(installersJson) ?? [];
        var installerVer = installers.FirstOrDefault(i => i.Stable)?.Version ?? installers.FirstOrDefault()?.Version ?? "1.0.1";

        var serverJarUrl = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(loaderVersion)}/{Uri.EscapeDataString(installerVer)}/server/jar";
        Directory.CreateDirectory(serverDirectory);
        var destPath = Path.Combine(serverDirectory, "fabric-server-launch.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = serverJarUrl,
            DestinationPath = destPath,
            DisplayName = $"Fabric Server {mcVersion} ({loaderVersion})"
        }, progress, ct);

        return destPath;
    }

    private sealed class FabricLoaderEntryDto
    {
        [JsonPropertyName("loader")]
        public FabricLoaderMetaDto Loader { get; set; } = new();

        [JsonPropertyName("intermediary")]
        public FabricIntermediaryDto? Intermediary { get; set; }
    }

    private sealed class FabricLoaderMetaDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("stable")]
        public bool Stable { get; set; }
    }

    private sealed class FabricIntermediaryDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;
    }

    private sealed class FabricYarnDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;
    }

    private sealed class FabricInstallerDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("stable")]
        public bool Stable { get; set; }
    }
}
