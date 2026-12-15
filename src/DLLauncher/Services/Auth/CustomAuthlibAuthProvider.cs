using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services.Auth;

/// <summary>
/// Custom Authlib / Yggdrasil-compatible authentication strategy.
/// Supports arbitrary server URLs (e.g. https://auth.myserver.com or Blessing Skin / LittleSkin Yggdrasil APIs),
/// discovers X-Authlib-Injector-API-Location headers, handles both /authenticate and /authserver/authenticate,
/// and tolerates non-standard server responses safely.
/// </summary>
public sealed class CustomAuthlibAuthProvider : IAuthProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly Action<string>? _log;

    public AccountType AccountType => AccountType.CustomAuthlib;
    public string DisplayName => "Authlib-сервер (Кастомный)";
    public string Description => "Вход на любой Yggdrasil / Authlib-совместимый сервер (свой проект, LittleSkin, Blessing Skin).";

    public CustomAuthlibAuthProvider(Action<string>? log = null)
    {
        _log = log is null ? null : msg => log(SensitiveDataRedactor.Redact(msg));
        _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(25));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DLLauncher/1.0.0 (by dimaladno)");
    }

    public async Task<AuthResult> AuthenticateAsync(AuthCredentials credentials, CancellationToken ct = default)
    {
        var rawUrl = credentials.AuthServerUrl?.Trim() ?? string.Empty;
        var login = credentials.Username?.Trim() ?? string.Empty;
        var password = credentials.Password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(rawUrl))
            return AuthResult.Fail("Укажите URL Authlib-сервера (например, https://auth.myserver.com).");

        if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            rawUrl = "https://" + rawUrl;
        }

        if (!UrlSecurityGuard.ValidateHttpsUrl(rawUrl, allowLoopbackHttp: true) ||
            !Uri.TryCreate(rawUrl, UriKind.Absolute, out var baseUri))
            return AuthResult.Fail("Authlib-сервер должен использовать защищённый HTTPS (HTTP разрешён только для localhost).");

        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password))
            return AuthResult.Fail("Введите логин и пароль.");

        try
        {
            // Step 1: Discover real Yggdrasil API root via ALI header if present
            var apiRoot = await DiscoverApiLocationAsync(baseUri, ct);
            var clientToken = Guid.NewGuid().ToString("N");

            var payload = new
            {
                username = login,
                password,
                clientToken,
                agent = new { name = "Minecraft", version = 1 },
                requestUser = true
            };

            // Step 2: Try standard Yggdrasil /authserver/authenticate AND direct /authenticate
            var endpoints = BuildAuthenticateEndpoints(apiRoot);
            HttpResponseMessage? lastResp = null;
            string lastBody = string.Empty;

            foreach (var endpoint in endpoints)
            {
                using var reqContent = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                var resp = await _http.PostAsync(endpoint, reqContent, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);

                if (resp.IsSuccessStatusCode)
                {
                    lastResp?.Dispose();
                    lastResp = resp;
                    lastBody = body;
                    break;
                }

                // If 404/405, try the alternate endpoint path; if 401/403 (bad password), stop immediately
                if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                {
                    lastResp?.Dispose();
                    lastResp = resp;
                    lastBody = body;
                    continue;
                }

                lastResp?.Dispose();
                lastResp = resp;
                lastBody = body;
                break;
            }

            using (lastResp)
            {
                if (lastResp is null)
                    return AuthResult.Fail("Не удалось связаться с Authlib-сервером.");

                if (!lastResp.IsSuccessStatusCode)
                {
                    _log?.Invoke($"[CustomAuthlib] Auth failed at {apiRoot} ({(int)lastResp.StatusCode}): {lastBody}");
                    return ParseCustomError(lastResp.StatusCode, lastBody);
                }

                return await ParseSuccessfulAuthAsync(lastBody, apiRoot, login, clientToken, ct);
            }
        }
        catch (HttpRequestException ex)
        {
            _log?.Invoke($"[CustomAuthlib] Network error for {rawUrl}: {ex}");
            return AuthResult.Fail($"Сервер «{baseUri.Host}» недоступен. Проверьте URL и подключение к интернету.");
        }
        catch (TaskCanceledException)
        {
            return AuthResult.Fail($"Превышено время ожидания ответа от {baseUri.Host}.");
        }
        catch (JsonException ex)
        {
            _log?.Invoke($"[CustomAuthlib] Non-JSON response from {rawUrl}: {ex.Message}");
            return AuthResult.Fail("Сервер вернул нестандартный ответ (не JSON). Проверьте, что указан правильный Authlib API URL.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[CustomAuthlib] Unexpected error: {ex}");
            return AuthResult.Fail($"Ошибка Authlib-авторизации: {ex.Message}");
        }
    }

    public async Task<AuthResult> RefreshAsync(AccountProfile account, AuthTokens currentTokens, CancellationToken ct = default)
    {
        var apiRoot = (account.AuthServerUrl ?? currentTokens.AuthServerUrl)?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(apiRoot) || string.IsNullOrWhiteSpace(currentTokens.AccessToken))
            return AuthResult.Fail("Недостаточно данных для обновления сессии Authlib.");

        try
        {
            var payload = new
            {
                accessToken = currentTokens.AccessToken,
                clientToken = currentTokens.ClientToken,
                requestUser = true
            };

            string[] endpoints = apiRoot.EndsWith("/authserver", StringComparison.OrdinalIgnoreCase)
                ? [$"{apiRoot}/refresh"]
                : [$"{apiRoot}/authserver/refresh", $"{apiRoot}/refresh"];

            foreach (var endpoint in endpoints)
            {
                using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync(endpoint, content, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);

                if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                    continue;

                if (!resp.IsSuccessStatusCode)
                    return ParseCustomError(resp.StatusCode, body);

                using var doc = JsonDocument.Parse(body);
                var newToken = doc.RootElement.TryGetProperty("accessToken", out var at) ? at.GetString() : null;
                var newClient = doc.RootElement.TryGetProperty("clientToken", out var ctEl) ? ctEl.GetString() : currentTokens.ClientToken;

                if (string.IsNullOrWhiteSpace(newToken))
                    return AuthResult.Fail("Authlib-сервер вернул пустой accessToken при обновлении.");

                return AuthResult.Ok(account, new AuthTokens
                {
                    AccessToken = newToken,
                    ClientToken = newClient ?? currentTokens.ClientToken,
                    AuthServerUrl = apiRoot
                });
            }

            return AuthResult.Fail("Эндпоинт /refresh не найден на Authlib-сервере.");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[CustomAuthlib] Refresh error: {ex.Message}");
            return AuthResult.Fail($"Не удалось обновить токен Authlib: {ex.Message}");
        }
    }

    public async Task<MinecraftProfileInfo?> GetProfileAsync(AccountProfile account, AuthTokens tokens, CancellationToken ct = default)
    {
        var apiRoot = (account.AuthServerUrl ?? tokens.AuthServerUrl)?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(apiRoot) || string.IsNullOrWhiteSpace(account.Uuid))
            return null;

        try
        {
            var profileUrl = $"{apiRoot}/sessionserver/session/minecraft/profile/{Uri.EscapeDataString(account.Uuid)}";
            using var resp = await _http.GetAsync(profileUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var name = root.TryGetProperty("name", out var nm) ? nm.GetString() ?? account.Username : account.Username;

            string? skinUrl = null;
            var skinModel = "classic";

            if (root.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
            {
                foreach (var prop in props.EnumerateArray())
                {
                    if (!prop.TryGetProperty("name", out var pName) ||
                        !string.Equals(pName.GetString(), "textures", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var base64 = prop.TryGetProperty("value", out var pVal) ? pVal.GetString() : null;
                    if (string.IsNullOrWhiteSpace(base64)) continue;

                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
                    using var texDoc = JsonDocument.Parse(decoded);
                    if (texDoc.RootElement.TryGetProperty("textures", out var textures) &&
                        textures.TryGetProperty("SKIN", out var skinEl))
                    {
                        if (skinEl.TryGetProperty("url", out var uEl))
                            skinUrl = uEl.GetString();
                        if (skinEl.TryGetProperty("metadata", out var mEl) &&
                            mEl.TryGetProperty("model", out var modEl) &&
                            string.Equals(modEl.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
                        {
                            skinModel = "slim";
                        }
                    }
                }
            }

            return new MinecraftProfileInfo
            {
                Username = name,
                Uuid = account.Uuid,
                SkinUrl = skinUrl,
                SkinModel = skinModel
            };
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[CustomAuthlib] GetProfile error: {ex.Message}");
            return null;
        }
    }

    private async Task<AuthResult> ParseSuccessfulAuthAsync(
        string jsonBody, string apiRoot, string login, string fallbackClientToken, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(jsonBody);
        var root = doc.RootElement;

        var accessToken = root.TryGetProperty("accessToken", out var atEl) ? atEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(accessToken))
            return AuthResult.Fail("Ответ сервера не содержит accessToken.");

        var clientToken = root.TryGetProperty("clientToken", out var ctEl)
            ? ctEl.GetString() ?? fallbackClientToken
            : fallbackClientToken;

        // Handle standard selectedProfile OR fallback to first item of availableProfiles
        JsonElement profileEl = default;
        if (root.TryGetProperty("selectedProfile", out var sp) && sp.ValueKind == JsonValueKind.Object)
        {
            profileEl = sp;
        }
        else if (root.TryGetProperty("availableProfiles", out var ap) &&
                 ap.ValueKind == JsonValueKind.Array && ap.GetArrayLength() > 0)
        {
            profileEl = ap[0];
        }

        string username = login;
        string uuid = AccountProfile.GenerateOfflineUuid(login);

        if (profileEl.ValueKind == JsonValueKind.Object)
        {
            if (profileEl.TryGetProperty("name", out var nEl) && !string.IsNullOrWhiteSpace(nEl.GetString()))
                username = nEl.GetString()!;
            if (profileEl.TryGetProperty("id", out var idEl) && !string.IsNullOrWhiteSpace(idEl.GetString()))
                uuid = idEl.GetString()!.Replace("-", string.Empty);
        }

        var hostHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiRoot.ToLowerInvariant())))[..8];
        var account = new AccountProfile
        {
            Id = $"authlib-{hostHash}-{uuid}",
            Username = username,
            DisplayLogin = login,
            Type = AccountType.CustomAuthlib,
            Uuid = uuid,
            AuthServerUrl = apiRoot,
            LastUsedUtc = DateTime.UtcNow
        };

        var tokens = new AuthTokens
        {
            AccessToken = accessToken,
            ClientToken = clientToken,
            AuthServerUrl = apiRoot
        };

        var skinInfo = await GetProfileAsync(account, tokens, ct);
        if (skinInfo is not null)
        {
            account.SkinUrl = skinInfo.SkinUrl;
            account.SkinModel = skinInfo.SkinModel;
        }

        return AuthResult.Ok(account, tokens);
    }

    private async Task<string> DiscoverApiLocationAsync(Uri baseUri, CancellationToken ct)
    {
        var normalized = baseUri.ToString().TrimEnd('/');
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, normalized);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.Headers.TryGetValues("X-Authlib-Injector-API-Location", out var values))
            {
                var location = values.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(location) && Uri.TryCreate(baseUri, location, out var resolved) &&
                    UrlSecurityGuard.ValidateHttpsUrl(resolved.ToString(), allowLoopbackHttp: true))
                    return resolved.ToString().TrimEnd('/');
            }
        }
        catch
        {
            // Continue with user-supplied base URL if ALI discovery probe fails
        }

        return normalized;
    }

    private static string[] BuildAuthenticateEndpoints(string apiRoot)
    {
        if (apiRoot.EndsWith("/authenticate", StringComparison.OrdinalIgnoreCase))
            return [apiRoot];

        if (apiRoot.EndsWith("/authserver", StringComparison.OrdinalIgnoreCase))
            return [$"{apiRoot}/authenticate"];

        // Try direct /authenticate first if user passed a dedicated auth endpoint, else standard /authserver/authenticate
        return [$"{apiRoot}/authserver/authenticate", $"{apiRoot}/authenticate"];
    }

    private static AuthResult ParseCustomError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var msg = doc.RootElement.TryGetProperty("errorMessage", out var em) ? em.GetString()
                    : doc.RootElement.TryGetProperty("message", out var m) ? m.GetString()
                    : doc.RootElement.TryGetProperty("error", out var e) ? e.GetString()
                    : null;

            if (!string.IsNullOrWhiteSpace(msg))
            {
                if (msg.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("invalid username or password", StringComparison.OrdinalIgnoreCase))
                    return AuthResult.Fail("Неверный логин или пароль.");

                return AuthResult.Fail($"Ответ Authlib-сервера: {msg}");
            }
        }
        catch { /* HTML or plain-text error response */ }

        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AuthResult.Fail("Неверный логин или пароль (HTTP 401/403)."),
            HttpStatusCode.NotFound => AuthResult.Fail("Эндпоинт /authenticate не найден на сервере (HTTP 404). Проверьте URL."),
            HttpStatusCode.TooManyRequests => AuthResult.Fail("Слишком много попыток входа. Подождите немного и повторите."),
            >= HttpStatusCode.InternalServerError => AuthResult.Fail($"Внутренняя ошибка Authlib-сервера (HTTP {(int)status})."),
            _ => AuthResult.Fail($"Authlib-сервер отклонил запрос (HTTP {(int)status}).")
        };
    }

    public void Dispose() => _http.Dispose();
}
