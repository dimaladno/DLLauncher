using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

/// <summary>
/// Zero-browser, zero-archive mod / resourcepack / shader manager.
/// Installs content from Modrinth API v2 (with automatic recursive dependency downloads!) and CurseForge API v1,
/// supports 1-click FPS Boost Pack, drag &amp; drop, .jar &lt;-&gt; .jar.disabled toggling, and compatibility checking.
/// </summary>
public sealed partial class ModService : IModService, IDisposable
{
    private const string ModrinthApiBase = "https://api.modrinth.com/v2";
    private const string CurseForgeApiBase = "https://api.curseforge.com/v1";

    private static readonly HashSet<string> BuiltInDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "java", "fabricloader", "fabric-loader", "forge", "neoforge", "quilt_loader",
        "mixinextras", "fmlcore", "lowcodelanguage", "javafml"
    };

    private readonly ISettingsService _settings;
    private readonly IDownloadService _downloads;
    private readonly HttpClient _http;

    [GeneratedRegex(@"modId\s*=\s*""(?<val>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex TomlModIdRegex();

    [GeneratedRegex(@"displayName\s*=\s*""(?<val>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex TomlDisplayNameRegex();

    [GeneratedRegex(@"version\s*=\s*""(?<val>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex TomlVersionRegex();

    [GeneratedRegex(@"\[\[dependencies\.[^\]]+\]\](?:(?!\[\[).)*?modId\s*=\s*""(?<dep>[^""]+)""(?:(?!\[\[).)*?mandatory\s*=\s*true", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TomlMandatoryDepRegex();

    public ModService(ISettingsService settings, IDownloadService downloads)
    {
        _settings = settings;
        _downloads = downloads;
        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(30), maxResponseContentBufferBytes: 8 * 1024 * 1024);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{UpdateService.CurrentVersionString} (by dimaladno)");
    }

    public string GetModsDirectory(LaunchProfile profile)
    {
        var dir = Path.Combine(_settings.GetProfileDirectory(profile), "mods");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string GetContentDirectory(LaunchProfile profile, ModContentType contentType)
    {
        var folder = contentType switch
        {
            ModContentType.ResourcePack => "resourcepacks",
            ModContentType.Shader => "shaderpacks",
            ModContentType.Datapack => "datapacks",
            _ => "mods"
        };
        var dir = Path.Combine(_settings.GetProfileDirectory(profile), folder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public Task<IReadOnlyList<InstalledMod>> ScanInstalledModsAsync(LaunchProfile profile, CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<InstalledMod>>(() =>
        {
            var items = new List<InstalledMod>();

            // 1. Mods (.jar / .jar.disabled)
            var modsDir = GetModsDirectory(profile);
            foreach (var file in Directory.EnumerateFiles(modsDir)
                .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                items.Add(InspectModFile(file));
            }

            // 2. Resource packs, Shaders & Datapacks (.zip / .zip.disabled)
            (ModContentType Type, string Folder)[] packFolders =
            [
                (ModContentType.ResourcePack, "resourcepacks"),
                (ModContentType.Shader, "shaderpacks"),
                (ModContentType.Datapack, "datapacks")
            ];
            var profileDir = _settings.GetProfileDirectory(profile);
            foreach (var (contentType, folderName) in packFolders)
            {
                var dir = Path.Combine(profileDir, folderName);
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.EnumerateFiles(dir)
                    .Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    items.Add(InspectPackArchive(file, contentType));
                }
            }

            AnalyzeCompatibility(profile, items);
            return items;
        }, ct);
    }

    public Task<InstalledMod?> ToggleModAsync(InstalledMod mod, CancellationToken ct = default)
    {
        return Task.Run<InstalledMod?>(() =>
        {
            if (!File.Exists(mod.FullPath)) return null;

            string newPath;
            if (mod.IsEnabled &&
                (mod.FullPath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                 mod.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                newPath = mod.FullPath + ".disabled";
            }
            else if (!mod.IsEnabled && mod.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                newPath = mod.FullPath[..^".disabled".Length];
            }
            else
            {
                return mod;
            }

            File.Move(mod.FullPath, newPath, overwrite: true);
            return mod.ContentType == ModContentType.Mod
                ? InspectModFile(newPath)
                : InspectPackArchive(newPath, mod.ContentType);
        }, ct);
    }

    public Task DeleteModAsync(InstalledMod mod, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (File.Exists(mod.FullPath))
                File.Delete(mod.FullPath);
        }, ct);
    }

    public Task<int> InstallLocalFilesAsync(LaunchProfile profile, IEnumerable<string> sourceFilePaths, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var modsDir = GetModsDirectory(profile);
            var count = 0;

            foreach (var src in sourceFilePaths)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(src)) continue;

                string? targetSubDir = null;
                if (src.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                    src.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                {
                    targetSubDir = modsDir;
                }
                else if (src.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(src);
                    var sub = name.Contains("shader", StringComparison.OrdinalIgnoreCase) || name.Contains("bsl", StringComparison.OrdinalIgnoreCase) || name.Contains("complementary", StringComparison.OrdinalIgnoreCase)
                        ? "shaderpacks"
                        : "resourcepacks";
                    targetSubDir = Path.Combine(_settings.GetProfileDirectory(profile), sub);
                    Directory.CreateDirectory(targetSubDir);
                }

                if (targetSubDir is null) continue;

                var safeSrcName = Path.GetFileName(src);
                if (!PathSecurityGuard.IsSafeSingleFileName(safeSrcName, ".jar", ".zip", ".disabled") ||
                    PathSecurityGuard.ContainsReparsePointInTree(src))
                    continue;
                var dest = Path.Combine(targetSubDir, safeSrcName);
                if (!PathSecurityGuard.IsPathInside(targetSubDir, dest)) continue;
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(src, dest, overwrite: true);
                    count++;
                }
            }

            return count;
        }, ct);
    }

    public async Task<IReadOnlyList<RemoteModItem>> SearchModsAsync(
        string query,
        string mcVersion,
        LoaderType loader,
        ModSearchSource source,
        ModContentType contentType = ModContentType.Mod,
        string? category = null,
        string sortBy = "downloads",
        CancellationToken ct = default)
    {
        if (source == ModSearchSource.CurseForge && contentType == ModContentType.Mod)
            return await SearchCurseForgeAsync(query, mcVersion, loader, ct);

        return await SearchModrinthAsync(query, mcVersion, loader, contentType, category, sortBy, ct);
    }

    private async Task<IReadOnlyList<RemoteModItem>> SearchModrinthAsync(
        string query,
        string mcVersion,
        LoaderType loader,
        ModContentType contentType,
        string? category,
        string sortBy,
        CancellationToken ct)
    {
        try
        {
            var projectTypeSlug = contentType switch
            {
                ModContentType.ResourcePack => "resourcepack",
                ModContentType.Shader => "shader",
                ModContentType.Datapack => "datapack",
                _ => "mod"
            };

            var facets = new List<string> { $"[\"project_type:{projectTypeSlug}\"]" };

            if (contentType == ModContentType.Mod)
            {
                var loaderSlug = MapLoaderToModrinth(loader);
                if (!string.IsNullOrWhiteSpace(loaderSlug))
                    facets.Add($"[\"categories:{loaderSlug}\"]");
            }

            if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "all", StringComparison.OrdinalIgnoreCase))
                facets.Add($"[\"categories:{category}\"]");

            if (!string.IsNullOrWhiteSpace(mcVersion))
                facets.Add($"[\"versions:{mcVersion}\"]");

            var safeSort = sortBy is "downloads" or "updated" or "newest" or "relevance" ? sortBy : "downloads";
            var facetsParam = "[" + string.Join(",", facets) + "]";
            var url = $"{ModrinthApiBase}/search?query={Uri.EscapeDataString(query ?? string.Empty)}&facets={Uri.EscapeDataString(facetsParam)}&index={safeSort}&limit=24";

            var json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("hits", out var hits))
                return [];

            var list = new List<RemoteModItem>();
            foreach (var hit in hits.EnumerateArray())
            {
                list.Add(new RemoteModItem
                {
                    ProjectId = hit.TryGetProperty("project_id", out var pid) ? pid.GetString() ?? "" : "",
                    Slug = hit.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
                    Title = hit.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    Description = hit.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                    Author = hit.TryGetProperty("author", out var a) ? a.GetString() ?? "" : "",
                    Downloads = hit.TryGetProperty("downloads", out var dl) ? dl.GetInt64() : 0,
                    IconUrl = hit.TryGetProperty("icon_url", out var ic) ? ic.GetString() : null,
                    Source = ModSearchSource.Modrinth,
                    ContentType = contentType
                });
            }

            return list;
        }
        catch
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<RemoteModItem>> SearchCurseForgeAsync(
        string query,
        string mcVersion,
        LoaderType loader,
        CancellationToken ct)
    {
        var apiKey = !string.IsNullOrWhiteSpace(_settings.Config.Launcher.CurseForgeApiKey)
            ? _settings.Config.Launcher.CurseForgeApiKey
            : EnvConfig.Get("DL_CURSEFORGE_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            return [];

        try
        {
            var loaderTypeId = loader switch
            {
                LoaderType.Forge => 1,
                LoaderType.Fabric => 4,
                LoaderType.Quilt => 5,
                LoaderType.NeoForge => 6,
                _ => 0
            };

            var url = $"{CurseForgeApiBase}/mods/search?gameId=432&classId=6&searchFilter={Uri.EscapeDataString(query ?? "")}&gameVersion={Uri.EscapeDataString(mcVersion)}&pageSize=20";
            if (loaderTypeId > 0) url += $"&modLoaderType={loaderTypeId}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-api-key", apiKey);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return [];

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return [];

            var list = new List<RemoteModItem>();
            foreach (var item in data.EnumerateArray())
            {
                var author = item.TryGetProperty("authors", out var authors) && authors.GetArrayLength() > 0
                    ? authors[0].GetProperty("name").GetString() ?? ""
                    : "";

                string? iconUrl = null;
                if (item.TryGetProperty("logo", out var logo) && logo.ValueKind == JsonValueKind.Object)
                {
                    if (logo.TryGetProperty("thumbnailUrl", out var thumb)) iconUrl = thumb.GetString();
                    else if (logo.TryGetProperty("url", out var fullUrl)) iconUrl = fullUrl.GetString();
                }

                list.Add(new RemoteModItem
                {
                    ProjectId = item.GetProperty("id").GetInt32().ToString(),
                    Slug = item.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
                    Title = item.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
                    Description = item.TryGetProperty("summary", out var sm) ? sm.GetString() ?? "" : "",
                    Author = author,
                    Downloads = item.TryGetProperty("downloadCount", out var dl) ? dl.GetInt64() : 0,
                    IconUrl = iconUrl,
                    Source = ModSearchSource.CurseForge,
                    ContentType = ModContentType.Mod
                });
            }

            return list;
        }
        catch
        {
            return [];
        }
    }

    public async Task<(bool Success, int InstalledCount, string Message)> DownloadAndInstallModAsync(
        LaunchProfile profile,
        RemoteModItem mod,
        CancellationToken ct = default)
    {
        if (mod.Source == ModSearchSource.Modrinth)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var installedCount = await InstallModrinthRecursiveAsync(profile, mod.ProjectId, mod.Title, mod.ContentType, visited, depth: 0, ct);
            if (installedCount > 0)
            {
                var depNote = installedCount > 1 ? $" (+ {installedCount - 1} обязат. зависимостей)" : "";
                return (true, installedCount, $"Установлено «{mod.Title}»{depNote} без браузера и архивов!");
            }

            return (false, 0, $"Не найдена совместимая сборка «{mod.Title}» для MC {profile.MinecraftVersion} ({profile.PrimaryLoader}).");
        }

        var cfOk = await InstallFromCurseForgeAsync(profile, mod, ct);
        return cfOk
            ? (true, 1, $"Установлен «{mod.Title}» с CurseForge.")
            : (false, 0, $"Не удалось скачать «{mod.Title}» с CurseForge.");
    }

    /// <summary>
    /// 1-click FPS Boost Pack: installs Sodium + Lithium + Iris + Fabric API (Fabric/Quilt)
    /// or Embeddium + FerriteCore + Oculus (Forge/NeoForge) directly without browser or zip files.
    /// </summary>
    public async Task<(int InstalledCount, string Summary)> InstallFpsBoostPackAsync(LaunchProfile profile, CancellationToken ct = default)
    {
        string[] slugs = profile.PrimaryLoader switch
        {
            LoaderType.Fabric or LoaderType.Quilt => ["fabric-api", "sodium", "lithium", "ferrite-core", "entityculling", "immediatelyfast", "modernfix"],
            LoaderType.Forge or LoaderType.NeoForge => ["embeddium", "ferrite-core", "entityculling", "modernfix"],
            _ => []
        };

        if (slugs.Length == 0)
            return (0, "Для пресета «Слабый ПК» выберите загрузчик Fabric, Quilt, Forge или NeoForge.");

        var total = 0;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var slug in slugs)
        {
            ct.ThrowIfCancellationRequested();
            total += await InstallModrinthRecursiveAsync(profile, slug, slug, ModContentType.Mod, visited, depth: 0, ct);
        }

        return total > 0
            ? (total, $"FPS-пак готов: установлено {total} модов оптимизации для {profile.MinecraftVersion} ({profile.PrimaryLoader})!")
            : (0, $"Не найдено сборок FPS-пака для {profile.MinecraftVersion} ({profile.PrimaryLoader}).");
    }

    public IReadOnlyList<CuratedModpackPreset> GetCuratedModpacks() =>
    [
        new CuratedModpackPreset
        {
            Id = "ultra-fps",
            Name = "Ultra FPS Boost",
            Tagline = "Максимум FPS даже на слабом ноутбуке",
            Description = "Sodium + Lithium + Iris + EntityCulling + FerriteCore + ImmediatelyFast + Mod Menu. Работает плавно и поддерживает шейдеры.",
            CategoryBadge = "ОПТИМИЗАЦИЯ",
            AccentHex = "#34D399",
            MinecraftVersion = "1.21.1",
            Loader = LoaderType.Fabric,
            RecommendedRamMb = 4096,
            ModSlugs = ["fabric-api", "sodium", "lithium", "iris", "entityculling", "ferrite-core", "immediatelyfast", "modmenu"]
        },
        new CuratedModpackPreset
        {
            Id = "cozy-vanilla",
            Name = "Ванилла+ (Cozy)",
            Tagline = "Уютное улучшение ванильного выживания",
            Description = "AppleSkin, Jade (подсказки блоков), Mouse Tweaks, Continuity, объёмный звук и оптимизация на базе Sodium + Lithium.",
            CategoryBadge = "ВАНИЛЛА+",
            AccentHex = "#38BDF8",
            MinecraftVersion = "1.21.1",
            Loader = LoaderType.Fabric,
            RecommendedRamMb = 4096,
            ModSlugs = ["fabric-api", "sodium", "lithium", "appleskin", "jade", "mouse-tweaks", "modmenu", "continuity", "sound-physics-remastered"]
        },
        new CuratedModpackPreset
        {
            Id = "rpg-adventure",
            Name = "Приключения и Данжи",
            Tagline = "Новая генерация мира, данжи и путешествия",
            Description = "Terralith, Waystones, Traveler's Backpack, Nature's Compass, Better Dungeons, Better Strongholds и Jade.",
            CategoryBadge = "ПРИКЛЮЧЕНИЯ",
            AccentHex = "#A855F7",
            MinecraftVersion = "1.21.1",
            Loader = LoaderType.Fabric,
            RecommendedRamMb = 6144,
            ModSlugs = ["fabric-api", "sodium", "terralith", "waystones", "travelersbackpack", "natures-compass", "yungs-better-dungeons", "yungs-better-strongholds", "jade"]
        },
        new CuratedModpackPreset
        {
            Id = "create-tech",
            Name = "Технологии • Create",
            Tagline = "Механизмы, заводы, поезда и автоматизация",
            Description = "Классическая индустриальная сборка: Create, JEI, Jade, JourneyMap, Sophisticated Backpacks и оптимизация Embeddium + FerriteCore.",
            CategoryBadge = "ТЕХНО",
            AccentHex = "#F97316",
            MinecraftVersion = "1.20.1",
            Loader = LoaderType.Forge,
            RecommendedRamMb = 6144,
            ModSlugs = ["create", "jei", "jade", "journeymap", "sophisticated-backpacks", "embeddium", "ferrite-core"]
        },
        new CuratedModpackPreset
        {
            Id = "cinema-shaders",
            Name = "Киношные Шейдеры",
            Tagline = "Сочная графика с готовыми шейдерами в 1 клик",
            Description = "Sodium + Iris + Fresh/ETF/EMF анимации мобов + сразу установлены топовые шейдеры Complementary Reimagined и BSL.",
            CategoryBadge = "ГРАФИКА",
            AccentHex = "#F472B6",
            MinecraftVersion = "1.21.1",
            Loader = LoaderType.Fabric,
            RecommendedRamMb = 6144,
            ModSlugs = ["fabric-api", "sodium", "iris", "entity-texture-features", "entity-model-features", "modmenu"],
            ShaderSlugs = ["complementary-reimagined", "bsl-shaders"]
        },
        new CuratedModpackPreset
        {
            Id = "pvp-pro",
            Name = "PvP и Выживание Pro",
            Tagline = "Чистый HUD, зум, FullBright и высокий FPS",
            Description = "Минимальная задержка кадров: Sodium + Lithium + EntityCulling + Zoomify + Gamma Utils + AppleSkin.",
            CategoryBadge = "PVP",
            AccentHex = "#FBBF24",
            MinecraftVersion = "1.21.1",
            Loader = LoaderType.Fabric,
            RecommendedRamMb = 4096,
            ModSlugs = ["fabric-api", "sodium", "lithium", "entityculling", "appleskin", "zoomify", "gamma-utils", "modmenu"]
        }
    ];

    public async Task<(LaunchProfile Profile, int InstalledCount, string Summary)> InstallCuratedModpackAsync(
        CuratedModpackPreset preset,
        CancellationToken ct = default)
    {
        var profileId = $"preset-{preset.Id}";
        var profile = _settings.Config.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            profile = new LaunchProfile
            {
                Id = profileId,
                Name = preset.Name,
                MinecraftVersion = preset.MinecraftVersion,
                PrimaryLoader = preset.Loader,
                CustomMaxRamMb = preset.RecommendedRamMb,
                ProfileDirectoryName = profileId
            };
            _settings.Config.Profiles.Add(profile);
        }
        else
        {
            profile.MinecraftVersion = preset.MinecraftVersion;
            profile.PrimaryLoader = preset.Loader;
            profile.CustomMaxRamMb = preset.RecommendedRamMb;
        }

        _settings.Config.SelectedProfileId = profile.Id;
        await _settings.SaveAsync(ct);

        var total = 0;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var slug in preset.ModSlugs)
        {
            ct.ThrowIfCancellationRequested();
            total += await InstallModrinthRecursiveAsync(profile, slug, slug, ModContentType.Mod, visited, depth: 0, ct);
        }

        foreach (var shaderSlug in preset.ShaderSlugs)
        {
            ct.ThrowIfCancellationRequested();
            total += await InstallModrinthRecursiveAsync(profile, shaderSlug, shaderSlug, ModContentType.Shader, visited, depth: 0, ct);
        }

        var msg = total > 0
            ? $"Сборка «{preset.Name}» ({preset.MinecraftVersion} • {preset.Loader}) готова: установлено {total} файлов!"
            : $"Профиль «{preset.Name}» создан, но Modrinth не отдал файлы (проверьте интернет).";

        return (profile, total, msg);
    }

    private async Task<int> InstallModrinthRecursiveAsync(
        LaunchProfile profile,
        string projectIdOrSlug,
        string displayTitle,
        ModContentType contentType,
        HashSet<string> visited,
        int depth,
        CancellationToken ct)
    {
        if (depth > 2 || string.IsNullOrWhiteSpace(projectIdOrSlug) || !visited.Add(projectIdOrSlug))
            return 0;

        try
        {
            var queryParts = new List<string>();
            if (contentType == ModContentType.Mod)
            {
                var loaderSlug = MapLoaderToModrinth(profile.PrimaryLoader);
                if (!string.IsNullOrWhiteSpace(loaderSlug))
                    queryParts.Add($"loaders={Uri.EscapeDataString($"[\"{loaderSlug}\"]")}");
            }

            if (!string.IsNullOrWhiteSpace(profile.MinecraftVersion))
                queryParts.Add($"game_versions={Uri.EscapeDataString($"[\"{profile.MinecraftVersion}\"]")}");

            var url = $"{ModrinthApiBase}/project/{Uri.EscapeDataString(projectIdOrSlug)}/version" +
                      (queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : "");

            var json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return 0;

            var latestVersion = doc.RootElement[0];
            if (!latestVersion.TryGetProperty("files", out var files) || files.GetArrayLength() == 0)
                return 0;

            JsonElement chosenFile = files[0];
            foreach (var f in files.EnumerateArray())
            {
                if (f.TryGetProperty("primary", out var isPrimary) && isPrimary.GetBoolean())
                {
                    chosenFile = f;
                    break;
                }
            }

            var dlUrl = chosenFile.GetProperty("url").GetString();
            var filename = chosenFile.GetProperty("filename").GetString();
            string? sha1 = null;
            string? sha256 = null;
            if (chosenFile.TryGetProperty("hashes", out var hashes))
            {
                if (hashes.TryGetProperty("sha1", out var s1)) sha1 = s1.GetString();
                if (hashes.TryGetProperty("sha256", out var s256)) sha256 = s256.GetString();
            }

            if (string.IsNullOrWhiteSpace(dlUrl) ||
                !UrlSecurityGuard.ValidateHttpsUrl(dlUrl, allowLoopbackHttp: false) ||
                !PathSecurityGuard.IsSafeSingleFileName(filename, ".jar", ".zip", ".litemod"))
            {
                SecurityAuditService.Current?.Record("MOD_UNSAFE_DOWNLOAD_BLOCKED", WarningSeverity.Warning,
                    $"Blocked unsafe Modrinth file/URL '{filename}'.");
                return 0;
            }

            var targetDir = GetContentDirectory(profile, contentType);
            var destPath = Path.Combine(targetDir, Path.GetFileName(filename!));
            if (!PathSecurityGuard.IsPathInside(targetDir, destPath))
                return 0;

            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = dlUrl,
                DestinationPath = destPath,
                ExpectedSha1 = sha1,
                ExpectedSha256 = sha256,
                DisplayName = displayTitle
            }, ct: ct);

            var installed = 1;

            // Automatically install REQUIRED dependencies (e.g. Fabric API, Cloth Config, Architectury)
            if (contentType == ModContentType.Mod &&
                latestVersion.TryGetProperty("dependencies", out var deps) &&
                deps.ValueKind == JsonValueKind.Array)
            {
                foreach (var dep in deps.EnumerateArray())
                {
                    var depType = dep.TryGetProperty("dependency_type", out var dt) ? dt.GetString() : null;
                    if (!string.Equals(depType, "required", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var depProjectId = dep.TryGetProperty("project_id", out var pid) ? pid.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(depProjectId))
                    {
                        installed += await InstallModrinthRecursiveAsync(
                            profile, depProjectId, $"Зависимость {depProjectId}", ModContentType.Mod, visited, depth + 1, ct);
                    }
                }
            }

            return installed;
        }
        catch
        {
            return 0;
        }
    }

    private async Task<bool> InstallFromCurseForgeAsync(LaunchProfile profile, RemoteModItem mod, CancellationToken ct)
    {
        var apiKey = !string.IsNullOrWhiteSpace(_settings.Config.Launcher.CurseForgeApiKey)
            ? _settings.Config.Launcher.CurseForgeApiKey
            : EnvConfig.Get("DL_CURSEFORGE_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey)) return false;

        try
        {
            var url = $"{CurseForgeApiBase}/mods/{mod.ProjectId}/files?gameVersion={Uri.EscapeDataString(profile.MinecraftVersion)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-api-key", apiKey);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return false;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.GetArrayLength() == 0)
                return false;

            var fileObj = data[0];
            var dlUrl = fileObj.TryGetProperty("downloadUrl", out var u) ? u.GetString() : null;
            var fileName = fileObj.TryGetProperty("fileName", out var fn) ? fn.GetString() : null;
            if (string.IsNullOrWhiteSpace(dlUrl) ||
                !UrlSecurityGuard.ValidateHttpsUrl(dlUrl, allowLoopbackHttp: false) ||
                !PathSecurityGuard.IsSafeSingleFileName(fileName, ".jar", ".zip", ".litemod"))
            {
                SecurityAuditService.Current?.Record("MOD_UNSAFE_DOWNLOAD_BLOCKED", WarningSeverity.Warning,
                    $"Blocked unsafe CurseForge file/URL '{fileName}'.");
                return false;
            }

            string? cfSha1 = null;
            if (fileObj.TryGetProperty("hashes", out var cfHashes) && cfHashes.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in cfHashes.EnumerateArray())
                {
                    if (h.TryGetProperty("algo", out var algoEl) && algoEl.GetInt32() == 1 &&
                        h.TryGetProperty("value", out var vEl))
                    {
                        cfSha1 = vEl.GetString();
                        break;
                    }
                }
            }

            var modsDir = GetModsDirectory(profile);
            var destPath = Path.Combine(modsDir, Path.GetFileName(fileName!));
            if (!PathSecurityGuard.IsPathInside(modsDir, destPath))
                return false;

            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = dlUrl,
                DestinationPath = destPath,
                ExpectedSha1 = cfSha1,
                DisplayName = mod.Title
            }, ct: ct);

            return true;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<ModDependencyWarning> AnalyzeCompatibility(LaunchProfile profile, IReadOnlyList<InstalledMod> mods)
    {
        var allWarnings = new List<ModDependencyWarning>();
        var activeModIds = new HashSet<string>(
            mods.Where(m => m.IsEnabled && !string.IsNullOrWhiteSpace(m.ModId)).Select(m => m.ModId),
            StringComparer.OrdinalIgnoreCase);

        foreach (var mod in mods)
        {
            mod.Warnings.Clear();
            if (!mod.IsEnabled || mod.ContentType != ModContentType.Mod) continue;

            if (profile.PrimaryLoader == LoaderType.Vanilla)
            {
                var w = new ModDependencyWarning
                {
                    ModName = mod.Name,
                    Message = $"Профиль использует Vanilla — мод «{mod.Name}» не загрузится без загрузчика ({mod.LoaderLabel}).",
                    Severity = WarningSeverity.Error
                };
                mod.Warnings.Add(w);
                allWarnings.Add(w);
            }
            else if (mod.DetectedLoader.HasValue && !IsLoaderCompatible(profile.PrimaryLoader, mod.DetectedLoader.Value))
            {
                var w = new ModDependencyWarning
                {
                    ModName = mod.Name,
                    Message = $"Несовместимый загрузчик: «{mod.Name}» собран для {mod.DetectedLoader.Value}, а профиль использует {profile.PrimaryLoader}.",
                    Severity = WarningSeverity.Error
                };
                mod.Warnings.Add(w);
                allWarnings.Add(w);
            }

            foreach (var dep in mod.RequiredDependencies)
            {
                if (BuiltInDependencies.Contains(dep)) continue;
                if (activeModIds.Contains(dep)) continue;
                if ((dep.Equals("fabric", StringComparison.OrdinalIgnoreCase) && activeModIds.Contains("fabric-api")) ||
                    (dep.Equals("fabric-api", StringComparison.OrdinalIgnoreCase) && activeModIds.Contains("fabric")))
                    continue;

                var w = new ModDependencyWarning
                {
                    ModName = mod.Name,
                    Message = $"Для «{mod.Name}» требуется зависимость «{dep}».",
                    Severity = WarningSeverity.Warning
                };
                mod.Warnings.Add(w);
                allWarnings.Add(w);
            }
        }

        return allWarnings;
    }

    private static bool IsLoaderCompatible(LoaderType profileLoader, LoaderType modLoader)
    {
        if (profileLoader == modLoader) return true;
        if (profileLoader == LoaderType.Quilt && modLoader == LoaderType.Fabric) return true;
        if (profileLoader == LoaderType.Forge && modLoader == LoaderType.OptiFine) return true;
        return false;
    }

    private static InstalledMod InspectPackArchive(string path, ModContentType contentType)
    {
        var fi = new FileInfo(path);
        var isEnabled = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        var cleanBaseName = isEnabled
            ? Path.GetFileNameWithoutExtension(path)
            : Path.GetFileNameWithoutExtension(path[..^".disabled".Length]);

        var item = new InstalledMod
        {
            FileName = fi.Name,
            FullPath = path,
            ModId = cleanBaseName.ToLowerInvariant(),
            Name = cleanBaseName,
            ContentType = contentType,
            IsEnabled = isEnabled,
            FileSizeBytes = fi.Length
        };

        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.GetEntry("pack.mcmeta") is { } metaEntry)
            {
                using var sr = new StreamReader(metaEntry.Open());
                using var doc = JsonDocument.Parse(sr.ReadToEnd());
                if (doc.RootElement.TryGetProperty("pack", out var packObj))
                {
                    if (packObj.TryGetProperty("description", out var desc))
                    {
                        item.Description = desc.ValueKind == JsonValueKind.String
                            ? desc.GetString() ?? string.Empty
                            : desc.ToString();
                    }
                    if (packObj.TryGetProperty("pack_format", out var fmt) && fmt.ValueKind == JsonValueKind.Number)
                        item.Version = $"fmt {fmt.GetInt32()}";
                }
            }
        }
        catch { /* fallback to filename */ }

        return item;
    }

    private static InstalledMod InspectModFile(string path)
    {
        var fi = new FileInfo(path);
        var isEnabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        var cleanBaseName = isEnabled
            ? Path.GetFileNameWithoutExtension(path)
            : Path.GetFileNameWithoutExtension(path[..^".disabled".Length]);

        var mod = new InstalledMod
        {
            FileName = fi.Name,
            FullPath = path,
            ModId = cleanBaseName.ToLowerInvariant(),
            Name = cleanBaseName,
            IsEnabled = isEnabled,
            FileSizeBytes = fi.Length
        };

        try
        {
            using var zip = ZipFile.OpenRead(path);

            if (zip.GetEntry("fabric.mod.json") is { } fabricEntry)
            {
                mod.DetectedLoader = LoaderType.Fabric;
                using var sr = new StreamReader(fabricEntry.Open());
                using var doc = JsonDocument.Parse(sr.ReadToEnd());
                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var id)) mod.ModId = id.GetString() ?? mod.ModId;
                if (root.TryGetProperty("name", out var name)) mod.Name = name.GetString() ?? mod.Name;
                if (root.TryGetProperty("version", out var ver)) mod.Version = ver.GetString() ?? mod.Version;
                if (root.TryGetProperty("description", out var desc)) mod.Description = desc.GetString() ?? "";
                if (root.TryGetProperty("depends", out var deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in deps.EnumerateObject()) mod.RequiredDependencies.Add(p.Name);
                }
                return mod;
            }

            if (zip.GetEntry("quilt.mod.json") is { } quiltEntry)
            {
                mod.DetectedLoader = LoaderType.Quilt;
                using var sr = new StreamReader(quiltEntry.Open());
                using var doc = JsonDocument.Parse(sr.ReadToEnd());
                if (doc.RootElement.TryGetProperty("quilt_loader", out var ql))
                {
                    if (ql.TryGetProperty("id", out var id)) mod.ModId = id.GetString() ?? mod.ModId;
                    if (ql.TryGetProperty("version", out var ver)) mod.Version = ver.GetString() ?? mod.Version;
                    if (ql.TryGetProperty("metadata", out var meta))
                    {
                        if (meta.TryGetProperty("name", out var nm)) mod.Name = nm.GetString() ?? mod.Name;
                        if (meta.TryGetProperty("description", out var ds)) mod.Description = ds.GetString() ?? "";
                    }
                }
                return mod;
            }

            if (zip.GetEntry("META-INF/neoforge.mods.toml") is { } neoEntry)
            {
                mod.DetectedLoader = LoaderType.NeoForge;
                ParseModsToml(neoEntry, mod);
                return mod;
            }

            if (zip.GetEntry("META-INF/mods.toml") is { } forgeEntry)
            {
                mod.DetectedLoader = LoaderType.Forge;
                ParseModsToml(forgeEntry, mod);
                return mod;
            }

            if (zip.GetEntry("mcmod.info") is { } legacyEntry)
            {
                mod.DetectedLoader = LoaderType.Forge;
                using var sr = new StreamReader(legacyEntry.Open());
                using var doc = JsonDocument.Parse(sr.ReadToEnd());
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : (doc.RootElement.TryGetProperty("modList", out var ml) ? ml : default);

                if (arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                {
                    var first = arr[0];
                    if (first.TryGetProperty("modid", out var id)) mod.ModId = id.GetString() ?? mod.ModId;
                    if (first.TryGetProperty("name", out var nm)) mod.Name = nm.GetString() ?? mod.Name;
                    if (first.TryGetProperty("version", out var ver)) mod.Version = ver.GetString() ?? mod.Version;
                }
                return mod;
            }

            if (zip.Entries.Any(e => e.FullName.StartsWith("optifine/", StringComparison.OrdinalIgnoreCase)))
            {
                mod.DetectedLoader = LoaderType.OptiFine;
                mod.ModId = "optifine";
                mod.Name = "OptiFine";
            }
        }
        catch { /* fallback to filename */ }

        return mod;
    }

    private static void ParseModsToml(ZipArchiveEntry entry, InstalledMod mod)
    {
        using var sr = new StreamReader(entry.Open());
        var text = sr.ReadToEnd();
        if (TomlModIdRegex().Match(text) is { Success: true } mId) mod.ModId = mId.Groups["val"].Value;
        if (TomlDisplayNameRegex().Match(text) is { Success: true } mName) mod.Name = mName.Groups["val"].Value;
        if (TomlVersionRegex().Match(text) is { Success: true } mVer) mod.Version = mVer.Groups["val"].Value;

        foreach (Match match in TomlMandatoryDepRegex().Matches(text))
        {
            var depId = match.Groups["dep"].Value;
            if (!string.IsNullOrWhiteSpace(depId)) mod.RequiredDependencies.Add(depId);
        }
    }

    private static string MapLoaderToModrinth(LoaderType loader) => loader switch
    {
        LoaderType.Fabric => "fabric",
        LoaderType.Forge => "forge",
        LoaderType.NeoForge => "neoforge",
        LoaderType.Quilt => "quilt",
        LoaderType.LiteLoader => "liteloader",
        _ => string.Empty
    };

    public void Dispose() => _http.Dispose();
}
