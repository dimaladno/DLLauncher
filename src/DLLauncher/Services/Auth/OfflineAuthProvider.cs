using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services.Auth;

/// <summary>
/// Offline / Cracked authentication strategy.
/// Validates Minecraft nickname rules and computes deterministic v3 OfflinePlayer UUID locally without network calls.
/// </summary>
public sealed partial class OfflineAuthProvider : IAuthProvider
{
    [GeneratedRegex(@"^[A-Za-z0-9_]{3,16}$")]
    private static partial Regex ValidUsernameRegex();

    public AccountType AccountType => AccountType.Offline;
    public string DisplayName => "Офлайн / Пиратский";
    public string Description => "Локальный профиль только по нику, без пароля. Поддерживает загрузку собственного скина на скин-сервер.";

    public Task<AuthResult> AuthenticateAsync(AuthCredentials credentials, CancellationToken ct = default)
    {
        var nick = credentials.Username?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(nick))
            return Task.FromResult(AuthResult.Fail("Введите игровой никнейм."));

        if (!ValidUsernameRegex().IsMatch(nick))
            return Task.FromResult(AuthResult.Fail("Ник должен содержать от 3 до 16 символов: латиница, цифры или подчёркивание (_)."));

        var uuid = AccountProfile.GenerateOfflineUuid(nick);
        var account = new AccountProfile
        {
            Id = $"offline-{uuid}",
            Username = nick,
            Type = AccountType.Offline,
            Uuid = uuid,
            SkinModel = "classic",
            LastUsedUtc = DateTime.UtcNow
        };

        var tokens = new AuthTokens
        {
            AccessToken = "00000000000000000000000000000000",
            ClientToken = Guid.NewGuid().ToString("N")
        };

        return Task.FromResult(AuthResult.Ok(account, tokens));
    }

    public Task<AuthResult> RefreshAsync(AccountProfile account, AuthTokens currentTokens, CancellationToken ct = default)
        => Task.FromResult(AuthResult.Ok(account, currentTokens));

    public Task<MinecraftProfileInfo?> GetProfileAsync(AccountProfile account, AuthTokens tokens, CancellationToken ct = default)
    {
        return Task.FromResult<MinecraftProfileInfo?>(new MinecraftProfileInfo
        {
            Username = account.Username,
            Uuid = account.Uuid,
            SkinUrl = account.SkinUrl,
            SkinModel = account.SkinModel
        });
    }
}
