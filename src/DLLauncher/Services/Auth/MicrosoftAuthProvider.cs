using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services.Auth;

/// <summary>
/// Official Microsoft OAuth2 + Xbox Live (XBL) + XSTS + Minecraft Services authentication strategy.
/// Supports both:
/// 1. Official Minecraft Launcher OAuth flow (client_id=00000000402b5328, redirect_uri=nativeclient).
/// 2. OAuth2 Device Code flow (when using a custom Azure App Client ID for headless/browser code login).
/// </summary>
public sealed class MicrosoftAuthProvider : IAuthProvider, IDisposable
{
    private const string DefaultPublicClientId = "00000000402b5328";
    public static string OfficialClientId => EnvConfig.Get("DL_MS_CLIENT_ID", DefaultPublicClientId);
    public const string NativeRedirectUri = "https://login.microsoftonline.com/common/oauth2/nativeclient";

    private const string LiveAuthorizeEndpoint = "https://login.live.com/oauth20_authorize.srf";
    private const string LiveTokenEndpoint = "https://login.live.com/oauth20_token.srf";
    private const string LiveScope = "service::user.auth.xboxlive.com::MBI_SSL";

    private const string AzureDeviceCodeEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";
    private const string AzureTokenEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string AzureScope = "XboxLive.signin offline_access";

    private const string XblAuthEndpoint = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsAuthEndpoint = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string McLoginWithXboxEndpoint = "https://api.minecraftservices.com/authentication/login_with_xbox";
    private const string McProfileEndpoint = "https://api.minecraftservices.com/minecraft/profile";

    private readonly HttpClient _http;
    private readonly Action<string>? _log;

    public AccountType AccountType => AccountType.Microsoft;
    public string DisplayName => "Microsoft (Лицензия)";
    public string Description => "Официальный вход Microsoft → Xbox Live (XBL) → XSTS → Minecraft Services с сохранением refresh-токена.";

    public MicrosoftAuthProvider(Action<string>? log = null)
    {
        _log = log is null ? null : msg => log(SensitiveDataRedactor.Redact(msg));
        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(30));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DLLauncher/1.0.0 (by dimaladno)");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>
    /// Builds the official Microsoft browser authorization URL for Minecraft Launcher nativeclient flow.
    /// </summary>
    public static string BuildNativeAuthorizeUrl()
    {
        return $"{LiveAuthorizeEndpoint}" +
               $"?client_id={Uri.EscapeDataString(OfficialClientId)}" +
               $"&response_type=code" +
               $"&scope={Uri.EscapeDataString(LiveScope)}" +
               $"&redirect_uri={Uri.EscapeDataString(NativeRedirectUri)}" +
               $"&prompt=select_account";
    }

