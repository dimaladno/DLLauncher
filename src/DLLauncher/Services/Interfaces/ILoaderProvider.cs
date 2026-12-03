using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;

namespace DLLauncher.Services.Interfaces;

/// <summary>
/// Unified contract for every Minecraft mod loader provider
/// (Vanilla, OptiFine, Fabric, Forge, NeoForge, Quilt, LiteLoader).
/// </summary>
public interface ILoaderProvider
{
    LoaderType LoaderType { get; }
    string DisplayName { get; }
    string Description { get; }
    bool SupportsClient { get; }
    bool SupportsServer { get; }

    /// <summary>
    /// Whether this loader can be stacked on top of another loader (e.g. OptiFine on top of Forge).
    /// </summary>
    bool CanStackWith(LoaderType primaryLoader);

    /// <summary>
    /// Returns all available loader builds compatible with the specified Minecraft version.
    /// </summary>
    Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(
        string mcVersion,
        CancellationToken ct = default);

    /// <summary>
    /// Optional mappings list (e.g. Yarn for Fabric). Returns empty for other loaders.
    /// </summary>
    Task<IReadOnlyList<string>> GetMappingsAsync(
        string mcVersion,
        CancellationToken ct = default);

    /// <summary>
    /// Installs or resolves the loader metadata, libraries, and launch arguments for a profile.
    /// </summary>
    Task<LoaderInstallResult> InstallAsync(
        LoaderInstallRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Downloads or prepares the server executable/installer for local server creation.
    /// </summary>
    Task<string?> PrepareServerJarAsync(
        string mcVersion,
        string? loaderVersion,
        string serverDirectory,
        string? javaExecutable,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default);
}
