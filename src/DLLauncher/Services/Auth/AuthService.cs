using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services.Auth;

/// <summary>
/// Central authentication coordinator implementing the Strategy pattern over <see cref="IAuthProvider"/>,
/// securing tokens in <see cref="ISecureTokenStore"/> and persisting account metadata in <see cref="ISettingsService"/>.
/// </summary>
public sealed class AuthService : IAuthService
{
    private readonly ISettingsService _settings;
    private readonly ISecureTokenStore _tokenStore;
    private readonly Dictionary<AccountType, IAuthProvider> _providers;
    private readonly LauncherLogger? _logger;
    private readonly string _authLogPath;
    private readonly AuthRateLimiter _rateLimiter = new();

    public IReadOnlyList<IAuthProvider> Providers { get; }

    public AuthService(
        ISettingsService settings,
        ISecureTokenStore tokenStore,
        IEnumerable<IAuthProvider> providers,
        LauncherLogger? logger = null)
    {
        _settings = settings;
        _tokenStore = tokenStore;
        _logger = logger;
        Providers = providers.ToList();
        _providers = Providers.ToDictionary(p => p.AccountType);
        _authLogPath = Path.Combine(settings.LogsDirectory, "auth.log");
    }

    public IAuthProvider GetProvider(AccountType accountType) => _providers[accountType];

    public async Task<AuthResult> SignInAsync(AccountType accountType, AuthCredentials credentials, CancellationToken ct = default)
    {
        var rateKey = $"{accountType}:{(credentials.Username ?? credentials.AuthServerUrl ?? "interactive").Trim().ToLowerInvariant()}";
        if (accountType != AccountType.Offline && !_rateLimiter.TryCheckAllowed(rateKey, out var retryAfter))
        {
            var waitSec = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
            SecurityAuditService.Current?.Record("AUTH_RATE_LIMITED", WarningSeverity.Warning,
                $"Auth attempt rate-limited for {accountType} (cooldown {waitSec}s).");
            return AuthResult.Fail($"Слишком много неудачных попыток входа. Повторите через {waitSec} сек.");
        }

        var provider = GetProvider(accountType);
        Log($"SignIn started via {accountType}...");

        var result = await provider.AuthenticateAsync(credentials, ct);
        if (!result.Success || result.Account is null || result.Tokens is null)
        {
            if (accountType != AccountType.Offline && !result.RequiresTwoFactor)
            {
                _rateLimiter.RecordFailure(rateKey);
                SecurityAuditService.Current?.Record("AUTH_FAILED", WarningSeverity.Warning,
                    $"SignIn failed ({accountType}): {SensitiveDataRedactor.Redact(result.ErrorMessage)}");
            }
            Log($"SignIn failed ({accountType}): {result.ErrorMessage}");
            return result;
        }

        if (accountType != AccountType.Offline)
            _rateLimiter.RecordSuccess(rateKey);
        SecurityAuditService.Current?.Record("AUTH_SUCCESS", WarningSeverity.Info,
            $"Authenticated {accountType} account '{result.Account.Username}'.");

        // Persist sensitive tokens strictly inside encrypted vault
        await _tokenStore.SaveTokensAsync(result.Account.Id, result.Tokens, ct);

        // Merge or insert account into LauncherConfig and make it primary
        foreach (var existing in _settings.Config.Accounts)
            existing.IsPrimary = false;

        var idx = _settings.Config.Accounts.FindIndex(a =>
            a.Id == result.Account.Id ||
            (a.Type == result.Account.Type &&
             string.Equals(a.Uuid, result.Account.Uuid, StringComparison.OrdinalIgnoreCase)));

        result.Account.IsPrimary = true;
        result.Account.LastUsedUtc = DateTime.UtcNow;

        if (idx >= 0)
        {
            // Preserve locally uploaded custom skin path if re-authenticating same account
            result.Account.LocalSkinPath ??= _settings.Config.Accounts[idx].LocalSkinPath;
            result.Account.SkinUrl ??= _settings.Config.Accounts[idx].SkinUrl;
            _settings.Config.Accounts[idx] = result.Account;
        }
        else
        {
            _settings.Config.Accounts.Add(result.Account);
        }

        await _settings.SaveAsync(ct);
        Log($"SignIn succeeded: {result.Account.Username} ({result.Account.Type}, UUID={result.Account.Uuid})");
        return result;
    }

