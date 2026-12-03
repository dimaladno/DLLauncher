using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Loaders;

public sealed class NeoForgeProvider : ILoaderProvider
{
    private const string NeoForgeMavenXml = "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";
    private const string NeoForgeLegacyXml = "https://maven.neoforged.net/releases/net/neoforged/forge/maven-metadata.xml";
    private const string NeoForgeMavenBase = "https://maven.neoforged.net/releases/net/neoforged/neoforge";
    private const string NeoForgeLegacyBase = "https://maven.neoforged.net/releases/net/neoforged/forge";

    private readonly IDownloadService _downloads;
    private readonly IVersionService _versions;

    public LoaderType LoaderType => LoaderType.NeoForge;
    public string DisplayName => "NeoForge";
    public string Description => "Современный форк Forge для Minecraft 1.20.1+ через NeoForged Maven.";
    public bool SupportsClient => true;
    public bool SupportsServer => true;

    public NeoForgeProvider(IDownloadService downloads, IVersionService versions)
    {
        _downloads = downloads;
        _versions = versions;
    }

    public bool CanStackWith(LoaderType primaryLoader) => false;

    public async Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        try
        {
            if (string.Equals(mcVersion, "1.20.1", StringComparison.OrdinalIgnoreCase))
            {
                var legacyXml = await _downloads.GetStringCachedAsync(NeoForgeLegacyXml, "neoforge-legacy-1201", TimeSpan.FromHours(2), ct);
                var doc = XDocument.Parse(legacyXml);
                return doc.Descendants("version")
                    .Select(v => v.Value.Trim())
                    .Where(v => v.StartsWith("1.20.1-", StringComparison.OrdinalIgnoreCase))
                    .Reverse()
                    .Select((v, idx) => new LoaderVersionInfo
                    {
                        Loader = LoaderType.NeoForge,
                        MinecraftVersion = mcVersion,
                        LoaderVersion = v,
                        DisplayName = $"NeoForge {v}",
                        Channel = "Legacy 1.20.1",
                        IsRecommended = idx == 0,
                        IsCompatible = true,
                        DownloadUrl = $"{NeoForgeLegacyBase}/{v}/forge-{v}-installer.jar",
                        ExtraInfo = "legacy"
                    }).ToList();
            }

            var neoPrefix = ComputeNeoForgePrefix(mcVersion);
            if (neoPrefix is null)
                return [];

            var xmlText = await _downloads.GetStringCachedAsync(NeoForgeMavenXml, "neoforge-maven-metadata", TimeSpan.FromHours(2), ct);
            var xmlDoc = XDocument.Parse(xmlText);

            return xmlDoc.Descendants("version")
                .Select(v => v.Value.Trim())
                .Where(v => v.StartsWith(neoPrefix, StringComparison.OrdinalIgnoreCase))
                .Reverse()
                .Select((v, idx) =>
                {
                    var isBeta = v.Contains("beta", StringComparison.OrdinalIgnoreCase);
                    return new LoaderVersionInfo
                    {
                        Loader = LoaderType.NeoForge,
                        MinecraftVersion = mcVersion,
                        LoaderVersion = v,
                        DisplayName = $"NeoForge {v}" + (idx == 0 ? " ★ Latest" : ""),
                        Channel = isBeta ? "Beta" : "Release",
                        IsRecommended = idx == 0,
                        IsCompatible = true,
                        DownloadUrl = $"{NeoForgeMavenBase}/{v}/neoforge-{v}-installer.jar"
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
        var selected = request.SelectedLoader;

        if (string.IsNullOrWhiteSpace(selected.LoaderVersion) || string.IsNullOrWhiteSpace(selected.DownloadUrl))
        {
            var available = await GetAvailableVersionsAsync(mcVersion, ct);
            selected = available.FirstOrDefault(v => v.LoaderVersion == selected.LoaderVersion)
                       ?? available.FirstOrDefault()
                       ?? selected;
        }

        if (string.IsNullOrWhiteSpace(selected.DownloadUrl))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"NeoForge не поддерживает Minecraft {mcVersion}."
            };
        }

        var versionId = $"neoforge-{selected.LoaderVersion}";
        var versionJsonPath = Path.Combine(request.GameDirectory, "versions", versionId, $"{versionId}.json");
        var installerPath = Path.Combine(request.GameDirectory, "dl-installers", $"neoforge-{selected.LoaderVersion}-installer.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = selected.DownloadUrl,
            DestinationPath = installerPath,
            DisplayName = $"NeoForge Installer {selected.LoaderVersion}"
        }, progress, ct);

        EnsureLauncherProfilesStub(request.GameDirectory);

        if (!File.Exists(versionJsonPath))
        {
            if (!string.IsNullOrWhiteSpace(request.JavaExecutable) && File.Exists(request.JavaExecutable))
            {
                await RunInstallerAsync(request.JavaExecutable, installerPath, $"--installClient \"{request.GameDirectory}\"", request.GameDirectory, ct);
            }

            if (!File.Exists(versionJsonPath))
            {
                ExtractVersionJson(installerPath, request.GameDirectory, versionId);
            }
        }

        if (!File.Exists(versionJsonPath))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Не удалось установить NeoForge {selected.LoaderVersion}."
            };
        }

        var json = await File.ReadAllTextAsync(versionJsonPath, ct);
        var details = JsonSerializer.Deserialize<VersionDetailsDto>(json);
        var libs = details is not null ? _versions.ResolveLibraries(details).ToList() : [];

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = details?.Id ?? versionId,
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

        if (target?.DownloadUrl is null) return null;

        Directory.CreateDirectory(serverDirectory);
        var installerPath = Path.Combine(serverDirectory, $"neoforge-{target.LoaderVersion}-installer.jar");

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = target.DownloadUrl,
            DestinationPath = installerPath,
            DisplayName = $"NeoForge Server {target.LoaderVersion}"
        }, progress, ct);

        await RunInstallerAsync(javaExecutable, installerPath, "--installServer", serverDirectory, ct);

        var argsMarker = OperatingSystem.IsWindows() ? "win_args.txt" : "unix_args.txt";
        var argsFile = Directory.EnumerateFiles(serverDirectory, argsMarker, SearchOption.AllDirectories).FirstOrDefault();
        return argsFile is not null ? "@" + argsFile : null;
    }

    /// <summary>
    /// Maps Minecraft version (e.g. "1.21.4" -> "21.4.", "1.21" -> "21.0.") to NeoForge prefix.
    /// </summary>
    private static string? ComputeNeoForgePrefix(string mcVersion)
    {
        var parts = mcVersion.Split('.');
        if (parts.Length < 2 || parts[0] != "1") return null;
        if (!int.TryParse(parts[1], out var minor) || minor < 20) return null;

        var patch = parts.Length >= 3 && int.TryParse(parts[2], out var p) ? p : 0;
        if (minor == 20 && patch < 2) return null;
        return $"{minor}.{patch}.";
    }

    private static async Task RunInstallerAsync(string javaExe, string installerPath, string args, string workDir, CancellationToken ct)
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
                LauncherLogger.Current?.Warn("NeoForge", $"NeoForge installer exit={proc.ExitCode}: {err}");
        }
    }

    private static void ExtractVersionJson(string installerPath, string gameDir, string versionId)
    {
        try
        {
            using var zip = ZipFile.OpenRead(installerPath);
            var entry = zip.GetEntry("version.json");
            if (entry is null) return;
            using var sr = new StreamReader(entry.Open());
            var dir = Path.Combine(gameDir, "versions", versionId);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"{versionId}.json"), sr.ReadToEnd());
        }
        catch { /* ignore */ }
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
}
