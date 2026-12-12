using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace DLLauncher.Models;

public enum ThemeType
{
    // 6 Core Minimalist Themes
    Midnight,
    Nord,
    Dracula,
    Catppuccin,
    TokyoNight,
    Light,

    // 10 Seasonal & Thematic Themes
    Winter,
    Christmas,
    Aurora,
    Summer,
    Autumn,
    Golden,
    Ocean,
    Forest,
    Sakura,
    CyberNight,

    // Legacy aliases preserved for backwards config compatibility
    Spring,
    Space,
    Campfire,
    EndCity,
    Nether,
    DeepDark,
    LushCaves,
    Emerald,
    MinimalOled
}

public enum UiDensity
{
    Compact,
    Comfortable,
    Spacious
}

public enum FontPreset
{
    Manrope,
    Unbounded,
    Rubik,
    Inter
}

public enum AppLanguage
{
    Ru,
    En
}

public enum DownloadMirror
{
    Official,
    BmclApi
}

public enum AccountType
{
    Offline,
    Microsoft,
    ElyBy,
    CustomAuthlib
}

public sealed class LauncherConfig
{
    public int ConfigVersion { get; set; } = 3;
    public GameSettings Game { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public DownloadSettings Downloads { get; set; } = new();
    public LauncherGeneralSettings Launcher { get; set; } = new();
    public List<AccountProfile> Accounts { get; set; } = [AccountProfile.CreateDefault()];
    public List<LaunchProfile> Profiles { get; set; } = [LaunchProfile.CreateDefault()];
    public string SelectedProfileId { get; set; } = "default-vanilla";
    public List<LocalServerConfig> Servers { get; set; } = [];
}

public sealed class GameSettings
{
    public int MinRamMb { get; set; } = 1024;
    public int MaxRamMb { get; set; } = 4096;
    public bool AutoDetectJava { get; set; } = true;
    public string JavaPath { get; set; } = string.Empty;
    public string JvmArguments { get; set; } = "-XX:+UseG1GC -XX:+UnlockExperimentalVMOptions -XX:G1NewSizePercent=20 -XX:G1ReservePercent=20 -XX:MaxGCPauseMillis=50";
    public string GameDirectory { get; set; } = GetDefaultMinecraftDirectory();
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 720;
    public bool Fullscreen { get; set; } = false;

    public static string GetDefaultMinecraftDirectory()
    {
        var baseDir = AppContext.BaseDirectory?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrWhiteSpace(baseDir))
            return Path.Combine(baseDir, "game");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher", "game");
    }
}

public sealed class AppearanceSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ThemeType Theme { get; set; } = ThemeType.Midnight;

    /// <summary>
    /// Optional ID of an active custom player theme stored in data/themes/ (null/empty uses built-in Theme).
    /// </summary>
    public string? CustomThemeId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UiDensity Density { get; set; } = UiDensity.Compact;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppLanguage Language { get; set; } = AppLanguage.Ru;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FontPreset FontPreset { get; set; } = FontPreset.Manrope;

    public bool AnimationsEnabled { get; set; } = true;
    public bool LowGpuMode { get; set; } = false;
    public bool AutoDetectHardware { get; set; } = true;
    public bool HasAppliedHardwarePreset { get; set; } = false;
    public int TargetFps { get; set; } = 60;
    public double CardOpacity { get; set; } = 0.85;
    public bool BlurEnabled { get; set; } = true;
}

public sealed class DownloadSettings
{
    public int MaxConcurrentDownloads { get; set; } = 8;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DownloadMirror Mirror { get; set; } = DownloadMirror.Official;
}

public sealed class LauncherGeneralSettings
{
    public bool AutoStartWithOs { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool CloseLauncherOnGameStart { get; set; } = false;
    public bool MinimizeToTray { get; set; } = false;
    public string CurseForgeApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Base URL of the public DL Skin Server (supports REST /api/skins, Yggdrasil /yggdrasil, and CSL /csl).
    /// Defaults to local companion DLLauncher.SkinServer instance; can be pointed to https://skins.myserver.com.
    /// </summary>
    public string SkinServerUrl { get; set; } = "http://localhost:5180";

    /// <summary>
    /// Automatically inject authlib-injector / CustomSkinLoader config on game launch so other players see skins.
    /// </summary>
    public bool EnableSkinInjection { get; set; } = true;

    /// <summary>
    /// Tracks whether the player completed the interactive first-run Setup / Onboarding wizard.
    /// </summary>
    public bool HasCompletedOnboarding { get; set; } = false;

    /// <summary>
    /// Version tag skipped by the user in the auto-update dialog (e.g. "3.3.0").
    /// </summary>
    public string? SkippedUpdateVersion { get; set; }
}

public sealed class AccountProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "DL";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AccountType Type { get; set; } = AccountType.Offline;

