using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services.Loaders;

/// <summary>
/// OptiFine provider supporting official optifine.net/downloads scraping (+ adloadx token resolution)
/// with BMCLAPI mirror fallback, headless optifine.Patcher + bundled launchwrapper-of for 1.14–1.21.x/26.x,
/// legacy launchwrapper-1.12, and multi-loader stacking (Forge + OptiFine).
/// </summary>
public sealed partial class OptiFineProvider : ILoaderProvider, IDisposable
{
    private const string OfficialDownloadsUrl = "https://optifine.net/downloads";
    private const string OptiFineMirrorListUrl = "https://bmclapi2.bangbang93.com/optifine/versionList";
    private const string OptiFineMirrorDownloadBase = "https://bmclapi2.bangbang93.com/optifine";
    private const string LegacyLaunchWrapperUrl = "https://libraries.minecraft.net/net/minecraft/launchwrapper/1.12/launchwrapper-1.12.jar";

    [GeneratedRegex(@"adloadx\?f=(?<file>(?:preview_)?OptiFine_(?<mc>[0-9a-zA-Z\.\-]+)_(?<ver>HD_U_[^""&']+?)\.jar)", RegexOptions.IgnoreCase)]
    private static partial Regex OfficialFileRegex();

    [GeneratedRegex(@"href=['""](?<dl>downloadx\?f=[^'""]+)['""]", RegexOptions.IgnoreCase)]
    private static partial Regex AdloadxDownloadRegex();

    private readonly IDownloadService _downloads;
    private readonly HttpClient _http;

    public LoaderType LoaderType => LoaderType.OptiFine;
    public string DisplayName => "OptiFine";
    public string Description => "Оптимизация FPS, шейдеры и HD-текстуры. Прямое скачивание с optifine.net + поддержка Forge + OptiFine.";
    public bool SupportsClient => true;
    public bool SupportsServer => false;

