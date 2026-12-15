using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;

namespace DLLauncher.Services.Interfaces;

/// <summary>
/// Strategy interface implemented independently by each authentication provider:
/// Offline, Microsoft OAuth (XBL/XSTS), Ely.by, and Custom Authlib-compatible servers.
/// </summary>
public interface IAuthProvider
{
    AccountType AccountType { get; }
    string DisplayName { get; }
    string Description { get; }

    Task<AuthResult> AuthenticateAsync(AuthCredentials credentials, CancellationToken ct = default);

    Task<AuthResult> RefreshAsync(AccountProfile account, AuthTokens currentTokens, CancellationToken ct = default);

    Task<MinecraftProfileInfo?> GetProfileAsync(AccountProfile account, AuthTokens tokens, CancellationToken ct = default);
}

/// <summary>
/// Encrypted credential storage backed by Windows DPAPI (Windows) or AES-256-GCM + 0600 file permissions (Linux/macOS).
/// </summary>
public interface ISecureTokenStore
{
    Task SaveTokensAsync(string accountId, AuthTokens tokens, CancellationToken ct = default);
    Task<AuthTokens?> GetTokensAsync(string accountId, CancellationToken ct = default);
    Task DeleteTokensAsync(string accountId, CancellationToken ct = default);

    Task SaveSecretAsync(string secretKey, string secretValue, CancellationToken ct = default);
    Task<string?> GetSecretAsync(string secretKey, CancellationToken ct = default);
    Task DeleteSecretAsync(string secretKey, CancellationToken ct = default);
    Task<byte[]> GetOrCreateIntegrityKeyAsync(CancellationToken ct = default);
    Task<int> RotateVaultKeyAsync(CancellationToken ct = default);
}

/// <summary>
/// High-level authentication coordinator combining Strategy providers, secure token storage, and account persistence.
/// </summary>
public interface IAuthService
{
    IReadOnlyList<IAuthProvider> Providers { get; }
    IAuthProvider GetProvider(AccountType accountType);

    Task<AuthResult> SignInAsync(AccountType accountType, AuthCredentials credentials, CancellationToken ct = default);
    Task<AuthResult> EnsureValidSessionAsync(AccountProfile account, CancellationToken ct = default);
    Task<AuthTokens?> GetStoredTokensAsync(string accountId, CancellationToken ct = default);
    Task RemoveAccountAsync(string accountId, CancellationToken ct = default);
    Task<MinecraftProfileInfo?> RefreshProfileAsync(AccountProfile account, CancellationToken ct = default);
}

/// <summary>
/// Manages public skin uploading, skin resolution with Steve/Alex fallback, PNG validation,
/// and launch-time skin injection (authlib-injector, CustomSkinLoader, legacy --skinURL).
/// </summary>
public interface ISkinService
{
    (bool IsValid, int Width, int Height, string? ErrorMessage) ValidateSkinPng(byte[] pngBytes);

    Task<ResolvedSkinResult> ResolveSkinAsync(AccountProfile account, bool forceRefresh = false, CancellationToken ct = default);

    Task<SkinUploadResult> UploadSkinAsync(AccountProfile account, string localPngPath, string model, CancellationToken ct = default);

    Task ResetToDefaultSkinAsync(AccountProfile account, string model, CancellationToken ct = default);

    /// <summary>
    /// Fetches any licensed (Mojang), Ely.by, or DL Skin Server player's skin by nickname and saves it to Wardrobe.
    /// </summary>
    Task<(bool Success, WardrobeSkinItem? Item, string Message)> FetchSkinByNicknameAsync(string nickname, CancellationToken ct = default);

    Task<IReadOnlyList<WardrobeSkinItem>> GetWardrobeSkinsAsync(AccountProfile activeAccount, CancellationToken ct = default);

    Task DeleteWardrobeSkinAsync(string filePath, CancellationToken ct = default);

    Task<SkinLaunchInjection> PrepareLaunchSkinInjectionAsync(
        LaunchProfile profile,
        AccountProfile account,
        string gameDir,
        string profileDir,
        CancellationToken ct = default);

    byte[] GenerateDefaultSkinPng(bool slimAlex);
}

/// <summary>
/// MVVM-clean modal dialog launcher so ViewModels never reference Avalonia Windows directly.
/// </summary>
public interface IDialogService
{
    Task<AccountProfile?> ShowAddAccountDialogAsync();
    Task ShowSkinManagerDialogAsync(AccountProfile account);
}