    public string Uuid { get; set; } = GenerateOfflineUuid("DL");
    public bool IsPrimary { get; set; }
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Custom Yggdrasil / Authlib server URL (for CustomAuthlib and Ely.by accounts).
    /// Sensitive tokens are NEVER persisted here — they live in ISecureTokenStore.
    /// </summary>
    public string? AuthServerUrl { get; set; }

    /// <summary>
    /// Optional login/email label for display in the account list.
    /// </summary>
    public string? DisplayLogin { get; set; }

    /// <summary>
    /// Public URL of the active skin texture (PNG 64x64 or 64x32).
    /// </summary>
    public string? SkinUrl { get; set; }

    /// <summary>
    /// Minecraft player model variant: "classic" (Steve) or "slim" (Alex).
    /// </summary>
    public string SkinModel { get; set; } = "classic";

    /// <summary>
    /// Optional cached local PNG path for instant preview & offline fallback.
    /// </summary>
    public string? LocalSkinPath { get; set; }

    public DateTime? TokenExpiresAtUtc { get; set; }

    [JsonIgnore]
    public string AvatarInitials =>
        string.IsNullOrWhiteSpace(Username)
            ? "DL"
            : Username.Length >= 2 ? Username[..2].ToUpperInvariant() : Username.ToUpperInvariant();

    [JsonIgnore]
    public string TypeDisplayName => Type switch
    {
        AccountType.Microsoft => "Microsoft",
        AccountType.ElyBy => "Ely.by",
        AccountType.CustomAuthlib => "Authlib",
        _ => "Offline"
    };

    [JsonIgnore]
    public string TypeBadgeColor => Type switch
    {
        AccountType.Microsoft => "#4ADE80",
        AccountType.ElyBy => "#38E1FF",
        AccountType.CustomAuthlib => "#FBBF24",
        _ => "#A78BFA"
    };

    [JsonIgnore]
    public string ShortUuid => string.IsNullOrWhiteSpace(Uuid)
        ? "—"
        : Uuid.Length > 12 ? $"{Uuid[..8]}…{Uuid[^4..]}" : Uuid;

    public static string GenerateRandomNickname()
    {
        var number = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        return $"DL_{number}";
    }

    public static AccountProfile CreateDefault()
    {
        var username = GenerateRandomNickname();
        var uuid = GenerateOfflineUuid(username);
        return new()
        {
            Id = $"offline-{uuid}",
            Username = username,
            Type = AccountType.Offline,
            Uuid = uuid,
            IsPrimary = true,
            SkinModel = "classic",
            LastUsedUtc = DateTime.UtcNow
        };
    }

    public static string GenerateOfflineUuid(string username)
    {
        var input = System.Text.Encoding.UTF8.GetBytes($"OfflinePlayer:{username}");
        var hash = System.Security.Cryptography.MD5.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0f) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash).ToString("N");
    }
}

public sealed class LaunchProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "DL Default";
    public string MinecraftVersion { get; set; } = "1.21.4";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoaderType PrimaryLoader { get; set; } = LoaderType.Vanilla;

    public string? PrimaryLoaderVersion { get; set; }
    public string? YarnVersion { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoaderType? SecondaryLoader { get; set; }

    public string? SecondaryLoaderVersion { get; set; }
    public int? CustomMaxRamMb { get; set; }
    public string? CustomJavaPath { get; set; }
    public string? CustomJvmArgs { get; set; }
    public string? ProfileDirectoryName { get; set; }
    public DateTime LastPlayedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string LoaderSummary => SecondaryLoader.HasValue
        ? $"{PrimaryLoader} + {SecondaryLoader.Value}"
        : PrimaryLoader.ToString();

    public static LaunchProfile CreateDefault() => new()
    {
        Id = "default-vanilla",
        Name = "DL Space",
        MinecraftVersion = "1.21.4",
        PrimaryLoader = LoaderType.Vanilla,
        ProfileDirectoryName = "default"
    };
}