    public async Task<AuthResult> EnsureValidSessionAsync(AccountProfile account, CancellationToken ct = default)
    {
        if (account.Type == AccountType.Offline)
        {
            return AuthResult.Ok(account, new AuthTokens
            {
                AccessToken = "00000000000000000000000000000000"
            });
        }

        var stored = await _tokenStore.GetTokensAsync(account.Id, ct);
        if (stored is null || string.IsNullOrWhiteSpace(stored.AccessToken))
        {
            return AuthResult.Fail($"Нет сохранённого токена для «{account.Username}». Выполните повторный вход.");
        }

        if (!stored.IsExpired)
            return AuthResult.Ok(account, stored);

        if (!NetworkResilience.CheckOnline())
        {
            Log($"Offline mode: using cached session for {account.Username}");
            return AuthResult.Fail($"Нет интернета для обновления сессии «{account.Username}». Используйте офлайн-аккаунт.");
        }

        Log($"Refreshing expired session for {account.Username} ({account.Type})...");
        var provider = GetProvider(account.Type);
        AuthResult refreshed;
        try
        {
            refreshed = await provider.RefreshAsync(account, stored, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var friendly = NetworkResilience.FormatFriendlyError(ex);
            Log($"Session refresh exception for {account.Username}: {ex.Message}");
            return AuthResult.Fail(friendly);
        }

        if (!refreshed.Success || refreshed.Tokens is null)
        {
            Log($"Session refresh failed for {account.Username}: {refreshed.ErrorMessage}");
            return refreshed;
        }

        await _tokenStore.SaveTokensAsync(account.Id, refreshed.Tokens, ct);
        account.TokenExpiresAtUtc = refreshed.Tokens.ExpiresAtUtc;
        if (refreshed.Account is not null)
        {
            account.Username = refreshed.Account.Username;
            account.SkinUrl = refreshed.Account.SkinUrl ?? account.SkinUrl;
            account.SkinModel = refreshed.Account.SkinModel;
        }

        await _settings.SaveAsync(ct);
        Log($"Session refreshed for {account.Username}");
        return AuthResult.Ok(account, refreshed.Tokens);
    }

    public Task<AuthTokens?> GetStoredTokensAsync(string accountId, CancellationToken ct = default)
        => _tokenStore.GetTokensAsync(accountId, ct);

    public async Task RemoveAccountAsync(string accountId, CancellationToken ct = default)
    {
        await _tokenStore.DeleteTokensAsync(accountId, ct);

        if (_settings.Config.Accounts.Count > 1)
        {
            _settings.Config.Accounts.RemoveAll(a => a.Id == accountId);
            if (!_settings.Config.Accounts.Any(a => a.IsPrimary))
                _settings.Config.Accounts[0].IsPrimary = true;

            await _settings.SaveAsync(ct);
        }

        Log($"Removed account {accountId} and wiped vaulted tokens.");
    }

    public async Task<MinecraftProfileInfo?> RefreshProfileAsync(AccountProfile account, CancellationToken ct = default)
    {
        var tokens = await _tokenStore.GetTokensAsync(account.Id, ct) ?? new AuthTokens();
        var profile = await GetProvider(account.Type).GetProfileAsync(account, tokens, ct);
        if (profile is null) return null;

        account.Username = string.IsNullOrWhiteSpace(profile.Username) ? account.Username : profile.Username;
        if (!string.IsNullOrWhiteSpace(profile.SkinUrl))
            account.SkinUrl = profile.SkinUrl;
        account.SkinModel = profile.SkinModel;
        await _settings.SaveAsync(ct);
        return profile;
    }

    public void Log(string message)
    {
        var safe = SensitiveDataRedactor.Redact(message);
        _logger?.Info("Auth", safe);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_authLogPath)!);
            File.AppendAllText(_authLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {safe}{Environment.NewLine}");
        }
        catch
        {
            // Logging failures must never break authentication
        }
    }
}
