using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Auth;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

/// <summary>
/// Handles public skin uploading, skin resolution (Microsoft / Ely.by / Custom Authlib / DL Skin Server),
/// PNG 64x64 &amp; 64x32 validation, procedural Steve/Alex fallback, and in-game skin injection
/// via authlib-injector (-javaagent), CustomSkinLoader.json, and legacy --skinURL.
/// </summary>
public sealed class SkinService : ISkinService, IDisposable
{
    private const string AuthlibInjectorLatestMetaUrl = "https://authlib-injector.yushi.moe/artifact/latest.json";
    private const string AuthlibInjectorMirrorMetaUrl = "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/latest.json";
    private const string McSkinsUploadUrl = "https://api.minecraftservices.com/minecraft/profile/skins";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly ISettingsService _settings;
    private readonly IDownloadService _downloads;
    private readonly IAuthService _authService;
    private readonly EmbeddedSkinServerService _embeddedServer;
    private readonly HttpClient _http;
    private readonly string _skinsCacheDir;
    private readonly string _wardrobeDir;
    private readonly string _agentsCacheDir;

    public SkinService(
        ISettingsService settings,
        IDownloadService downloads,
        IAuthService authService,
        EmbeddedSkinServerService embeddedServer)
    {
        _settings = settings;
        _downloads = downloads;
        _authService = authService;
        _embeddedServer = embeddedServer;

        _skinsCacheDir = Path.Combine(settings.CacheDirectory, "skins");
        _wardrobeDir = Path.Combine(settings.AppDataRoot, "wardrobe");
        _agentsCacheDir = Path.Combine(settings.CacheDirectory, "agents");
        Directory.CreateDirectory(_skinsCacheDir);
        Directory.CreateDirectory(_wardrobeDir);
        Directory.CreateDirectory(_agentsCacheDir);

        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(25), maxResponseContentBufferBytes: 4 * 1024 * 1024);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DLLauncher/1.0.0 (by dimaladno)");
    }

    public (bool IsValid, int Width, int Height, string? ErrorMessage) ValidateSkinPng(byte[] pngBytes)
    {
        if (pngBytes is null || pngBytes.Length < 24)
            return (false, 0, 0, "Файл повреждён или не является PNG-изображением.");

        for (var i = 0; i < PngSignature.Length; i++)
        {
            if (pngBytes[i] != PngSignature[i])
                return (false, 0, 0, "Поддерживаются только изображения формата PNG.");
        }

        // Verify IHDR chunk header at bytes 12..15
        if (pngBytes[12] != (byte)'I' || pngBytes[13] != (byte)'H' ||
            pngBytes[14] != (byte)'D' || pngBytes[15] != (byte)'R')
        {
            return (false, 0, 0, "Некорректная структура PNG (отсутствует IHDR).");
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));

        if (width != 64 || (height != 64 && height != 32))
        {
            return (false, width, height, $"Неверный размер скина: {width}×{height}. Требуется PNG 64×64 или 64×32.");
        }

        return (true, width, height, null);
    }

    public async Task<ResolvedSkinResult> ResolveSkinAsync(AccountProfile account, bool forceRefresh = false, CancellationToken ct = default)
    {
        var model = string.Equals(account.SkinModel, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
        string? resolvedUrl = account.SkinUrl;
        string sourceLabel = "Локальный кэш";

        try
        {
            // 1. Fetch fresh remote metadata by account type
            if (forceRefresh || string.IsNullOrWhiteSpace(resolvedUrl))
            {
                if (account.Type is AccountType.Microsoft or AccountType.ElyBy or AccountType.CustomAuthlib)
                {
                    var refreshedProfile = await _authService.RefreshProfileAsync(account, ct);
                    if (refreshedProfile is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(refreshedProfile.SkinUrl))
                            resolvedUrl = refreshedProfile.SkinUrl;
                        model = refreshedProfile.SkinModel;
                        sourceLabel = account.TypeDisplayName;
                    }
                }
                else
                {
                    // Offline account -> query DL Skin Server REST API ({ "skinUrl": "...", "model": "slim"|"classic" })
                    var remoteMeta = await QuerySkinServerMetadataAsync(account, ct);
                    if (remoteMeta is not null && !string.IsNullOrWhiteSpace(remoteMeta.SkinUrl))
                    {
                        resolvedUrl = remoteMeta.SkinUrl;
                        model = string.Equals(remoteMeta.Model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
                        account.SkinUrl = resolvedUrl;
                        account.SkinModel = model;
                        sourceLabel = "DL Skin Server";
                    }
                }
            }

            // 2. Download PNG bytes from resolved remote URL
            if (!string.IsNullOrWhiteSpace(resolvedUrl))
            {
                var cacheFile = GetSkinCachePath(account);
                if (!forceRefresh && File.Exists(cacheFile))
                {
                    var cachedBytes = await File.ReadAllBytesAsync(cacheFile, ct);
                    if (ValidateSkinPng(cachedBytes).IsValid)
                    {
                        return new ResolvedSkinResult
                        {
                            PngBytes = cachedBytes,
                            SkinUrl = resolvedUrl,
                            Model = model,
                            IsFallbackDefault = false,
                            SourceDescription = $"{sourceLabel} (кэш)"
                        };
                    }
                }

                var pngBytes = await _http.GetByteArrayAsync(resolvedUrl, ct);
                if (ValidateSkinPng(pngBytes).IsValid)
                {
                    Directory.CreateDirectory(_skinsCacheDir);
                    await File.WriteAllBytesAsync(cacheFile, pngBytes, ct);
                    account.LocalSkinPath = cacheFile;

                    return new ResolvedSkinResult
                    {
                        PngBytes = pngBytes,
                        SkinUrl = resolvedUrl,
                        Model = model,
                        IsFallbackDefault = false,
                        SourceDescription = sourceLabel
                    };
                }
            }

            // 3. Fallback to user's locally uploaded PNG if remote server is offline
            if (!string.IsNullOrWhiteSpace(account.LocalSkinPath) && File.Exists(account.LocalSkinPath))
            {
                var localBytes = await File.ReadAllBytesAsync(account.LocalSkinPath, ct);
                if (ValidateSkinPng(localBytes).IsValid)
                {
                    return new ResolvedSkinResult
                    {
                        PngBytes = localBytes,
                        SkinUrl = account.SkinUrl,
                        Model = model,
                        IsFallbackDefault = false,
                        SourceDescription = "Локальный PNG"
                    };
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Skins", $"Используется стандартный скин для {account.Username}: {ex.Message}");
        }

        // 4. Guaranteed Steve / Alex default fallback
        var isSlim = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase);
        return new ResolvedSkinResult
        {
            PngBytes = GenerateDefaultSkinPng(isSlim),
            SkinUrl = null,
            Model = model,
            IsFallbackDefault = true,
            SourceDescription = isSlim ? "Скин по умолчанию (Алекс)" : "Скин по умолчанию (Стив)"
        };
    }

    public async Task<SkinUploadResult> UploadSkinAsync(
        AccountProfile account,
        string localPngPath,
        string model,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localPngPath) || !File.Exists(localPngPath))
            return new SkinUploadResult { Success = false, Message = "Файл скина не найден." };

        var normalizedModel = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";

        byte[] pngBytes;
        try
        {
            pngBytes = await File.ReadAllBytesAsync(localPngPath, ct);
        }
        catch (Exception ex)
        {
            return new SkinUploadResult { Success = false, Message = $"Не удалось прочитать файл: {ex.Message}" };
        }

        var (isValid, _, _, validationError) = ValidateSkinPng(pngBytes);
        if (!isValid)
            return new SkinUploadResult { Success = false, Message = validationError };

        // Always save locally first AND keep a copy in Wardrobe gallery
        Directory.CreateDirectory(_skinsCacheDir);
        Directory.CreateDirectory(_wardrobeDir);
        var localCachePath = GetSkinCachePath(account);
        await File.WriteAllBytesAsync(localCachePath, pngBytes, ct);
        account.LocalSkinPath = localCachePath;
        account.SkinModel = normalizedModel;

        var wardrobeName = Path.GetFileNameWithoutExtension(localPngPath);
        if (string.IsNullOrWhiteSpace(wardrobeName)) wardrobeName = account.Username;
        var wardrobeDest = Path.Combine(_wardrobeDir, $"{SanitizeName(wardrobeName)}_{normalizedModel}.png");
        if (!string.Equals(Path.GetFullPath(localPngPath), Path.GetFullPath(wardrobeDest), StringComparison.OrdinalIgnoreCase))
        {
            try { await File.WriteAllBytesAsync(wardrobeDest, pngBytes, ct); } catch { /* ignore */ }
        }

        // Route A: Microsoft account -> official Minecraft Services API
        if (account.Type == AccountType.Microsoft)
        {
            var msUpload = await UploadToMicrosoftAsync(account, pngBytes, normalizedModel, ct);
            if (msUpload.Success)
            {
                account.SkinUrl = msUpload.SkinUrl;
                await _settings.SaveAsync(ct);
                return msUpload;
            }
            return msUpload;
        }

        // Route B: Built-in Embedded Skin Engine (zero configuration required!)
        var embeddedBase = _embeddedServer.BaseUrl;
        account.SkinUrl = !string.IsNullOrWhiteSpace(embeddedBase)
            ? $"{embeddedBase}/textures/{account.Uuid}.png"
            : null;

        await _settings.SaveAsync(ct);
        return new SkinUploadResult
        {
            Success = true,
            SkinUrl = account.SkinUrl,
            Model = normalizedModel,
            LocalCachePath = localCachePath,
            Message = "Скин мгновенно активирован во встроенном движке скинов DL Launcher!"
        };
    }

    public async Task ResetToDefaultSkinAsync(AccountProfile account, string model, CancellationToken ct = default)
    {
        account.SkinUrl = null;
        account.LocalSkinPath = null;
        account.SkinModel = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";

        var cachePath = GetSkinCachePath(account);
        if (File.Exists(cachePath))
        {
            try { File.Delete(cachePath); } catch { /* ignore */ }
        }

        await _settings.SaveAsync(ct);
    }

    /// <summary>
    /// Universal skin grabber: checks Official Mojang API (licenses), Ely.by Skins System, and DL Skin Server
    /// so any player can borrow/sync skins across licensed and pirated accounts seamlessly.
    /// </summary>
    public async Task<(bool Success, WardrobeSkinItem? Item, string Message)> FetchSkinByNicknameAsync(string nickname, CancellationToken ct = default)
    {
        var nick = nickname?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(nick))
            return (false, null, "Введите ник игрока.");

        string? skinUrl = null;
        string model = "classic";
        string source = "Mojang";

        // 1. Official Mojang License API
        try
        {
            using var uuidResp = await _http.GetAsync($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(nick)}", ct);
            if (uuidResp.IsSuccessStatusCode)
            {
                using var uuidDoc = JsonDocument.Parse(await uuidResp.Content.ReadAsStringAsync(ct));
                var uuid = uuidDoc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(uuid))
                {
                    using var profResp = await _http.GetAsync($"https://sessionserver.mojang.com/session/minecraft/profile/{uuid}", ct);
                    if (profResp.IsSuccessStatusCode)
                    {
                        using var profDoc = JsonDocument.Parse(await profResp.Content.ReadAsStringAsync(ct));
                        if (profDoc.RootElement.TryGetProperty("properties", out var props))
                        {
                            foreach (var p in props.EnumerateArray())
                            {
                                if (p.TryGetProperty("name", out var pn) && pn.GetString() == "textures" &&
                                    p.TryGetProperty("value", out var pv) && pv.GetString() is { } b64)
                                {
                                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                                    using var texDoc = JsonDocument.Parse(decoded);
                                    if (texDoc.RootElement.TryGetProperty("textures", out var tx) &&
                                        tx.TryGetProperty("SKIN", out var sk))
                                    {
                                        skinUrl = sk.TryGetProperty("url", out var u) ? u.GetString() : null;
                                        if (sk.TryGetProperty("metadata", out var md) &&
                                            md.TryGetProperty("model", out var m) &&
                                            string.Equals(m.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
                                            model = "slim";
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch { /* try Ely.by next */ }

        // 2. Ely.by Skins API
        if (string.IsNullOrWhiteSpace(skinUrl))
        {
            try
            {
                using var elyResp = await _http.GetAsync($"https://skinsystem.ely.by/textures/{Uri.EscapeDataString(nick)}", ct);
                if (elyResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await elyResp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("SKIN", out var sk))
                    {
                        skinUrl = sk.TryGetProperty("url", out var u) ? u.GetString() : null;
                        if (sk.TryGetProperty("metadata", out var md) &&
                            md.TryGetProperty("model", out var m) &&
                            string.Equals(m.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
                            model = "slim";
                        source = "Ely.by";
                    }
                }
            }
            catch { /* try DL Skin Server next */ }
        }

        // 3. DL Skin Server
        if (string.IsNullOrWhiteSpace(skinUrl))
        {
            var baseUrl = (_settings.Config.Launcher.SkinServerUrl ?? string.Empty).Trim().TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                try
                {
                    using var resp = await _http.GetAsync($"{baseUrl}/api/skins/{Uri.EscapeDataString(nick)}", ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        var meta = ParseSkinMetadata(await resp.Content.ReadAsStringAsync(ct));
                        if (!string.IsNullOrWhiteSpace(meta?.SkinUrl))
                        {
                            skinUrl = meta.SkinUrl;
                            model = meta.Model;
                            source = "DL Skin Server";
                        }
                    }
                }
                catch { /* ignore */ }
            }
        }

        if (string.IsNullOrWhiteSpace(skinUrl))
            return (false, null, $"Скин для ника «{nick}» не найден ни в Mojang (лицензия), ни в Ely.by.");

        try
        {
            var pngBytes = await _http.GetByteArrayAsync(skinUrl, ct);
            if (!ValidateSkinPng(pngBytes).IsValid)
                return (false, null, "Загруженный скин имеет нестандартный формат.");

            Directory.CreateDirectory(_wardrobeDir);
            var filePath = Path.Combine(_wardrobeDir, $"{SanitizeName(nick)}_{model}.png");
            await File.WriteAllBytesAsync(filePath, pngBytes, ct);

            var item = new WardrobeSkinItem
            {
                Name = nick,
                FilePath = filePath,
                PngBytes = pngBytes,
                Model = model
            };
            return (true, item, $"Скин «{nick}» загружен из {source} ({model})!");
        }
        catch (Exception ex)
        {
            return (false, null, $"Ошибка скачивания текстуры скина: {ex.Message}");
        }
    }

    public Task<IReadOnlyList<WardrobeSkinItem>> GetWardrobeSkinsAsync(AccountProfile activeAccount, CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<WardrobeSkinItem>>(() =>
        {
            Directory.CreateDirectory(_wardrobeDir);
            var list = new List<WardrobeSkinItem>();

            foreach (var file in Directory.EnumerateFiles(_wardrobeDir, "*.png").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    if (!ValidateSkinPng(bytes).IsValid) continue;

                    var rawName = Path.GetFileNameWithoutExtension(file);
                    var model = rawName.EndsWith("_slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
                    var cleanName = rawName.EndsWith("_slim", StringComparison.OrdinalIgnoreCase)
                        ? rawName[..^5]
                        : rawName.EndsWith("_classic", StringComparison.OrdinalIgnoreCase)
                            ? rawName[..^8]
                            : rawName;

                    list.Add(new WardrobeSkinItem
                    {
                        Name = cleanName,
                        FilePath = file,
                        PngBytes = bytes,
                        Model = model,
                        IsActive = string.Equals(activeAccount.LocalSkinPath, file, StringComparison.OrdinalIgnoreCase)
                    });
                }
                catch { /* ignore unreadable */ }
            }

            return list;
        }, ct);
    }

    public Task DeleteWardrobeSkinAsync(string filePath, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            try { if (File.Exists(filePath)) File.Delete(filePath); } catch { /* ignore */ }
        }, ct);
    }

    private static string SanitizeName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "skin" : cleaned;
    }

    public async Task<SkinLaunchInjection> PrepareLaunchSkinInjectionAsync(
        LaunchProfile profile,
        AccountProfile account,
        string gameDir,
        string profileDir,
        CancellationToken ct = default)
    {
        var injection = new SkinLaunchInjection();
        if (!_settings.Config.Launcher.EnableSkinInjection)
        {
            injection.Summary = "Инъекция скинов отключена в настройках.";
            return injection;
        }

        var parts = new List<string>();
        var skinServerBase = !string.IsNullOrWhiteSpace(_embeddedServer.BaseUrl)
            ? _embeddedServer.BaseUrl
            : (_settings.Config.Launcher.SkinServerUrl ?? string.Empty).Trim().TrimEnd('/');

        // 1. Always write CustomSkinLoader.json + LocalSkin PNG copy (works on Fabric/Forge/NeoForge/Quilt + offline)
        try
        {
            await WriteCustomSkinLoaderConfigAsync(profileDir, account, skinServerBase, ct);
            parts.Add("CustomSkinLoader.json");
        }
        catch { /* non-fatal */ }

        // 2. Determine authlib-injector Yggdrasil API URL (built-in EmbeddedSkinServerService works automatically!)
        string? yggdrasilUrl = account.Type switch
        {
            AccountType.ElyBy => ElyByAuthProvider.AuthlibInjectorApiUrl,
            AccountType.CustomAuthlib when !string.IsNullOrWhiteSpace(account.AuthServerUrl) => account.AuthServerUrl,
            AccountType.Offline when !string.IsNullOrWhiteSpace(_embeddedServer.BaseUrl) => $"{_embeddedServer.BaseUrl}/yggdrasil",
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(yggdrasilUrl))
        {
            var agentPath = await EnsureAuthlibInjectorJarAsync(ct);
            if (!string.IsNullOrWhiteSpace(agentPath) && File.Exists(agentPath))
            {
                injection.JvmArguments.Add($"-javaagent:{agentPath}={yggdrasilUrl}");
                injection.JvmArguments.Add("-Dauthlibinjector.side=client");

                // Prefetch metadata Base64 so Minecraft doesn't stall on launch
                var prefetched = await TryPrefetchYggdrasilMetadataBase64Async(yggdrasilUrl, ct);
                if (!string.IsNullOrWhiteSpace(prefetched))
                    injection.JvmArguments.Add($"-Dauthlibinjector.yggdrasil.prefetched={prefetched}");

                parts.Add($"authlib-injector ({yggdrasilUrl})");
            }
        }

        // 3. Legacy Vanilla (<= 1.7.10) --skinURL parameter support
        if (IsLegacyMinecraftVersion(profile.MinecraftVersion) && !string.IsNullOrWhiteSpace(account.SkinUrl))
        {
            injection.GameArguments.Add("--skinURL");
            injection.GameArguments.Add(account.SkinUrl);
            parts.Add("--skinURL (legacy)");
        }

        injection.Summary = parts.Count > 0
            ? "Активна система скинов: " + string.Join(" + ", parts)
            : "Стандартная система скинов Mojang.";

        return injection;
    }

    private async Task<SkinUploadResult> UploadToMicrosoftAsync(
        AccountProfile account, byte[] pngBytes, string model, CancellationToken ct)
    {
        var session = await _authService.EnsureValidSessionAsync(account, ct);
        if (!session.Success || session.Tokens is null)
            return new SkinUploadResult { Success = false, Message = session.ErrorMessage ?? "Не удалось получить токен Microsoft." };

        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(model), "variant");
            var fileContent = new ByteArrayContent(pngBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(fileContent, "file", "skin.png");

            using var req = new HttpRequestMessage(HttpMethod.Post, McSkinsUploadUrl) { Content = form };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Tokens.AccessToken);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return new SkinUploadResult { Success = false, Message = $"Mojang API отклонил загрузку скина (HTTP {(int)resp.StatusCode})." };

            var refreshed = await _authService.RefreshProfileAsync(account, ct);
            return new SkinUploadResult
            {
                Success = true,
                SkinUrl = refreshed?.SkinUrl,
                Model = model,
                LocalCachePath = account.LocalSkinPath,
                Message = "Скин успешно загружен в ваш лицензионный профиль Microsoft / Mojang!"
            };
        }
        catch (Exception ex)
        {
            return new SkinUploadResult { Success = false, Message = $"Ошибка загрузки в Mojang API: {ex.Message}" };
        }
    }

    private async Task<SkinMetadataDto?> QuerySkinServerMetadataAsync(AccountProfile account, CancellationToken ct)
    {
        var baseUrl = (_settings.Config.Launcher.SkinServerUrl ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;

        string[] urls =
        [
            $"{baseUrl}/api/skins/{Uri.EscapeDataString(account.Uuid)}",
            $"{baseUrl}/api/skins/{Uri.EscapeDataString(account.Username)}"
        ];

        foreach (var url in urls)
        {
            try
            {
                using var resp = await _http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) continue;
                var json = await resp.Content.ReadAsStringAsync(ct);
                var parsed = ParseSkinMetadata(json);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.SkinUrl))
                    return parsed;
            }
            catch
            {
                return null; // Server unreachable; avoid double timeout
            }
        }

        return null;
    }

    private static SkinMetadataDto? ParseSkinMetadata(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var skinUrl = root.TryGetProperty("skinUrl", out var su) ? su.GetString() : null;
            var model = root.TryGetProperty("model", out var m) ? m.GetString() ?? "classic" : "classic";
            return new SkinMetadataDto { SkinUrl = skinUrl, Model = model };
        }
        catch
        {
            return null;
        }
    }

    private async Task WriteCustomSkinLoaderConfigAsync(
        string profileDir, AccountProfile account, string skinServerBase, CancellationToken ct)
    {
        var cslDir = Path.Combine(profileDir, "CustomSkinLoader");
        var localSkinsDir = Path.Combine(cslDir, "LocalSkin", "skins");
        Directory.CreateDirectory(localSkinsDir);

        // Copy cached skin into LocalSkin so singleplayer always renders the player's skin even offline
        var cachedPath = account.LocalSkinPath ?? GetSkinCachePath(account);
        if (File.Exists(cachedPath))
        {
            File.Copy(cachedPath, Path.Combine(localSkinsDir, $"{SanitizeName(account.Username)}.png"), overwrite: true);
        }

        var loadList = new List<object>();

        if (!string.IsNullOrWhiteSpace(skinServerBase))
        {
            loadList.Add(new
            {
                name = "DL Launcher Skin Server",
                type = "CustomSkinAPI",
                root = $"{skinServerBase}/csl/"
            });
        }

        if (account.Type == AccountType.ElyBy)
        {
            loadList.Add(new
            {
                name = "Ely.by",
                type = "ElyByAPI"
            });
        }

        loadList.Add(new
        {
            name = "Mojang",
            type = "MojangAPI",
            apiRoot = "https://api.mojang.com/",
            sessionRoot = "https://sessionserver.mojang.com/"
        });

        if (account.Type != AccountType.ElyBy)
        {
            loadList.Add(new
            {
                name = "Ely.by",
                type = "ElyByAPI"
            });
        }

        loadList.Add(new
        {
            name = "LocalSkin",
            type = "Legacy",
            checkPNG = false,
            skin = "LocalSkin/skins/{USERNAME}.png",
            model = account.SkinModel == "slim" ? "slim" : "auto",
            cape = "LocalSkin/capes/{USERNAME}.png"
        });

        var cslConfig = new
        {
            enable = true,
            enableDynamicSkull = true,
            enableTransparentSkin = true,
            forceLoadAllTextures = false,
            enableCape = true,
            threadPoolSize = 4,
            cacheExpiry = 30,
            loadlist = loadList
        };

        var configPath = Path.Combine(cslDir, "CustomSkinLoader.json");
        var json = JsonSerializer.Serialize(cslConfig, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(configPath, json, Encoding.UTF8, ct);
    }

    private async Task<string?> EnsureAuthlibInjectorJarAsync(CancellationToken ct)
    {
        var agentPath = Path.Combine(_agentsCacheDir, "authlib-injector.jar");
        if (File.Exists(agentPath) && new FileInfo(agentPath).Length > 50_000)
            return agentPath;

        string? metaJson = null;
        foreach (var metaUrl in new[] { AuthlibInjectorLatestMetaUrl, AuthlibInjectorMirrorMetaUrl })
        {
            try
            {
                using var metaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                metaCts.CancelAfter(TimeSpan.FromSeconds(5));
                metaJson = await _downloads.GetStringCachedAsync(metaUrl, "authlib-injector-latest", TimeSpan.FromDays(3), metaCts.Token);
                if (!string.IsNullOrWhiteSpace(metaJson)) break;
            }
            catch { /* try mirror */ }
        }

        if (string.IsNullOrWhiteSpace(metaJson)) return null;

        try
        {
            using var doc = JsonDocument.Parse(metaJson);
            var dlUrl = doc.RootElement.GetProperty("download_url").GetString();
            string? sha256 = null;
            if (doc.RootElement.TryGetProperty("checksums", out var cEl) &&
                cEl.TryGetProperty("sha256", out var sEl))
            {
                sha256 = sEl.GetString();
            }

            if (string.IsNullOrWhiteSpace(dlUrl) ||
                !UrlSecurityGuard.ValidateHttpsUrl(dlUrl, allowLoopbackHttp: false) ||
                string.IsNullOrWhiteSpace(sha256) ||
                sha256.Trim().Length != 64)
            {
                SecurityAuditService.Current?.Record("AUTHLIB_AGENT_INVALID_META", WarningSeverity.Warning,
                    "Blocked authlib-injector download missing valid HTTPS URL or SHA-256 checksum.");
                return null;
            }

            using var dlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dlCts.CancelAfter(TimeSpan.FromSeconds(15));
            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = dlUrl,
                DestinationPath = agentPath,
                ExpectedSha256 = sha256.Trim(),
                DisplayName = "authlib-injector.jar"
            }, ct: dlCts.Token);

            if (!File.Exists(agentPath))
                return null;

            using var verifyZip = ZipFile.OpenRead(agentPath);
            if (verifyZip.Entries.Count == 0)
            {
                try { File.Delete(agentPath); } catch { }
                return null;
            }

            return agentPath;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> IsYggdrasilEndpointAliveAsync(string url, CancellationToken ct)
    {
        if (!UrlSecurityGuard.ValidateHttpsUrl(url, allowLoopbackHttp: true)) return false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            using var resp = await _http.GetAsync(url, cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> TryPrefetchYggdrasilMetadataBase64Async(string apiUrl, CancellationToken ct)
    {
        if (!UrlSecurityGuard.ValidateHttpsUrl(apiUrl, allowLoopbackHttp: true)) return null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            var json = await _http.GetStringAsync(apiUrl, cts.Token);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLegacyMinecraftVersion(string mcVersion)
    {
        var parts = mcVersion.Split('.');
        if (parts.Length >= 2 && parts[0] == "1" && int.TryParse(parts[1], out var minor))
            return minor <= 7;
        return false;
    }

    private string GetSkinCachePath(AccountProfile account)
    {
        var rawId = string.IsNullOrWhiteSpace(account.Uuid) ? account.Username : account.Uuid;
        return Path.Combine(_skinsCacheDir, $"{SanitizeName(rawId)}.png");
    }

    /// <summary>
    /// Procedurally generates an authentic 64x64 Steve (classic) or Alex (slim) Minecraft skin PNG
    /// with zero external image library dependencies, used as a guaranteed fallback.
    /// </summary>
    public byte[] GenerateDefaultSkinPng(bool slimAlex)
    {
        const int w = 64, h = 64;
        var rgba = new byte[w * h * 4];

        void FillRect(int x, int y, int rw, int rh, byte r, byte g, byte b, byte a = 255)
        {
            for (var py = y; py < y + rh && py < h; py++)
            {
                for (var px = x; px < x + rw && px < w; px++)
                {
                    var idx = (py * w + px) * 4;
                    rgba[idx] = r;
                    rgba[idx + 1] = g;
                    rgba[idx + 2] = b;
                    rgba[idx + 3] = a;
                }
            }
        }

        // Color palette for Steve (classic) vs Alex (slim)
        var (skinR, skinG, skinB) = slimAlex ? ((byte)241, (byte)199, (byte)168) : ((byte)214, (byte)162, (byte)128);
        var (hairR, hairG, hairB) = slimAlex ? ((byte)214, (byte)112, (byte)42) : ((byte)66, (byte)43, (byte)28);
        var (eyeR, eyeG, eyeB) = slimAlex ? ((byte)72, (byte)135, (byte)64) : ((byte)73, (byte)65, (byte)168);
        var (shirtR, shirtG, shirtB) = slimAlex ? ((byte)118, (byte)168, (byte)76) : ((byte)36, (byte)166, (byte)176);
        var (pantsR, pantsG, pantsB) = slimAlex ? ((byte)92, (byte)72, (byte)56) : ((byte)62, (byte)62, (byte)146);
        var (shoeR, shoeG, shoeB) = ((byte)74, (byte)74, (byte)84);

        // Head base: top (8,0,8,8), bottom neck (16,0,8,8), sides/front/back (0,8,32,8)
        FillRect(8, 0, 8, 8, hairR, hairG, hairB);       // Top hair
        FillRect(16, 0, 8, 8, skinR, skinG, skinB);      // Bottom head / chin cap (100% opaque!)
        FillRect(0, 8, 32, 8, skinR, skinG, skinB);      // All sides face base
        FillRect(0, 8, 8, 3, hairR, hairG, hairB);       // Right side hair
        FillRect(16, 8, 8, 3, hairR, hairG, hairB);      // Left side hair
        FillRect(24, 8, 8, 6, hairR, hairG, hairB);      // Back hair
        FillRect(8, 8, 8, 2, hairR, hairG, hairB);       // Forehead hair

        // Eyes & face details on front (8,8)
        FillRect(9, 12, 1, 1, 255, 255, 255);
        FillRect(10, 12, 1, 1, eyeR, eyeG, eyeB);
        FillRect(13, 12, 1, 1, eyeR, eyeG, eyeB);
        FillRect(14, 12, 1, 1, 255, 255, 255);
        // Nose & smile / beard
        FillRect(11, 13, 2, 1, (byte)(skinR - 26), (byte)(skinG - 26), (byte)(skinB - 24));
        FillRect(10, 14, 4, 2, slimAlex ? (byte)(skinR - 18) : hairR, slimAlex ? (byte)(skinG - 32) : hairG, slimAlex ? (byte)(skinB - 26) : hairB);

        // Torso: top cap (20,16,8,4), bottom cap (28,16,8,4), sides/front/back (16,20,24,12)
        FillRect(20, 16, 8, 4, shirtR, shirtG, shirtB);  // Top shoulder/neck cap
        FillRect(28, 16, 8, 4, pantsR, pantsG, pantsB);  // Bottom waist cap
        FillRect(16, 20, 24, 12, shirtR, shirtG, shirtB);
        FillRect(22, 16, 4, 4, skinR, skinG, skinB);     // Neck skin detail on top cap
        FillRect(20, 20, 8, 1, (byte)(shirtR * 0.85), (byte)(shirtG * 0.85), (byte)(shirtB * 0.85)); // Collar
        FillRect(20, 31, 8, 1, pantsR, pantsG, pantsB);  // Belt

        // Right Arm (40,16) & Left Arm (32,48) — including top shoulder caps & bottom hand caps!
        var armW = slimAlex ? 3 : 4;
        FillRect(44, 16, armW, 4, shirtR, shirtG, shirtB);          // Right arm top shoulder cap
        FillRect(44 + armW, 16, armW, 4, skinR, skinG, skinB);      // Right arm bottom hand cap
        FillRect(40, 20, 16, 12, skinR, skinG, skinB);
        FillRect(40, 20, 16, 5, shirtR, shirtG, shirtB);            // Right sleeve

        FillRect(36, 48, armW, 4, shirtR, shirtG, shirtB);          // Left arm top shoulder cap
        FillRect(36 + armW, 48, armW, 4, skinR, skinG, skinB);      // Left arm bottom hand cap
        FillRect(32, 52, 16, 12, skinR, skinG, skinB);
        FillRect(32, 52, 16, 5, shirtR, shirtG, shirtB);            // Left sleeve

        // Right Leg (0,16) & Left Leg (16,48) — including top hip caps & bottom shoe soles!
        FillRect(4, 16, 4, 4, pantsR, pantsG, pantsB);              // Right leg top hip cap
        FillRect(8, 16, 4, 4, shoeR, shoeG, shoeB);                 // Right leg bottom shoe sole
        FillRect(0, 20, 16, 12, pantsR, pantsG, pantsB);
        FillRect(0, 30, 16, 2, shoeR, shoeG, shoeB);

        FillRect(20, 48, 4, 4, pantsR, pantsG, pantsB);             // Left leg top hip cap
        FillRect(24, 48, 4, 4, shoeR, shoeG, shoeB);                // Left leg bottom shoe sole
        FillRect(16, 52, 16, 12, pantsR, pantsG, pantsB);
        FillRect(16, 62, 16, 2, shoeR, shoeG, shoeB);

        return EncodeRgbaToPng(rgba, w, h);
    }

    private static byte[] EncodeRgbaToPng(byte[] rgba, int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write(PngSignature);

        // IHDR
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WritePngChunk(ms, "IHDR", ihdr);

        // IDAT (filter byte 0 per scanline, ZLib compressed)
        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            var stride = width * 4;
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // Filter: None
                zlib.Write(rgba, y * stride, stride);
            }
        }
        WritePngChunk(ms, "IDAT", idatMs.ToArray());

        // IEND
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        if (data.Length > 0) stream.Write(data);

        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc32(byte[] typeBytes, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in typeBytes) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        return crc ^ 0xFFFFFFFF;

        static uint UpdateCrc(uint c, byte b)
        {
            c ^= b;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            return c;
        }
    }

    public void Dispose() => _http.Dispose();
}