    public async Task<AuthResult> AuthenticateAsync(AuthCredentials credentials, CancellationToken ct = default)
    {
        try
        {
            string msAccessToken;
            string? msRefreshToken;
            bool isAzureV2;
            string? azureClientId = null;

            if (credentials.UseDeviceCodeFlow)
            {
                azureClientId = string.IsNullOrWhiteSpace(credentials.OAuthClientId)
                    ? OfficialClientId
                    : credentials.OAuthClientId.Trim();

                var dcTokens = await ExecuteDeviceCodeFlowAsync(azureClientId, credentials.OnDeviceCodeReady, ct);
                if (!dcTokens.Success)
                    return AuthResult.Fail(dcTokens.Error ?? "Ошибка авторизации по коду устройства Microsoft.");

                msAccessToken = dcTokens.AccessToken!;
                msRefreshToken = dcTokens.RefreshToken;
                isAzureV2 = true;
            }
            else
            {
                var code = ExtractCodeFromInput(credentials.AuthorizationCode);
                if (string.IsNullOrWhiteSpace(code))
                    return AuthResult.Fail("Вставьте код авторизации или полную ссылку перенаправления после входа в Microsoft.");

                var liveTokens = await ExchangeLiveAuthCodeAsync(code, ct);
                if (!liveTokens.Success)
                    return AuthResult.Fail(liveTokens.Error ?? "Не удалось обменять код Microsoft на токен.");

                msAccessToken = liveTokens.AccessToken!;
                msRefreshToken = liveTokens.RefreshToken;
                isAzureV2 = false;
            }

            return await CompleteXboxAndMinecraftChainAsync(msAccessToken, msRefreshToken, isAzureV2, azureClientId, existingAccountId: null, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return AuthResult.Fail("Превышено время ожидания ответа серверов Microsoft.");
        }
        catch (OperationCanceledException)
        {
            return AuthResult.Fail("Авторизация Microsoft отменена.");
        }
        catch (HttpRequestException ex)
        {
            _log?.Invoke($"[MicrosoftAuth] Network error: {ex}");
            return AuthResult.Fail("Серверы Microsoft / Xbox Live недоступны. Проверьте интернет-соединение.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[MicrosoftAuth] Unexpected error: {ex}");
            return AuthResult.Fail($"Ошибка авторизации Microsoft: {ex.Message}");
        }
    }

    public async Task<AuthResult> RefreshAsync(AccountProfile account, AuthTokens currentTokens, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(currentTokens.RefreshToken))
            return AuthResult.Fail("Отсутствует refresh-токен Microsoft. Выполните повторный вход.");

        try
        {
            var isAzure = currentTokens.AuthServerUrl?.StartsWith("azure-v2", StringComparison.OrdinalIgnoreCase) == true;
            var azureClientId = isAzure && currentTokens.AuthServerUrl!.Length > "azure-v2:".Length
                ? currentTokens.AuthServerUrl["azure-v2:".Length..]
                : OfficialClientId;

            var refreshed = isAzure
                ? await RefreshAzureTokenAsync(azureClientId, currentTokens.RefreshToken, ct)
                : await RefreshLiveTokenAsync(currentTokens.RefreshToken, ct);

            if (!refreshed.Success)
                return AuthResult.Fail(refreshed.Error ?? "Не удалось обновить сессию Microsoft. Войдите заново.");

            return await CompleteXboxAndMinecraftChainAsync(
                refreshed.AccessToken!,
                refreshed.RefreshToken ?? currentTokens.RefreshToken,
                isAzure,
                isAzure ? azureClientId : null,
                account.Id,
                ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return AuthResult.Fail("Превышено время ожидания ответа серверов Microsoft.");
        }
        catch (HttpRequestException ex)
        {
            _log?.Invoke($"[MicrosoftAuth] Refresh network error: {ex}");
            return AuthResult.Fail("Нет связи с серверами Microsoft для обновления токена.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[MicrosoftAuth] Refresh error: {ex}");
            return AuthResult.Fail($"Ошибка обновления токена Microsoft: {ex.Message}");
        }
    }

    public async Task<MinecraftProfileInfo?> GetProfileAsync(AccountProfile account, AuthTokens tokens, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tokens.AccessToken)) return null;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, McProfileEndpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseMinecraftProfile(json);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[MicrosoftAuth] GetProfile error: {ex.Message}");
            return null;
        }
    }

    private async Task<AuthResult> CompleteXboxAndMinecraftChainAsync(
        string msAccessToken,
        string? msRefreshToken,
        bool isAzureV2,
        string? azureClientId,
        string? existingAccountId,
        CancellationToken ct)
    {
        // Step 1: Xbox Live (XBL)
        var rpsTicket = isAzureV2 ? $"d={msAccessToken}" : msAccessToken;
        var xblPayload = new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = rpsTicket
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        };

        var xblResp = await PostJsonAsync(XblAuthEndpoint, xblPayload, ct);
        if (!xblResp.IsSuccess)
            return AuthResult.Fail($"Ошибка Xbox Live (XBL): {xblResp.Error}");

        using var xblDoc = JsonDocument.Parse(xblResp.Body);
        var xblToken = xblDoc.RootElement.GetProperty("Token").GetString();
        var userHash = xblDoc.RootElement
            .GetProperty("DisplayClaims")
            .GetProperty("xui")[0]
            .GetProperty("uhs")
            .GetString();

        if (string.IsNullOrWhiteSpace(xblToken) || string.IsNullOrWhiteSpace(userHash))
            return AuthResult.Fail("Xbox Live вернул неполный токен авторизации.");

        // Step 2: XSTS Authorization
        var xstsPayload = new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { xblToken }
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        };

        var xstsResp = await PostJsonAsync(XstsAuthEndpoint, xstsPayload, ct);
        if (!xstsResp.IsSuccess)
        {
            var xstsFriendly = TranslateXstsError(xstsResp.Body);
            return AuthResult.Fail(xstsFriendly ?? $"Ошибка XSTS авторизации: {xstsResp.Error}");
        }

        using var xstsDoc = JsonDocument.Parse(xstsResp.Body);
        var xstsToken = xstsDoc.RootElement.GetProperty("Token").GetString();
        var xstsUhs = xstsDoc.RootElement
            .GetProperty("DisplayClaims")
            .GetProperty("xui")[0]
            .GetProperty("uhs")
            .GetString() ?? userHash;

        if (string.IsNullOrWhiteSpace(xstsToken))
            return AuthResult.Fail("Не получен XSTS-токен от Xbox Live.");

        // Step 3: Minecraft Services login_with_xbox (exact official header format: XBL3.0 x={uhs};{xsts})
        var mcAuthPayload = new
        {
            identityToken = $"XBL3.0 x={xstsUhs};{xstsToken}"
        };

        var mcResp = await PostJsonAsync(McLoginWithXboxEndpoint, mcAuthPayload, ct);
        if (!mcResp.IsSuccess)
            return AuthResult.Fail($"Не удалось войти в Minecraft Services: {mcResp.Error}");

        using var mcDoc = JsonDocument.Parse(mcResp.Body);
        var mcAccessToken = mcDoc.RootElement.GetProperty("access_token").GetString();
        var expiresIn = mcDoc.RootElement.TryGetProperty("expires_in", out var expEl) ? expEl.GetInt32() : 86400;

        if (string.IsNullOrWhiteSpace(mcAccessToken))
            return AuthResult.Fail("Minecraft Services не выдал access_token.");

        // Step 4: Fetch Minecraft Profile (Username, UUID, Active Skin)
        using var profileReq = new HttpRequestMessage(HttpMethod.Get, McProfileEndpoint);
        profileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcAccessToken);

        using var profileResp = await _http.SendAsync(profileReq, ct);
        if (profileResp.StatusCode == HttpStatusCode.NotFound)
            return AuthResult.Fail("На этом Microsoft-аккаунте не найдена лицензия Minecraft: Java Edition.");

        if (!profileResp.IsSuccessStatusCode)
            return AuthResult.Fail($"Не удалось получить профиль Minecraft (HTTP {(int)profileResp.StatusCode}).");

        var profileJson = await profileResp.Content.ReadAsStringAsync(ct);
        var profile = ParseMinecraftProfile(profileJson);
        if (profile is null)
            return AuthResult.Fail("Некорректный ответ профиля Minecraft Services.");

        var expiresAt = DateTime.UtcNow.AddSeconds(Math.Max(300, expiresIn));
        var account = new AccountProfile
        {
            Id = existingAccountId ?? $"msa-{profile.Uuid}",
            Username = profile.Username,
            Type = AccountType.Microsoft,
            Uuid = profile.Uuid,
            SkinUrl = profile.SkinUrl,
            SkinModel = profile.SkinModel,
            TokenExpiresAtUtc = expiresAt,
            LastUsedUtc = DateTime.UtcNow
        };

        var tokens = new AuthTokens
        {
            AccessToken = mcAccessToken,
            RefreshToken = msRefreshToken,
            ClientToken = Guid.NewGuid().ToString("N"),
            ExpiresAtUtc = expiresAt,
            AuthServerUrl = isAzureV2 ? $"azure-v2:{azureClientId ?? OfficialClientId}" : "live-native"
        };

        return AuthResult.Ok(account, tokens);
    }

    private async Task<(bool Success, string? AccessToken, string? RefreshToken, string? Error)> ExchangeLiveAuthCodeAsync(
        string code, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = OfficialClientId,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = NativeRedirectUri,
            ["scope"] = LiveScope
        };

        using var formContent = new FormUrlEncodedContent(form);
        using var resp = await _http.PostAsync(LiveTokenEndpoint, formContent, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            _log?.Invoke($"[MicrosoftAuth] Live token exchange failed ({(int)resp.StatusCode}): {body}");
            return (false, null, null, "Код авторизации Microsoft недействителен или истёк. Повторите вход в браузере.");
        }

        using var doc = JsonDocument.Parse(body);
        var access = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var refresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        return !string.IsNullOrWhiteSpace(access)
            ? (true, access, refresh, null)
            : (false, null, null, "Microsoft не вернул access_token.");
    }

    private async Task<(bool Success, string? AccessToken, string? RefreshToken, string? Error)> RefreshLiveTokenAsync(
        string refreshToken, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = OfficialClientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["redirect_uri"] = NativeRedirectUri,
            ["scope"] = LiveScope
        };

        using var formContent = new FormUrlEncodedContent(form);
        using var resp = await _http.PostAsync(LiveTokenEndpoint, formContent, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return (false, null, null, "Сессия Microsoft истекла. Войдите повторно.");

        using var doc = JsonDocument.Parse(body);
        var access = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var nextRefresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : refreshToken;
        return !string.IsNullOrWhiteSpace(access)
            ? (true, access, nextRefresh, null)
            : (false, null, null, "Не удалось обновить access_token Microsoft.");
    }

    private async Task<(bool Success, string? AccessToken, string? RefreshToken, string? Error)> ExecuteDeviceCodeFlowAsync(
        string clientId,
        Action<DeviceCodePrompt>? onPrompt,
        CancellationToken ct)
    {
        var initForm = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = AzureScope
        };

        using var initContent = new FormUrlEncodedContent(initForm);
        using var initResp = await _http.PostAsync(AzureDeviceCodeEndpoint, initContent, ct);
        var initBody = await initResp.Content.ReadAsStringAsync(ct);
        if (!initResp.IsSuccessStatusCode)
        {
            _log?.Invoke($"[MicrosoftAuth] Device code init failed: {initBody}");
            return (false, null, null, "Device Code Flow недоступен для данного Client ID. Используйте вход через браузер (официальный flow) или укажите свой Azure Client ID.");
        }

        using var initDoc = JsonDocument.Parse(initBody);
        var deviceCode = initDoc.RootElement.GetProperty("device_code").GetString()!;
        var userCode = initDoc.RootElement.GetProperty("user_code").GetString()!;
        var verificationUri = initDoc.RootElement.GetProperty("verification_uri").GetString() ?? "https://www.microsoft.com/link";
        var interval = initDoc.RootElement.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 5;
        var expiresIn = initDoc.RootElement.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 900;
        var message = initDoc.RootElement.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : "";

        onPrompt?.Invoke(new DeviceCodePrompt(userCode, verificationUri, message, expiresIn));

        var deadline = DateTime.UtcNow.AddSeconds(expiresIn);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(interval, 3, 10)), ct);

            var pollForm = new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = clientId,
                ["device_code"] = deviceCode
            };

            using var pollContent = new FormUrlEncodedContent(pollForm);
            using var pollResp = await _http.PostAsync(AzureTokenEndpoint, pollContent, ct);
            var pollBody = await pollResp.Content.ReadAsStringAsync(ct);

            if (pollResp.IsSuccessStatusCode)
            {
                using var tokenDoc = JsonDocument.Parse(pollBody);
                var access = tokenDoc.RootElement.GetProperty("access_token").GetString();
                var refresh = tokenDoc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
                return (true, access, refresh, null);
            }

            using var errDoc = JsonDocument.Parse(pollBody);
            var errCode = errDoc.RootElement.TryGetProperty("error", out var ec) ? ec.GetString() : null;
            if (errCode == "authorization_pending") continue;
            if (errCode == "slow_down") { interval += 2; continue; }
            if (errCode == "expired_token") return (false, null, null, "Срок действия кода истёк. Попробуйте снова.");
            if (errCode == "authorization_declined") return (false, null, null, "Вход был отклонён пользователем.");

            return (false, null, null, $"Ошибка Microsoft Device Flow ({errCode ?? "unknown"}).");
        }

        return (false, null, null, "Время ожидания входа Microsoft истекло.");
    }

    private async Task<(bool Success, string? AccessToken, string? RefreshToken, string? Error)> RefreshAzureTokenAsync(
        string clientId, string refreshToken, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["scope"] = AzureScope
        };

        using var refreshContent = new FormUrlEncodedContent(form);
        using var resp = await _http.PostAsync(AzureTokenEndpoint, refreshContent, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return (false, null, null, "Токен Microsoft устарел. Войдите снова.");

        using var doc = JsonDocument.Parse(body);
        var access = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var nextRefresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : refreshToken;
        return !string.IsNullOrWhiteSpace(access)
            ? (true, access, nextRefresh, null)
            : (false, null, null, "Пустой access_token при обновлении.");
    }

    private async Task<(bool IsSuccess, string Body, string? Error)> PostJsonAsync(string url, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(url, content, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (resp.IsSuccessStatusCode)
            return (true, body, null);

        _log?.Invoke($"[MicrosoftAuth] POST {url} failed ({(int)resp.StatusCode}): {body}");
        return (false, body, $"HTTP {(int)resp.StatusCode}");
    }

    private static string? ExtractCodeFromInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();

        // User pasted the full redirect URL: https://login.microsoftonline.com/common/oauth2/nativeclient?code=M.C512_...
        if (trimmed.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            var idx = trimmed.IndexOf("code=", StringComparison.OrdinalIgnoreCase) + 5;
            var end = trimmed.IndexOf('&', idx);
            var extracted = end >= 0 ? trimmed[idx..end] : trimmed[idx..];
            return Uri.UnescapeDataString(extracted);
        }

        return trimmed;
    }

    private static string? TranslateXstsError(string responseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("XErr", out var xerrEl)) return null;
            return xerrEl.GetInt64() switch
            {
                2148916233 => "У этого Microsoft-аккаунта нет профиля Xbox. Создайте Xbox-профиль на xbox.com и повторите вход.",
                2148916235 => "Xbox Live недоступен в вашем регионе.",
                2148916236 or 2148916237 => "Требуется подтверждение возраста для аккаунта Xbox.",
                2148916238 => "Аккаунт принадлежит несовершеннолетнему — добавьте его в семейную группу Microsoft.",
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private static MinecraftProfileInfo? ParseMinecraftProfile(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var name = root.TryGetProperty("name", out var nmEl) ? nmEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) return null;

            string? skinUrl = null;
            var skinModel = "classic";

            if (root.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
            {
                var activeSkin = skins.EnumerateArray()
                    .FirstOrDefault(s => s.TryGetProperty("state", out var st) &&
                                         string.Equals(st.GetString(), "ACTIVE", StringComparison.OrdinalIgnoreCase));

                if (activeSkin.ValueKind == JsonValueKind.Undefined && skins.GetArrayLength() > 0)
                    activeSkin = skins[0];

                if (activeSkin.ValueKind == JsonValueKind.Object)
                {
                    if (activeSkin.TryGetProperty("url", out var urlEl))
                        skinUrl = urlEl.GetString();
                    if (activeSkin.TryGetProperty("variant", out var varEl) &&
                        string.Equals(varEl.GetString(), "SLIM", StringComparison.OrdinalIgnoreCase))
                        skinModel = "slim";
                }
            }

            return new MinecraftProfileInfo
            {
                Uuid = id.Replace("-", string.Empty),
                Username = name,
                SkinUrl = skinUrl,
                SkinModel = skinModel
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
