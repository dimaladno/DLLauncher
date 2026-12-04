using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using DLLauncher.Models;

namespace DLLauncher.Services.Interfaces;

public interface ISettingsService
{
    LauncherConfig Config { get; }
    string AppDataRoot { get; }
    string ConfigFilePath { get; }
    string CacheDirectory { get; }
    string LogsDirectory { get; }
    string ServersDirectory { get; }

    event EventHandler<LauncherConfig>? SettingsChanged;

    Task LoadAsync(CancellationToken ct = default);
    Task SaveAsync(CancellationToken ct = default);
    Task ResetToDefaultsAsync(CancellationToken ct = default);
    string GetProfileDirectory(LaunchProfile profile);
}

public sealed record ThemePalette(
    ThemeType Theme,
    string DisplayNameRu,
    string DisplayNameEn,
    Color BgTop,
    Color BgBottom,
    Color NebulaPrimary,
    Color NebulaSecondary,
    Color CardColor,
    Color AccentPrimary,
    Color AccentSecondary,
    Color ParticlePrimary,
    Color ParticleSecondary,
    string? WallpaperUri = null
)
{
    public IBrush BgPreviewBrush => new SolidColorBrush(BgTop);
    public IBrush CardPreviewBrush => new SolidColorBrush(CardColor);
    public IBrush AccentPreviewBrush => new SolidColorBrush(AccentPrimary);
    public IBrush AccentSecondaryPreviewBrush => new SolidColorBrush(AccentSecondary);
}

public interface IThemeService
{
    ThemeType CurrentTheme { get; }
    ThemePalette CurrentPalette { get; }
    event EventHandler<ThemePalette>? ThemeChanged;

    ThemePalette GetPalette(ThemeType theme);
    IReadOnlyList<ThemePalette> GetAllPalettes();
    void ApplyTheme(ThemeType theme, double cardOpacity, bool blurEnabled, UiDensity density);
    void ApplyFontPreset(FontPreset preset);
}

public interface IDownloadService
{
    event EventHandler<DownloadProgressReport>? ProgressChanged;

    string RewriteMirrorUrl(string originalUrl);
    Task<string> GetStringCachedAsync(string url, string cacheKey, TimeSpan maxAge, CancellationToken ct = default);
    Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default);
    Task DownloadFileAsync(DownloadItem item, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
    Task DownloadBatchAsync(IReadOnlyList<DownloadItem> items, string stageName, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
    Task<bool> VerifySha1Async(string filePath, string? expectedSha1, CancellationToken ct = default);
    long GetCacheSizeBytes();
    Task ClearCacheAsync(CancellationToken ct = default);
}

public interface IJavaService
{
    Task<IReadOnlyList<JavaInstallation>> DetectInstallationsAsync(CancellationToken ct = default);
    Task<JavaInstallation?> InspectJavaAsync(string executablePath, CancellationToken ct = default);
    Task<string?> ResolveBestJavaAsync(int requiredMajorVersion, string? preferredPath, bool autoDetect, CancellationToken ct = default);
    Task<string?> EnsureJavaInstalledAsync(
        int requiredMajorVersion,
        string? preferredPath,
        bool autoDetect,
        Action<string>? onLog = null,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default);
}

public interface IVersionService
{
    Task<IReadOnlyList<MinecraftVersionEntry>> GetVersionsAsync(bool forceRefresh = false, CancellationToken ct = default);
    Task<VersionDetailsDto?> GetVersionDetailsAsync(string versionId, CancellationToken ct = default);
    Task<string> EnsureClientInstalledAsync(VersionDetailsDto details, string gameDir, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
    IReadOnlyList<ResolvedLibrary> ResolveLibraries(VersionDetailsDto details);
}

public interface ILoaderService
{
    IReadOnlyList<ILoaderProvider> Providers { get; }
    ILoaderProvider GetProvider(LoaderType loaderType);
    IReadOnlyList<LoaderType> GetStackableSecondaryLoaders(LoaderType primaryLoader);
    Task<IReadOnlyList<LoaderVersionInfo>> GetLoaderVersionsAsync(LoaderType loaderType, string mcVersion, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetMappingsAsync(LoaderType loaderType, string mcVersion, CancellationToken ct = default);
    Task<LoaderInstallResult> InstallProfileLoadersAsync(LaunchProfile profile, string gameDir, string profileDir, string? javaExecutable, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
}

public interface IGameLaunchService
{
    bool IsGameRunning { get; }
    event EventHandler<string>? GameLogReceived;
    event EventHandler<int>? GameExited;

    Task<bool> LaunchProfileAsync(
        LaunchProfile profile,
        AccountProfile account,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default);

    void StopGame();
}

public interface IModService
{
    string GetModsDirectory(LaunchProfile profile);
    Task<IReadOnlyList<InstalledMod>> ScanInstalledModsAsync(LaunchProfile profile, CancellationToken ct = default);
    Task<InstalledMod?> ToggleModAsync(InstalledMod mod, CancellationToken ct = default);
    Task DeleteModAsync(InstalledMod mod, CancellationToken ct = default);
    Task<int> InstallLocalFilesAsync(LaunchProfile profile, IEnumerable<string> sourceFilePaths, CancellationToken ct = default);
    Task<IReadOnlyList<RemoteModItem>> SearchModsAsync(
        string query,
        string mcVersion,
        LoaderType loader,
        ModSearchSource source,
        ModContentType contentType = ModContentType.Mod,
        string? category = null,
        CancellationToken ct = default);
    Task<(bool Success, int InstalledCount, string Message)> DownloadAndInstallModAsync(LaunchProfile profile, RemoteModItem mod, CancellationToken ct = default);
    Task<(int InstalledCount, string Summary)> InstallFpsBoostPackAsync(LaunchProfile profile, CancellationToken ct = default);
    IReadOnlyList<CuratedModpackPreset> GetCuratedModpacks();
    Task<(LaunchProfile Profile, int InstalledCount, string Summary)> InstallCuratedModpackAsync(CuratedModpackPreset preset, CancellationToken ct = default);
    IReadOnlyList<ModDependencyWarning> AnalyzeCompatibility(LaunchProfile profile, IReadOnlyList<InstalledMod> mods);
}

public interface IServerService
{
    ServerStatus Status { get; }
    LocalServerConfig? ActiveServer { get; }
    event EventHandler<ServerStatus>? StatusChanged;
    event EventHandler<string>? LogReceived;

    Task<LocalServerConfig> CreateServerAsync(LocalServerConfig config, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
    Task StartServerAsync(LocalServerConfig config, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default);
    Task StopServerAsync(CancellationToken ct = default);
    Task RestartServerAsync(CancellationToken ct = default);
    Task SendCommandAsync(string command, CancellationToken ct = default);
}
