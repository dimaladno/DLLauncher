using System;
using System.Collections.Generic;
using System.Diagnostics;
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
/// Ely.by authentication strategy supporting:
/// 1. Direct credentials via Ely.by Yggdrasil Authserver (https://authserver.ely.by/auth/authenticate) with 2FA TOTP support.
/// 2. Ely.by OAuth2 browser flow (https://account.ely.by/oauth2/v1) with local loopback callback listener.
/// Also resolves live skins via Ely.by Skins System (https://skinsystem.ely.by/textures/{username}).
/// </summary>
public sealed class ElyByAuthProvider : IAuthProvider, IDisposable
{
    public const string AuthBaseUrl = "https://authserver.ely.by";
    public const string AuthlibInjectorApiUrl = "https://authserver.ely.by/api/authlib-injector";
    public const string SkinsTexturesUrlTemplate = "https://skinsystem.ely.by/textures/{0}";

    private const string AuthenticateUrl = "https://authserver.ely.by/auth/authenticate";
    private const string RefreshUrl = "https://authserver.ely.by/auth/refresh";
    private const string OAuthAuthorizeUrl = "https://account.ely.by/oauth2/v1";
    private const string OAuthTokenUrl = "https://account.ely.by/api/oauth2/v1/token";
    private const string AccountInfoUrl = "https://account.ely.by/api/account/v1/info";

    private readonly HttpClient _http;
    private readonly Action<string>? _log;

    public AccountType AccountType => AccountType.ElyBy;
    public string DisplayName => "Ely.by";
    public string Description => "Авторизация через Ely.by (логин/пароль с 2FA или OAuth2) с автоматической загрузкой скинов Ely.by.";

