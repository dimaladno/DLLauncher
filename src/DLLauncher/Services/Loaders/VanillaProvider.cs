using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Loaders;

public sealed class VanillaProvider : ILoaderProvider
{
    private readonly IVersionService _versions;
    private readonly IDownloadService _downloads;

    public LoaderType LoaderType => LoaderType.Vanilla;
    public string DisplayName => "Vanilla";
    public string Description => "Официальный клиент и сервер Mojang (релизы, снапшоты, альфа и бета).";
    public bool SupportsClient => true;
    public bool SupportsServer => true;

    public VanillaProvider(IVersionService versions, IDownloadService downloads)
    {
        _versions = versions;
        _downloads = downloads;
    }

    public bool CanStackWith(LoaderType primaryLoader) => false;

    public Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        IReadOnlyList<LoaderVersionInfo> result =
        [
            new LoaderVersionInfo
            {
                Loader = LoaderType.Vanilla,
                MinecraftVersion = mcVersion,
                LoaderVersion = mcVersion,
                DisplayName = $"Vanilla {mcVersion}",
                Channel = "Official",
                IsRecommended = true,
                IsCompatible = true
            }
        ];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<string>> GetMappingsAsync(string mcVersion, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<LoaderInstallResult> InstallAsync(
        LoaderInstallRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var details = await _versions.GetVersionDetailsAsync(request.MinecraftVersion, ct);
        if (details is null)
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Версия Vanilla {request.MinecraftVersion} не найдена в манифесте Mojang."
            };
        }

        await _versions.EnsureClientInstalledAsync(details, request.GameDirectory, progress, ct);

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = details.Id,
            VersionJsonPath = Path.Combine(request.GameDirectory, "versions", details.Id, $"{details.Id}.json"),
            MainClass = details.MainClass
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
        var details = await _versions.GetVersionDetailsAsync(mcVersion, ct);
        var serverDl = details?.Downloads?.Server;
        if (serverDl is null || string.IsNullOrWhiteSpace(serverDl.Url))
            return null;

        Directory.CreateDirectory(serverDirectory);
        var serverJarPath = Path.Combine(serverDirectory, "server.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = serverDl.Url,
            DestinationPath = serverJarPath,
            ExpectedSha1 = serverDl.Sha1,
            ExpectedSize = serverDl.Size,
            DisplayName = $"Vanilla Server {mcVersion}"
        }, progress, ct);

        return serverJarPath;
    }
}
