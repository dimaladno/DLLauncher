using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Loaders;

public sealed class QuiltProvider : ILoaderProvider
{
    private const string MetaBaseUrl = "https://meta.quiltmc.org/v3";
    private const string QuiltInstallerMavenXml = "https://maven.quiltmc.org/repository/release/org/quiltmc/quilt-installer/maven-metadata.xml";

    private readonly IDownloadService _downloads;
    private readonly IVersionService _versions;

    public LoaderType LoaderType => LoaderType.Quilt;
    public string DisplayName => "Quilt";
    public string Description => "Современный форк Fabric через Quilt Meta API v3 с расширенной экосистемой.";
    public bool SupportsClient => true;
    public bool SupportsServer => true;

    public QuiltProvider(IDownloadService downloads, IVersionService versions)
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
            var json = await _downloads.GetStringCachedAsync(url, $"quilt-loader-{mcVersion}", TimeSpan.FromHours(2), ct);
            var entries = JsonSerializer.Deserialize<List<QuiltLoaderEntryDto>>(json) ?? [];

            return entries.Select((e, idx) =>
            {
                var isBeta = e.Loader.Version.Contains("beta", StringComparison.OrdinalIgnoreCase);
                return new LoaderVersionInfo
                {
                    Loader = LoaderType.Quilt,
                    MinecraftVersion = mcVersion,
                    LoaderVersion = e.Loader.Version,
                    DisplayName = $"Quilt {e.Loader.Version}",
                    Channel = isBeta ? "Beta" : "Release",
                    IsRecommended = idx == 0,
                    IsCompatible = true,
                    MetadataUrl = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(e.Loader.Version)}/profile/json"
                };
            }).ToList();
        }
        catch
        {
            return [];
        }
    }

    public Task<IReadOnlyList<string>> GetMappingsAsync(string mcVersion, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<LoaderInstallResult> InstallAsync(
        LoaderInstallRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var mcVersion = request.MinecraftVersion;
        var loaderVersion = request.SelectedLoader.LoaderVersion;

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            var versions = await GetAvailableVersionsAsync(mcVersion, ct);
            loaderVersion = versions.FirstOrDefault()?.LoaderVersion ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Quilt не поддерживает Minecraft {mcVersion}."
            };
        }

        var profileUrl = $"{MetaBaseUrl}/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        var profileJson = await _downloads.GetStringCachedAsync(
            profileUrl,
            $"quilt-profile-{mcVersion}-{loaderVersion}",
            TimeSpan.FromDays(14),
            ct);

        var details = JsonSerializer.Deserialize<VersionDetailsDto>(profileJson);
        if (details is null)
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = "Не удалось прочитать профиль Quilt Meta API."
            };
        }

        var versionId = string.IsNullOrWhiteSpace(details.Id)
            ? $"quilt-loader-{loaderVersion}-{mcVersion}"
            : details.Id;

        var versionDir = Path.Combine(request.GameDirectory, "versions", versionId);
        Directory.CreateDirectory(versionDir);
        var jsonPath = Path.Combine(versionDir, $"{versionId}.json");
        await File.WriteAllTextAsync(jsonPath, profileJson, ct);

        var resolvedLibs = _versions.ResolveLibraries(details).ToList();
        var librariesDir = Path.Combine(request.GameDirectory, "libraries");
        var downloadItems = resolvedLibs.Select(l => new DownloadItem
        {
            Url = l.Url,
            DestinationPath = Path.Combine(librariesDir, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
            ExpectedSha1 = l.Sha1,
            ExpectedSize = l.Size,
            DisplayName = l.Name
        }).ToList();

        await _downloads.DownloadBatchAsync(downloadItems, $"Библиотеки Quilt {loaderVersion}", progress, ct);

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = versionId,
            VersionJsonPath = jsonPath,
            MainClass = details.MainClass,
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
        if (string.IsNullOrWhiteSpace(javaExecutable))
            return null;

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            var versions = await GetAvailableVersionsAsync(mcVersion, ct);
            loaderVersion = versions.FirstOrDefault()?.LoaderVersion;
            if (string.IsNullOrWhiteSpace(loaderVersion)) return null;
        }

        var xmlText = await _downloads.GetStringCachedAsync(QuiltInstallerMavenXml, "quilt-installer-maven", TimeSpan.FromHours(12), ct);
        var doc = XDocument.Parse(xmlText);
        var installerVer = doc.Descendants("release").FirstOrDefault()?.Value
                           ?? doc.Descendants("version").LastOrDefault()?.Value
                           ?? "0.9.2";

        var installerUrl = $"https://maven.quiltmc.org/repository/release/org/quiltmc/quilt-installer/{installerVer}/quilt-installer-{installerVer}.jar";
        Directory.CreateDirectory(serverDirectory);
        var installerPath = Path.Combine(serverDirectory, $"quilt-installer-{installerVer}.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = installerUrl,
            DestinationPath = installerPath,
            DisplayName = $"Quilt Installer {installerVer}"
        }, progress, ct);

        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = javaExecutable,
                Arguments = $"-jar \"{installerPath}\" install server {mcVersion} {loaderVersion} --install-dir=\"{serverDirectory}\" --download-server",
                WorkingDirectory = serverDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        proc.Start();
        await proc.WaitForExitAsync(ct);

        var launchJar = Path.Combine(serverDirectory, "quilt-server-launch.jar");
        return File.Exists(launchJar) ? launchJar : null;
    }

    private sealed class QuiltLoaderEntryDto
    {
        [JsonPropertyName("loader")]
        public QuiltLoaderMetaDto Loader { get; set; } = new();
    }

    private sealed class QuiltLoaderMetaDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;
    }
}
