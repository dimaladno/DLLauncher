using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Loaders;

public sealed class ForgeProvider : ILoaderProvider
{
    private const string PromotionsUrl = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    private const string MavenMetadataUrl = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
    private const string MavenBaseUrl = "https://maven.minecraftforge.net/net/minecraftforge/forge";

    private readonly IDownloadService _downloads;
    private readonly IVersionService _versions;

    public LoaderType LoaderType => LoaderType.Forge;
    public string DisplayName => "Forge";
    public string Description => "Классический загрузчик модов (legacy, recommended, latest) через Forge Maven.";
    public bool SupportsClient => true;
    public bool SupportsServer => true;

    public ForgeProvider(IDownloadService downloads, IVersionService versions)
    {
        _downloads = downloads;
        _versions = versions;
    }

    public bool CanStackWith(LoaderType primaryLoader) => false;

    public async Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        var results = new List<LoaderVersionInfo>();
        try
        {
            var promoTask = _downloads.GetStringCachedAsync(PromotionsUrl, "forge-promotions-slim", TimeSpan.FromHours(2), ct);
            var mavenTask = _downloads.GetStringCachedAsync(MavenMetadataUrl, "forge-maven-metadata", TimeSpan.FromHours(2), ct);

            await Task.WhenAll(promoTask, mavenTask);

            var promoDto = JsonSerializer.Deserialize<ForgePromotionsDto>(promoTask.Result);
            var promos = promoDto?.Promos ?? [];
            promos.TryGetValue($"{mcVersion}-recommended", out var recommendedForgeVer);
            promos.TryGetValue($"{mcVersion}-latest", out var latestForgeVer);

            var xmlDoc = XDocument.Parse(mavenTask.Result);
            var prefix = mcVersion + "-";

            var matching = xmlDoc.Descendants("version")
                .Select(x => x.Value.Trim())
                .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Reverse()
                .ToList();

            foreach (var fullVersion in matching)
            {
                var forgeOnly = fullVersion[prefix.Length..];
                var isRec = !string.IsNullOrWhiteSpace(recommendedForgeVer) &&
                            string.Equals(forgeOnly, recommendedForgeVer, StringComparison.OrdinalIgnoreCase);
                var isLatest = !string.IsNullOrWhiteSpace(latestForgeVer) &&
                               string.Equals(forgeOnly, latestForgeVer, StringComparison.OrdinalIgnoreCase);

                var channel = isRec ? "Recommended" : isLatest ? "Latest" : "Release";

                results.Add(new LoaderVersionInfo
                {
                    Loader = LoaderType.Forge,
                    MinecraftVersion = mcVersion,
                    LoaderVersion = forgeOnly,
                    DisplayName = $"Forge {forgeOnly}" + (isRec ? " ★ Recommended" : isLatest ? " (Latest)" : ""),
                    Channel = channel,
                    IsRecommended = isRec || (recommendedForgeVer is null && isLatest),
                    IsCompatible = true,
                    DownloadUrl = $"{MavenBaseUrl}/{fullVersion}/forge-{fullVersion}-installer.jar",
                    ExtraInfo = fullVersion
                });
            }

            // Ensure recommended comes first if available
            results = results
                .OrderByDescending(r => r.IsRecommended)
                .ThenByDescending(r => r.Channel == "Latest")
                .ToList();
        }
        catch
        {
            // Return empty when offline without cache
        }

