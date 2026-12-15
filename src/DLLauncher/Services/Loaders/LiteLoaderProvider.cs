using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services.Loaders;

/// <summary>
/// Legacy LiteLoader provider (Minecraft 1.6.4 – 1.12.2) using official LiteLoader versions.json manifest.
/// </summary>
public sealed class LiteLoaderProvider : ILoaderProvider
{
    private const string ManifestUrl = "https://dl.liteloader.com/versions/versions.json";

    private readonly IDownloadService _downloads;

    public LoaderType LoaderType => LoaderType.LiteLoader;
    public string DisplayName => "LiteLoader";
    public string Description => "Лёгкий legacy-загрузчик для клиентских модов (Minecraft 1.6.4 – 1.12.2).";
    public bool SupportsClient => true;
    public bool SupportsServer => false;

    public LiteLoaderProvider(IDownloadService downloads)
    {
        _downloads = downloads;
    }

    public bool CanStackWith(LoaderType primaryLoader) => primaryLoader == LoaderType.Forge;

    public async Task<IReadOnlyList<LoaderVersionInfo>> GetAvailableVersionsAsync(string mcVersion, CancellationToken ct = default)
    {
        string json;
        try
        {
            json = await _downloads.GetStringCachedAsync(ManifestUrl, "liteloader-versions", TimeSpan.FromHours(12), ct);
        }
        catch
        {
            return [];
        }

        var results = new List<LoaderVersionInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("versions", out var versionsObj) ||
                !versionsObj.TryGetProperty(mcVersion, out var mcObj))
            {
                return [];
            }

            var repoUrl = mcObj.TryGetProperty("repo", out var repoProp) &&
                          repoProp.TryGetProperty("url", out var urlProp)
                ? urlProp.GetString() ?? "https://dl.liteloader.com/versions/"
                : "https://dl.liteloader.com/versions/";
            if (Uri.TryCreate(repoUrl, UriKind.Absolute, out var repoUri) &&
                string.Equals(repoUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(repoUri.Host, "dl.liteloader.com", StringComparison.OrdinalIgnoreCase))
            {
                repoUrl = new UriBuilder(repoUri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.ToString();
            }
            if (!UrlSecurityGuard.ValidateHttpsUrl(repoUrl, allowLoopbackHttp: false))
                repoUrl = "https://dl.liteloader.com/versions/";

            if (mcObj.TryGetProperty("artefacts", out var artefacts) &&
                artefacts.TryGetProperty("com.mumfrey:liteloader", out var llGroup))
            {
                foreach (var prop in llGroup.EnumerateObject())
                {
                    var val = prop.Value;
                    var versionStr = val.TryGetProperty("version", out var vProp) ? vProp.GetString() ?? prop.Name : prop.Name;
                    var fileStr = val.TryGetProperty("file", out var fProp) ? fProp.GetString() : null;
                    var isLatest = string.Equals(prop.Name, "latest", StringComparison.OrdinalIgnoreCase);

                    var dlUrl = !string.IsNullOrWhiteSpace(fileStr)
                        ? $"{repoUrl.TrimEnd('/')}/com/mumfrey/liteloader/{mcVersion}/{fileStr}"
                        : null;

                    results.Add(new LoaderVersionInfo
                    {
                        Loader = LoaderType.LiteLoader,
                        MinecraftVersion = mcVersion,
                        LoaderVersion = versionStr,
                        DisplayName = $"LiteLoader {versionStr}" + (isLatest ? " (Latest)" : ""),
                        Channel = "Legacy",
                        IsRecommended = isLatest,
                        IsCompatible = true,
                        DownloadUrl = dlUrl,
                        ExtraInfo = prop.Value.GetRawText()
                    });
                }
            }
        }
        catch
        {
            return [];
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
            selected = available.FirstOrDefault() ?? selected;
        }

        if (string.IsNullOrWhiteSpace(selected.DownloadUrl))
        {
            return new LoaderInstallResult
            {
                Success = false,
                ErrorMessage = $"LiteLoader не поддерживает Minecraft {mcVersion}."
            };
        }

        var relPath = $"com/mumfrey/liteloader/{mcVersion}/liteloader-{selected.LoaderVersion}.jar";
        var librariesDir = Path.Combine(request.GameDirectory, "libraries");
        var destPath = Path.Combine(librariesDir, relPath.Replace('/', Path.DirectorySeparatorChar));

        var libs = new List<ResolvedLibrary>
        {
            new()
            {
                Name = $"com.mumfrey:liteloader:{selected.LoaderVersion}",
                RelativePath = relPath,
                Url = selected.DownloadUrl
            }
        };

        // Parse extra libraries declared in the LiteLoader artefact metadata
        if (!string.IsNullOrWhiteSpace(selected.ExtraInfo))
        {
            try
            {
                using var doc = JsonDocument.Parse(selected.ExtraInfo);
                if (doc.RootElement.TryGetProperty("libraries", out var extraLibs))
                {
                    foreach (var el in extraLibs.EnumerateArray())
                    {
                        var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var baseUrl = el.TryGetProperty("url", out var u) ? u.GetString() : VersionService.MojangLibrariesBaseUrl;
                        var libRel = VersionService.MavenCoordinateToPath(name);
                        libs.Add(new ResolvedLibrary
                        {
                            Name = name,
                            RelativePath = libRel,
                            Url = $"{(baseUrl ?? VersionService.MojangLibrariesBaseUrl).TrimEnd('/')}/{libRel}"
                        });
                    }
                }
            }
            catch { /* ignore optional metadata parse */ }
        }

        var downloadItems = libs.Select(l => new DownloadItem
        {
            Url = l.Url,
            DestinationPath = Path.Combine(librariesDir, l.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
            DisplayName = l.Name
        }).ToList();

        await _downloads.DownloadBatchAsync(downloadItems, $"LiteLoader {selected.LoaderVersion}", progress, ct);

        return new LoaderInstallResult
        {
            Success = true,
            VersionId = $"{mcVersion}-LiteLoader-{selected.LoaderVersion}",
            MainClass = "net.minecraft.launchwrapper.Launch",
            Libraries = libs,
            ExtraGameArgs = ["--tweakClass", "com.mumfrey.liteloader.launch.LiteLoaderTweaker"]
        };
    }

    public Task<string?> PrepareServerJarAsync(
        string mcVersion,
        string? loaderVersion,
        string serverDirectory,
        string? javaExecutable,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
        => Task.FromResult<string?>(null);
}
