using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

public sealed class LoaderService : ILoaderService
{
    private readonly Dictionary<LoaderType, ILoaderProvider> _providers;

    public IReadOnlyList<ILoaderProvider> Providers { get; }

    public LoaderService(IEnumerable<ILoaderProvider> providers)
    {
        Providers = providers.ToList();
        _providers = Providers.ToDictionary(p => p.LoaderType);
    }

    public ILoaderProvider GetProvider(LoaderType loaderType)
        => _providers[loaderType];

    public IReadOnlyList<LoaderType> GetStackableSecondaryLoaders(LoaderType primaryLoader)
        => Providers
            .Where(p => p.LoaderType != primaryLoader && p.CanStackWith(primaryLoader))
            .Select(p => p.LoaderType)
            .ToList();

    public Task<IReadOnlyList<LoaderVersionInfo>> GetLoaderVersionsAsync(
        LoaderType loaderType,
        string mcVersion,
        CancellationToken ct = default)
        => GetProvider(loaderType).GetAvailableVersionsAsync(mcVersion, ct);

    public Task<IReadOnlyList<string>> GetMappingsAsync(
        LoaderType loaderType,
        string mcVersion,
        CancellationToken ct = default)
        => GetProvider(loaderType).GetMappingsAsync(mcVersion, ct);

    public async Task<LoaderInstallResult> InstallProfileLoadersAsync(
        LaunchProfile profile,
        string gameDir,
        string profileDir,
        string? javaExecutable,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var primaryProvider = GetProvider(profile.PrimaryLoader);
        var primaryResult = await primaryProvider.InstallAsync(new LoaderInstallRequest
        {
            MinecraftVersion = profile.MinecraftVersion,
            SelectedLoader = new LoaderVersionInfo
            {
                Loader = profile.PrimaryLoader,
                MinecraftVersion = profile.MinecraftVersion,
                LoaderVersion = profile.PrimaryLoaderVersion ?? string.Empty
            },
            YarnVersion = profile.YarnVersion,
            GameDirectory = gameDir,
            ProfileDirectory = profileDir,
            JavaExecutable = javaExecutable,
            InstallAsSecondaryMod = false
        }, progress, ct);

        if (!primaryResult.Success)
            return primaryResult;

        // Multi-loader stacking (e.g. Forge + OptiFine or Forge + LiteLoader)
        if (profile.SecondaryLoader.HasValue)
        {
            var secondaryProvider = GetProvider(profile.SecondaryLoader.Value);
            if (secondaryProvider.CanStackWith(profile.PrimaryLoader))
            {
                var secondaryResult = await secondaryProvider.InstallAsync(new LoaderInstallRequest
                {
                    MinecraftVersion = profile.MinecraftVersion,
                    SelectedLoader = new LoaderVersionInfo
                    {
                        Loader = profile.SecondaryLoader.Value,
                        MinecraftVersion = profile.MinecraftVersion,
                        LoaderVersion = profile.SecondaryLoaderVersion ?? string.Empty
                    },
                    GameDirectory = gameDir,
                    ProfileDirectory = profileDir,
                    JavaExecutable = javaExecutable,
                    InstallAsSecondaryMod = profile.SecondaryLoader.Value == LoaderType.OptiFine
                }, progress, ct);

                if (secondaryResult.Success)
                {
                    primaryResult.Libraries.AddRange(secondaryResult.Libraries);
                    primaryResult.ExtraJvmArgs.AddRange(secondaryResult.ExtraJvmArgs);
                    primaryResult.ExtraGameArgs.AddRange(secondaryResult.ExtraGameArgs);
                    primaryResult.PlacedModPath ??= secondaryResult.PlacedModPath;
                }
            }
        }

        return primaryResult;
    }
}