    public OptiFineProvider(IDownloadService downloads)
    {
        _downloads = downloads;
        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(20), maxResponseContentBufferBytes: 8 * 1024 * 1024);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DLLauncher/1.0");
    }

    public bool CanStackWith(LoaderType primaryLoader)
        => primaryLoader is LoaderType.Forge or LoaderType.LiteLoader;

    public async Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        var results = new List<LoaderVersionInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Primary source: Official optifine.net/downloads (always has latest 1.21.1, 1.21.4, 1.21.11, 26.x)
        try
        {
            var html = await _downloads.GetStringCachedAsync(
                OfficialDownloadsUrl,
                "optifine-official-downloads-html",
                TimeSpan.FromHours(2),
                ct);

            foreach (Match m in OfficialFileRegex().Matches(html))
            {
                var file = m.Groups["file"].Value;
                var mc = m.Groups["mc"].Value;
                var ver = m.Groups["ver"].Value;

                if (!string.Equals(mc, mcVersion, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!seen.Add(file)) continue;

                var isPreview = file.StartsWith("preview_", StringComparison.OrdinalIgnoreCase) ||
                                ver.Contains("pre", StringComparison.OrdinalIgnoreCase);

                results.Add(new LoaderVersionInfo
                {
                    Loader = LoaderType.OptiFine,
                    MinecraftVersion = mcVersion,
                    LoaderVersion = ver,
                    DisplayName = $"OptiFine {ver.Replace('_', ' ')}" + (results.Count == 0 ? " ★" : ""),
                    Channel = isPreview ? "Preview" : "Release",
                    IsRecommended = results.Count == 0 && !isPreview,
                    IsCompatible = true,
                    DownloadUrl = $"https://optifine.net/adloadx?f={Uri.EscapeDataString(file)}",
                    ExtraInfo = file
                });
            }
        }
        catch
        {
            // Continue to BMCLAPI fallback below
        }

        // 2. Secondary fallback: BMCLAPI mirror manifest
        if (results.Count == 0)
        {
            try
            {
                var json = await _downloads.GetStringCachedAsync(
                    OptiFineMirrorListUrl,
                    "optifine-version-list",
                    TimeSpan.FromHours(4),
                    ct);

                var all = JsonSerializer.Deserialize<List<OptiFineMirrorItemDto>>(json) ?? [];

                foreach (var o in all
                             .Where(o => string.Equals(o.McVersion, mcVersion, StringComparison.OrdinalIgnoreCase))
                             .Reverse())
                {
                    var verLabel = $"{o.Type}_{o.Patch}";
                    var file = string.IsNullOrWhiteSpace(o.Filename) ? $"OptiFine_{mcVersion}_{verLabel}.jar" : o.Filename;
                    if (!seen.Add(file)) continue;

                    var isPreview = o.Patch.StartsWith("pre", StringComparison.OrdinalIgnoreCase);
                    results.Add(new LoaderVersionInfo
                    {
                        Loader = LoaderType.OptiFine,
                        MinecraftVersion = mcVersion,
                        LoaderVersion = verLabel,
                        DisplayName = $"OptiFine {o.Type} {o.Patch}" + (results.Count == 0 ? " ★" : ""),
                        Channel = isPreview ? "Preview" : "Release",
                        IsRecommended = results.Count == 0 && !isPreview,
                        IsCompatible = true,
                        DownloadUrl = $"{OptiFineMirrorDownloadBase}/{Uri.EscapeDataString(o.McVersion)}/{Uri.EscapeDataString(o.Type)}/{Uri.EscapeDataString(o.Patch)}",
                        ExtraInfo = file
                    });
                }
            }
            catch
            {
                // Offline without cache
            }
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
        var selected = request.SelectedLoader;

        if (string.IsNullOrWhiteSpace(selected.DownloadUrl))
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
                ErrorMessage = $"Для Minecraft {mcVersion} нет официальной сборки OptiFine. Совет: для 1.21+ отлично подходит Fabric + Sodium + Iris!"
            };
        }

        var directDownloadUrl = await ResolveOptiFineDownloadUrlAsync(selected, ct);
        if (string.IsNullOrWhiteSpace(directDownloadUrl) || !UrlSecurityGuard.ValidateHttpsUrl(directDownloadUrl, allowLoopbackHttp: false))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"Не удалось получить защищённую HTTPS-ссылку скачивания OptiFine {selected.LoaderVersion}."
            };
        }

        var fallbackName = $"OptiFine_{mcVersion}_{selected.LoaderVersion}.jar";
        var fileName = !string.IsNullOrWhiteSpace(selected.ExtraInfo) &&
                       PathSecurityGuard.IsSafeSingleFileName(selected.ExtraInfo, ".jar")
            ? Path.GetFileName(selected.ExtraInfo)
            : (PathSecurityGuard.IsSafeSingleFileName(fallbackName, ".jar") ? fallbackName : "OptiFine.jar");

        // Mode A: Stacked on top of Forge (Forge + OptiFine) -> place OptiFine JAR directly into profile mods/
        if (request.InstallAsSecondaryMod)
        {
            var modsDir = Path.Combine(request.ProfileDirectory, "mods");
            Directory.CreateDirectory(modsDir);
            var modDest = Path.Combine(modsDir, fileName);
            if (!PathSecurityGuard.IsPathInside(modsDir, modDest))
                return new LoaderInstallResult { Success = false, ErrorMessage = "Небезопасный путь для OptiFine мода." };

            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = directDownloadUrl,
                DestinationPath = modDest,
                DisplayName = $"OptiFine (mod) {selected.LoaderVersion}"
            }, progress, ct);

            return new LoaderInstallResult
            {
                Success = true,
                VersionId = $"{mcVersion}-OptiFine_{selected.LoaderVersion}",
                PlacedModPath = modDest
            };
        }

        // Mode B: Standalone OptiFine
        var installersDir = Path.Combine(request.GameDirectory, "dl-installers");
        Directory.CreateDirectory(installersDir);
        var installerJarPath = Path.Combine(installersDir, fileName);

        await _downloads.DownloadFileAsync(new DownloadItem
        {
            Url = directDownloadUrl,
            DestinationPath = installerJarPath,
            DisplayName = $"OptiFine {selected.LoaderVersion}"
        }, progress, ct);

        var librariesDir = Path.Combine(request.GameDirectory, "libraries");
        var relOptiFinePath = $"optifine/OptiFine/{mcVersion}_{selected.LoaderVersion}/OptiFine-{mcVersion}_{selected.LoaderVersion}.jar";
        var patchedOptiFineDest = Path.Combine(librariesDir, relOptiFinePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(patchedOptiFineDest)!);

        var libs = new List<ResolvedLibrary>();
        var vanillaClientJar = Path.Combine(request.GameDirectory, "versions", mcVersion, $"{mcVersion}.jar");

        string? bundledWrapperRelPath = null;
        string? bundledWrapperName = null;
        bool hasPatcherClass = false;

        try
        {
            using var zip = ZipFile.OpenRead(installerJarPath);
            hasPatcherClass = zip.GetEntry("optifine/Patcher.class") is not null;

            var lwEntry = zip.Entries.FirstOrDefault(e =>
                e.Name.StartsWith("launchwrapper-of-", StringComparison.OrdinalIgnoreCase) &&
                e.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));

            if (lwEntry is not null &&
                !PathSecurityGuard.IsUnixSymlinkEntry(lwEntry) &&
                PathSecurityGuard.IsSafeSingleFileName(lwEntry.Name, ".jar") &&
                lwEntry.Length is > 0 and <= 16 * 1024 * 1024)
            {
                var lwVersion = lwEntry.Name["launchwrapper-of-".Length..^4];
                if (PathSecurityGuard.IsSafeIdentifier(lwVersion, 48))
                {
                    bundledWrapperName = $"optifine:launchwrapper-of:{lwVersion}";
                    bundledWrapperRelPath = $"optifine/launchwrapper-of/{lwVersion}/{lwEntry.Name}";
                    var lwDest = Path.Combine(librariesDir, bundledWrapperRelPath.Replace('/', Path.DirectorySeparatorChar));
                    if (PathSecurityGuard.IsPathInside(librariesDir, lwDest))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(lwDest)!);
                        if (!File.Exists(lwDest) && !PathSecurityGuard.ContainsReparsePointInTree(lwDest, librariesDir))
                            lwEntry.ExtractToFile(lwDest, overwrite: true);
                    }
                }
            }
        }
        catch { /* fallback below */ }

        if (!File.Exists(patchedOptiFineDest) || new FileInfo(patchedOptiFineDest).Length < 100_000)
        {
            try { if (File.Exists(patchedOptiFineDest)) File.Delete(patchedOptiFineDest); } catch { /* ignore */ }
            var patchedOk = false;
            if (hasPatcherClass && File.Exists(vanillaClientJar) && !string.IsNullOrWhiteSpace(request.JavaExecutable))
            {
                patchedOk = await RunOptiFinePatcherAsync(
                    request.JavaExecutable,
                    vanillaClientJar,
                    installerJarPath,
                    patchedOptiFineDest,
                    ct);
            }

            if (!patchedOk || !File.Exists(patchedOptiFineDest))
                File.Copy(installerJarPath, patchedOptiFineDest, overwrite: true);
        }

        libs.Add(new ResolvedLibrary
        {
            Name = $"optifine:OptiFine:{mcVersion}_{selected.LoaderVersion}",
            RelativePath = relOptiFinePath,
            Url = directDownloadUrl
        });

        if (!string.IsNullOrWhiteSpace(bundledWrapperRelPath) && !string.IsNullOrWhiteSpace(bundledWrapperName))
        {
            libs.Add(new ResolvedLibrary
            {
                Name = bundledWrapperName,
                RelativePath = bundledWrapperRelPath,
                Url = string.Empty
            });
        }
        else
        {
            var legacyRel = "net/minecraft/launchwrapper/1.12/launchwrapper-1.12.jar";
            var legacyDest = Path.Combine(librariesDir, legacyRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(legacyDest))
            {
                await _downloads.DownloadFileAsync(new DownloadItem
                {
                    Url = LegacyLaunchWrapperUrl,
                    DestinationPath = legacyDest,
                    DisplayName = "net.minecraft:launchwrapper:1.12"
                }, progress, ct);
            }

            libs.Add(new ResolvedLibrary
            {
                Name = "net.minecraft:launchwrapper:1.12",
                RelativePath = legacyRel,
                Url = LegacyLaunchWrapperUrl
            });
        }

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = $"{mcVersion}-OptiFine_{selected.LoaderVersion}",
            MainClass = "net.minecraft.launchwrapper.Launch",
            Libraries = libs,
            ExtraGameArgs = ["--tweakClass", "optifine.OptiFineTweaker"]
        };
    }

    private async Task<string?> ResolveOptiFineDownloadUrlAsync(LoaderVersionInfo selected, CancellationToken ct)
    {
        var url = selected.DownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (!url.Contains("optifine.net/adloadx", StringComparison.OrdinalIgnoreCase))
            return url;

        try
        {
            var html = await _http.GetStringAsync(url, ct);
            var m = AdloadxDownloadRegex().Match(html);
            if (m.Success)
            {
                var rel = m.Groups["dl"].Value.Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase);
                return $"https://optifine.net/{rel.TrimStart('/')}";
            }
        }
        catch
        {
            // Fallback to BMCLAPI below
        }

        // BMCLAPI fallback if optifine.net rate-limits or blocks automated fetch
        if (!string.IsNullOrWhiteSpace(selected.MinecraftVersion) &&
            !string.IsNullOrWhiteSpace(selected.LoaderVersion))
        {
            var lastUnderscore = selected.LoaderVersion.LastIndexOf('_');
            if (lastUnderscore > 0)
            {
                var type = selected.LoaderVersion[..lastUnderscore];
                var patch = selected.LoaderVersion[(lastUnderscore + 1)..];
                if (!string.IsNullOrWhiteSpace(type) && !string.IsNullOrWhiteSpace(patch))
                {
                    return $"{OptiFineMirrorDownloadBase}/{Uri.EscapeDataString(selected.MinecraftVersion)}/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(patch)}";
                }
            }
        }

        return null;
    }

    private static async Task<bool> RunOptiFinePatcherAsync(
        string javaExe,
        string vanillaJar,
        string optiFineInstallerJar,
        string outputJar,
        CancellationToken ct)
    {
        var consoleJava = OperatingSystem.IsWindows() && javaExe.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(javaExe)!, "java.exe")
            : javaExe;

        var tmpOut = outputJar + ".tmp";
        try
        {
            if (File.Exists(tmpOut)) File.Delete(tmpOut);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = File.Exists(consoleJava) ? consoleJava : javaExe,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.StartInfo.ArgumentList.Add("-cp");
            proc.StartInfo.ArgumentList.Add(optiFineInstallerJar);
            proc.StartInfo.ArgumentList.Add("optifine.Patcher");
            proc.StartInfo.ArgumentList.Add(vanillaJar);
            proc.StartInfo.ArgumentList.Add(optiFineInstallerJar);
            proc.StartInfo.ArgumentList.Add(tmpOut);

            if (!proc.Start()) return false;

            // Drain stdout & stderr concurrently to prevent Windows 4KB pipe deadlock
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await Task.WhenAll(proc.WaitForExitAsync(timeoutCts.Token), stdoutTask, stderrTask);

            if (proc.ExitCode == 0 && File.Exists(tmpOut) && new FileInfo(tmpOut).Length > 100_000)
            {
                File.Move(tmpOut, outputJar, overwrite: true);
                return true;
            }

            var errText = await stderrTask;
            LauncherLogger.Current?.Error("OptiFine", $"OptiFine Patcher exit={proc.ExitCode}: {errText}".Trim());
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { /* ignore */ }
            return false;
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("OptiFine", $"Ошибка OptiFine Patcher: {ex.Message}");
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { /* ignore */ }
            return false;
        }
    }

    public Task<string?> PrepareServerJarAsync(
        string mcVersion,
        string? loaderVersion,
        string serverDirectory,
        string? javaExecutable,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
        => Task.FromResult<string?>(null);

    public void Dispose() => _http.Dispose();

    private sealed class OptiFineMirrorItemDto
    {
        [JsonPropertyName("mcversion")]
        public string McVersion { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("patch")]
        public string Patch { get; set; } = string.Empty;

        [JsonPropertyName("filename")]
        public string Filename { get; set; } = string.Empty;
    }
}