    public ElyByAuthProvider(Action<string>? log = null)
    {
        _log = log is null ? null : msg => log(SensitiveDataRedactor.Redact(msg));
        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(25));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DLLauncher/1.0.0 (by dimaladno)");
    }

    public async Task<AuthResult> AuthenticateAsync(AuthCredentials credentials, CancellationToken ct = default)
    {
        if (credentials.UseDeviceCodeFlow)
            return await AuthenticateViaOAuth2BrowserAsync(credentials, ct);

        return await AuthenticateViaCredentialsAsync(credentials, ct);
    }

    private async Task<AuthResult> AuthenticateViaCredentialsAsync(AuthCredentials credentials, CancellationToken ct)
    {
        var login = credentials.Username?.Trim() ?? string.Empty;
        var password = credentials.Password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password))
            return AuthResult.Fail("Введите логин (или email) и пароль от аккаунта Ely.by.");

        // Ely.by documented 2FA format appends ":<totp>" to password
        var effectivePassword = !string.IsNullOrWhiteSpace(credentials.TwoFactorCode)
            ? $"{password}:{credentials.TwoFactorCode.Trim()}"
            : password;

        var clientToken = Guid.NewGuid().ToString("N");
        var payload = new
        {
            username = login,
            password = effectivePassword,
            clientToken,
            requestUser = true
        };

        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(AuthenticateUrl, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                _log?.Invoke($"[ElyByAuth] Login failed ({(int)resp.StatusCode}): {body}");
                return InterpretElyError(resp.StatusCode, body);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var accessToken = root.GetProperty("accessToken").GetString();
            var returnedClientToken = root.TryGetProperty("clientToken", out var ctEl)
                ? ctEl.GetString() ?? clientToken
                : clientToken;

            if (!root.TryGetProperty("selectedProfile", out var profEl))
                return AuthResult.Fail("Ely.by не вернул игровой профиль.");

            var uuid = (profEl.GetProperty("id").GetString() ?? string.Empty).Replace("-", string.Empty);
            var name = profEl.GetProperty("name").GetString() ?? login;

            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(uuid))
                return AuthResult.Fail("Получен неполный ответ от authserver.ely.by.");

            var account = new AccountProfile
            {
                Id = $"ely-{uuid}",
                Username = name,
                DisplayLogin = login,
                Type = AccountType.ElyBy,
                Uuid = uuid,
                AuthServerUrl = AuthlibInjectorApiUrl,
                LastUsedUtc = DateTime.UtcNow
            };

            var tokens = new AuthTokens
            {
                AccessToken = accessToken,
                ClientToken = returnedClientToken,
                AuthServerUrl = AuthlibInjectorApiUrl
            };

            // Fetch live Ely.by skin metadata (best-effort)
            var skinProfile = await GetProfileAsync(account, tokens, ct);
            if (skinProfile is not null)
            {
                account.SkinUrl = skinProfile.SkinUrl;
                account.SkinModel = skinProfile.SkinModel;
            }

            return AuthResult.Ok(account, tokens);
        }
        catch (HttpRequestException ex)
        {
            _log?.Invoke($"[ElyByAuth] Network error: {ex}");
            return AuthResult.Fail("Сервер authserver.ely.by недоступен. Проверьте подключение к интернету.");
        }
        catch (TaskCanceledException)
        {
            return AuthResult.Fail("Превышено время ожидания ответа от Ely.by.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[ElyByAuth] Unexpected error: {ex}");
            return AuthResult.Fail($"Ошибка авторизации Ely.by: {ex.Message}");
        }
    }

    private async Task<AuthResult> AuthenticateViaOAuth2BrowserAsync(AuthCredentials credentials, CancellationToken ct)
    {
        var clientId = credentials.OAuthClientId?.Trim();
        var clientSecret = credentials.OAuthClientSecret?.Trim();
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            return AuthResult.Fail("Для браузерного Ely.by OAuth2 укажите Client ID и Client Secret вашего приложения Ely.by (или войдите по логину и паролю).");
        }

        const string redirectUri = "http://127.0.0.1:47891/ely-callback/";
        var state = Guid.NewGuid().ToString("N");

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);

        try
        {
            listener.Start();
            var authUrl = $"{OAuthAuthorizeUrl}?client_id={Uri.EscapeDataString(clientId)}" +
                          $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                          $"&response_type=code" +
                          $"&scope={Uri.EscapeDataString("account_info minecraft_server_session")}" +
                          $"&state={state}";

            UrlSecurityGuard.SafeOpenExternalUrl(authUrl);

            var ctxTask = listener.GetContextAsync();
            using var reg = ct.Register(() => { try { listener.Stop(); } catch { } });
            var context = await ctxTask;

            var code = context.Request.QueryString["code"];
            var returnedState = context.Request.QueryString["state"];

            var html = "<html><body style='background:#0B0E1A;color:#E8ECF7;font-family:sans-serif;text-align:center;padding-top:60px'><h2>DL Launcher — Ely.by</h2><p>Авторизация завершена. Вы можете закрыть эту вкладку.</p></body></html>";
            var buf = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buf.Length;
            await context.Response.OutputStream.WriteAsync(buf, ct);
            context.Response.Close();

            if (string.IsNullOrWhiteSpace(code) || returnedState != state)
                return AuthResult.Fail("Авторизация Ely.by OAuth2 была отклонена или повреждена.");

            var tokenForm = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["code"] = code
            };

            using var tokenResp = await _http.PostAsync(OAuthTokenUrl, new FormUrlEncodedContent(tokenForm), ct);
            var tokenBody = await tokenResp.Content.ReadAsStringAsync(ct);
            if (!tokenResp.IsSuccessStatusCode)
                return AuthResult.Fail($"Ошибка обмена токена Ely.by OAuth2 (HTTP {(int)tokenResp.StatusCode}).");

            using var tokenDoc = JsonDocument.Parse(tokenBody);
            var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString()!;
            var refreshToken = tokenDoc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
            var expiresIn = tokenDoc.RootElement.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;

            using var infoReq = new HttpRequestMessage(HttpMethod.Get, AccountInfoUrl);
            infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var infoResp = await _http.SendAsync(infoReq, ct);
            if (!infoResp.IsSuccessStatusCode)
                return AuthResult.Fail("Не удалось загрузить профиль аккаунта Ely.by.");

            using var infoDoc = JsonDocument.Parse(await infoResp.Content.ReadAsStringAsync(ct));
            var username = infoDoc.RootElement.GetProperty("username").GetString() ?? "Player";
            var uuid = (infoDoc.RootElement.GetProperty("uuid").GetString() ?? AccountProfile.GenerateOfflineUuid(username)).Replace("-", string.Empty);

            var account = new AccountProfile
            {
                Id = $"ely-{uuid}",
                Username = username,
                Type = AccountType.ElyBy,
                Uuid = uuid,
                AuthServerUrl = AuthlibInjectorApiUrl,
                TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn),
                LastUsedUtc = DateTime.UtcNow
            };

            var tokens = new AuthTokens
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ClientToken = Guid.NewGuid().ToString("N"),
                ExpiresAtUtc = account.TokenExpiresAtUtc,
                AuthServerUrl = AuthlibInjectorApiUrl
            };

            var skinProfile = await GetProfileAsync(account, tokens, ct);
            if (skinProfile is not null)
            {
                account.SkinUrl = skinProfile.SkinUrl;
                account.SkinModel = skinProfile.SkinModel;
            }

            return AuthResult.Ok(account, tokens);
        }
        catch (HttpListenerException ex)
        {
            _log?.Invoke($"[ElyByAuth] OAuth2 listener error: {ex}");
            return AuthResult.Fail("Не удалось запустить локальный обработчик OAuth2 (порт 47891 занят). Войдите по логину и паролю.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[ElyByAuth] OAuth2 error: {ex}");
            return AuthResult.Fail($"Ошибка Ely.by OAuth2: {ex.Message}");
        }
    }

    public async Task<AuthResult> RefreshAsync(AccountProfile account, AuthTokens currentTokens, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(currentTokens.AccessToken))
            return AuthResult.Fail("Отсутствует токен Ely.by. Выполните вход повторно.");

        try
        {
            var payload = new
            {
                accessToken = currentTokens.AccessToken,
                clientToken = currentTokens.ClientToken
            };

            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(RefreshUrl, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                _log?.Invoke($"[ElyByAuth] Refresh failed ({(int)resp.StatusCode}): {body}");
                return AuthResult.Fail("Сессия Ely.by истекла. Войдите снова.");
            }

            using var doc = JsonDocument.Parse(body);
            var newAccess = doc.RootElement.GetProperty("accessToken").GetString() ?? currentTokens.AccessToken;
            var newClient = doc.RootElement.TryGetProperty("clientToken", out var ctEl)
                ? ctEl.GetString() ?? currentTokens.ClientToken
                : currentTokens.ClientToken;

            var updatedTokens = new AuthTokens
            {
                AccessToken = newAccess,
                RefreshToken = currentTokens.RefreshToken,
                ClientToken = newClient,
                AuthServerUrl = AuthlibInjectorApiUrl
            };

            return AuthResult.Ok(account, updatedTokens);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[ElyByAuth] Refresh error: {ex.Message}");
            return AuthResult.Fail("Не удалось обновить токен Ely.by (сервер недоступен).");
        }
    }

    public async Task<MinecraftProfileInfo?> GetProfileAsync(AccountProfile account, AuthTokens tokens, CancellationToken ct = default)
    {
        try
        {
            var url = string.Format(SkinsTexturesUrlTemplate, Uri.EscapeDataString(account.Username));
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new MinecraftProfileInfo
                {
                    Username = account.Username,
                    Uuid = account.Uuid,
                    SkinModel = account.SkinModel
                };
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            string? skinUrl = null;
            var skinModel = "classic";

            if (doc.RootElement.TryGetProperty("SKIN", out var skinEl))
            {
                if (skinEl.TryGetProperty("url", out var urlEl))
                    skinUrl = urlEl.GetString();

                if (skinEl.TryGetProperty("metadata", out var metaEl) &&
                    metaEl.TryGetProperty("model", out var modelEl) &&
                    string.Equals(modelEl.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
                {
                    skinModel = "slim";
                }
            }

            return new MinecraftProfileInfo
            {
                Username = account.Username,
                Uuid = account.Uuid,
                SkinUrl = skinUrl,
                SkinModel = skinModel
            };
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[ElyByAuth] GetProfile skin lookup error: {ex.Message}");
            return null;
        }
    }

    private static AuthResult InterpretElyError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var errMsg = doc.RootElement.TryGetProperty("errorMessage", out var m) ? m.GetString() ?? "" : "";

            if (errMsg.Contains("two factor", StringComparison.OrdinalIgnoreCase) ||
                errMsg.Contains("totp", StringComparison.OrdinalIgnoreCase))
            {
                return AuthResult.Fail(
                    "Аккаунт защищён двухфакторной аутентификацией (2FA). Введите 6-значный код из приложения.",
                    requiresTwoFactor: true,
                    errorCode: "2FA_REQUIRED");
            }

            if (errMsg.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase))
                return AuthResult.Fail("Неверный логин, пароль или 2FA-код Ely.by.");

            if (!string.IsNullOrWhiteSpace(errMsg))
                return AuthResult.Fail($"Ely.by: {errMsg}");
        }
        catch { /* non-JSON error body */ }

        return status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden
            ? AuthResult.Fail("Неверный логин или пароль Ely.by.")
            : AuthResult.Fail($"Ошибка сервера Ely.by (HTTP {(int)status}).");
    }

    public void Dispose() => _http.Dispose();
}