        return results;
    }

    public Task<IReadOnlyList<string>> GetMappingsAsync(string mcVersion, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<LoaderInstallResult> InstallAsync(
        LoaderInstallRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var mcVersion = request.MinecraftVersion;
        var fullVersion = request.SelectedLoader.ExtraInfo;

        if (string.IsNullOrWhiteSpace(fullVersion))
        {
            var available = await GetAvailableVersionsAsync(mcVersion, ct);
            var chosen = available.FirstOrDefault(v => v.LoaderVersion == request.SelectedLoader.LoaderVersion)
                         ?? available.FirstOrDefault();
            if (chosen is null)
            {
                return new LoaderInstallResult
                {
                    Success = false,
                    ErrorMessage = $"Нет сборок Forge для Minecraft {mcVersion}."
                };
            }
            fullVersion = chosen.ExtraInfo ?? $"{mcVersion}-{chosen.LoaderVersion}";
        }

        var forgeVer = fullVersion.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase)
            ? fullVersion[(mcVersion.Length + 1)..]
            : fullVersion;

        var expectedVersionId = $"{mcVersion}-forge-{forgeVer}";
        var versionJsonPath = Path.Combine(request.GameDirectory, "versions", expectedVersionId, $"{expectedVersionId}.json");

        // Download Forge installer JAR into cache
        var installerUrl = $"{MavenBaseUrl}/{fullVersion}/forge-{fullVersion}-installer.jar";
        var installerCachePath = Path.Combine(request.GameDirectory, "dl-installers", $"forge-{fullVersion}-installer.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = installerUrl,
            DestinationPath = installerCachePath,
            DisplayName = $"Forge Installer {fullVersion}"
        }, progress, ct);

        // Ensure launcher_profiles.json exists so the official Forge installer accepts the directory
        EnsureLauncherProfilesStub(request.GameDirectory);

        if (!File.Exists(versionJsonPath))
        {
            // Try running Forge headless client installer if Java is available
            if (!string.IsNullOrWhiteSpace(request.JavaExecutable) && File.Exists(request.JavaExecutable))
            {
                await RunForgeInstallerAsync(request.JavaExecutable, installerCachePath, $"--installClient \"{request.GameDirectory}\"", request.GameDirectory, ct);
            }

            // Fallback: extract version.json directly from installer archive
            if (!File.Exists(versionJsonPath))
            {
                var extracted = ExtractVersionJsonFromInstaller(installerCachePath, request.GameDirectory, expectedVersionId);
                if (!string.IsNullOrWhiteSpace(extracted))
                    versionJsonPath = extracted;
            }
        }

        if (!File.Exists(versionJsonPath))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Не удалось установить профиль Forge {fullVersion}. Проверьте путь к Java."
            };
        }

        var profileText = await File.ReadAllTextAsync(versionJsonPath, ct);
        var details = JsonSerializer.Deserialize<VersionDetailsDto>(profileText);
        var libs = details is not null ? _versions.ResolveLibraries(details).ToList() : [];

        var librariesDir = Path.Combine(request.GameDirectory, "libraries");
        var missingDownloads = libs
            .Where(l => !string.IsNullOrWhiteSpace(l.Url))
            .Where(l => !File.Exists(Path.Combine(librariesDir, l.RelativePath.Replace('/', Path.DirectorySeparatorChar))))
            .Select(l => new DownloadItem
            {
                Url = l.Url,
                DestinationPath = Path.Combine(librariesDir, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
                ExpectedSha1 = l.Sha1,
                ExpectedSize = l.Size,
                DisplayName = l.Name
            }).ToList();

        if (missingDownloads.Count > 0)
            await _downloads.DownloadBatchAsync(missingDownloads, $"Библиотеки Forge {forgeVer}", progress, ct);

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = details?.Id ?? expectedVersionId,
            VersionJsonPath = versionJsonPath,
            MainClass = details?.MainClass,
            Libraries = libs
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
        if (string.IsNullOrWhiteSpace(javaExecutable)) return null;

        var versions = await GetAvailableVersionsAsync(mcVersion, ct);
        var target = (!string.IsNullOrWhiteSpace(loaderVersion)
            ? versions.FirstOrDefault(v => v.LoaderVersion == loaderVersion)
            : null) ?? versions.FirstOrDefault();

        if (target is null || string.IsNullOrWhiteSpace(target.DownloadUrl))
            return null;

        Directory.CreateDirectory(serverDirectory);
        var fullVer = target.ExtraInfo ?? $"{mcVersion}-{target.LoaderVersion}";
        var installerPath = Path.Combine(serverDirectory, $"forge-{fullVer}-installer.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = target.DownloadUrl,
            DestinationPath = installerPath,
            DisplayName = $"Forge Server Installer {fullVer}"
        }, progress, ct);

        await RunForgeInstallerAsync(javaExecutable, installerPath, "--installServer", serverDirectory, ct);

        // Modern Forge (1.17+) uses libraries/.../win_args.txt or unix_args.txt; legacy uses forge-*-universal.jar
        var argsMarker = OperatingSystem.IsWindows() ? "win_args.txt" : "unix_args.txt";
        var argsFile = Directory.EnumerateFiles(serverDirectory, argsMarker, SearchOption.AllDirectories).FirstOrDefault();
        if (argsFile is not null)
            return "@" + argsFile;

        return Directory.EnumerateFiles(serverDirectory, "forge-*.jar")
            .FirstOrDefault(f => !f.EndsWith("-installer.jar", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task RunForgeInstallerAsync(string javaExe, string installerPath, string args, string workDir, CancellationToken ct)
    {
        var consoleJava = OperatingSystem.IsWindows() && javaExe.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(javaExe)!, "java.exe")
            : javaExe;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = File.Exists(consoleJava) ? consoleJava : javaExe,
                Arguments = $"-jar \"{installerPath}\" {args}",
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        if (!proc.Start()) return;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        await Task.WhenAll(proc.WaitForExitAsync(timeoutCts.Token), stdoutTask, stderrTask);

        if (proc.ExitCode != 0)
        {
            var err = (await stderrTask).Trim();
            if (!string.IsNullOrWhiteSpace(err))
                LauncherLogger.Current?.Warn("Forge", $"Forge installer exit={proc.ExitCode}: {err}");
        }
    }

    private static string? ExtractVersionJsonFromInstaller(string installerPath, string gameDir, string fallbackVersionId)
    {
        try
        {
            using var archive = ZipFile.OpenRead(installerPath);
            var entry = archive.GetEntry("version.json") ?? archive.GetEntry("install_profile.json");
            if (entry is null) return null;

            using var reader = new StreamReader(entry.Open());
            var json = reader.ReadToEnd();

            var destDir = Path.Combine(gameDir, "versions", fallbackVersionId);
            Directory.CreateDirectory(destDir);
            var destPath = Path.Combine(destDir, $"{fallbackVersionId}.json");
            File.WriteAllText(destPath, json);
            return destPath;
        }
        catch
        {
            return null;
        }
    }

    private static void EnsureLauncherProfilesStub(string gameDir)
    {
        var path = Path.Combine(gameDir, "launcher_profiles.json");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(gameDir);
            File.WriteAllText(path, "{\"profiles\":{},\"selectedProfile\":\"\"}");
        }
    }

    private sealed class ForgePromotionsDto
    {
        [JsonPropertyName("promos")]
        public Dictionary<string, string> Promos { get; set; } = [];
    }
}
