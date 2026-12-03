using System;

namespace DLLauncher.Models;

/// <summary>
/// Input payload supplied to an <see cref="Services.Interfaces.IAuthProvider"/>.
/// Different strategies consume only the fields relevant to their authentication flow.
/// </summary>
public sealed class AuthCredentials
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? TwoFactorCode { get; set; }
    public string? AuthServerUrl { get; set; }

    /// <summary>
    /// OAuth2 authorization code (or full redirect URL containing ?code=...) for Microsoft / Ely.by flows.
    /// </summary>
    public string? AuthorizationCode { get; set; }

    /// <summary>
    /// When true on Microsoft or Ely.by, uses browser OAuth2 / Device Code flow instead of password auth.
    /// </summary>
    public bool UseDeviceCodeFlow { get; set; }

    /// <summary>
    /// Optional custom OAuth client ID (e.g., for Microsoft Device Code or Ely.by OAuth2 app).
    /// </summary>
    public string? OAuthClientId { get; set; }

    public string? OAuthClientSecret { get; set; }

    /// <summary>
    /// Callback invoked during Device Code Flow so the UI can present the verification URI and user code.
    /// </summary>
    public Action<DeviceCodePrompt>? OnDeviceCodeReady { get; set; }
}

public sealed record DeviceCodePrompt(
    string UserCode,
    string VerificationUri,
    string Message,
    int ExpiresInSeconds);

/// <summary>
/// Sensitive session credentials persisted exclusively in <see cref="Services.Interfaces.ISecureTokenStore"/>.
/// </summary>
public sealed class AuthTokens
{
    public string AccessToken { get; set; } = string.Empty;
    public string? RefreshToken { get; set; }
    public string ClientToken { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? ExpiresAtUtc { get; set; }
    public string? AuthServerUrl { get; set; }

    public bool IsExpired =>
        ExpiresAtUtc.HasValue && DateTime.UtcNow >= ExpiresAtUtc.Value.AddMinutes(-5);
}

public sealed class AuthResult
{
    public bool Success { get; init; }
    public AccountProfile? Account { get; init; }
    public AuthTokens? Tokens { get; init; }
    public string? ErrorMessage { get; init; }
    public bool RequiresTwoFactor { get; init; }
    public string? ErrorCode { get; init; }

    public static AuthResult Ok(AccountProfile account, AuthTokens tokens) => new()
    {
        Success = true,
        Account = account,
        Tokens = tokens
    };

    public static AuthResult Fail(string message, bool requiresTwoFactor = false, string? errorCode = null) => new()
    {
        Success = false,
        ErrorMessage = message,
        RequiresTwoFactor = requiresTwoFactor,
        ErrorCode = errorCode
    };
}

public sealed class MinecraftProfileInfo
{
    public string Username { get; set; } = string.Empty;
    public string Uuid { get; set; } = string.Empty;
    public string? SkinUrl { get; set; }
    public string SkinModel { get; set; } = "classic";
    public string? CapeUrl { get; set; }
}

public sealed class SkinMetadataDto
{
    public string? SkinUrl { get; set; }
    public string Model { get; set; } = "classic";
    public string? Username { get; set; }
    public string? Uuid { get; set; }
}

public sealed class ResolvedSkinResult
{
    public byte[] PngBytes { get; init; } = [];
    public string? SkinUrl { get; init; }
    public string Model { get; init; } = "classic";
    public bool IsFallbackDefault { get; init; }
    public string SourceDescription { get; init; } = "По умолчанию";
}

public sealed class SkinUploadResult
{
    public bool Success { get; init; }
    public string? SkinUrl { get; init; }
    public string Model { get; init; } = "classic";
    public string? LocalCachePath { get; init; }
    public string? Message { get; init; }
}

public sealed class SkinLaunchInjection
{
    public System.Collections.Generic.List<string> JvmArguments { get; } = [];
    public System.Collections.Generic.List<string> GameArguments { get; } = [];
    public string Summary { get; set; } = string.Empty;
}
