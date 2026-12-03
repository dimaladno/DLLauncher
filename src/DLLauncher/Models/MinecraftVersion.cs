using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DLLauncher.Models;

public enum VersionType
{
    Release,
    Snapshot,
    OldBeta,
    OldAlpha
}

public enum LoaderType
{
    Vanilla,
    OptiFine,
    Fabric,
    Forge,
    NeoForge,
    Quilt,
    LiteLoader
}

public sealed class MinecraftVersionEntry
{
    public string Id { get; set; } = string.Empty;
    public VersionType Type { get; set; } = VersionType.Release;
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset ReleaseTime { get; set; }
    public string Sha1 { get; set; } = string.Empty;
    public bool IsInstalled { get; set; }

    public string TypeBadge => Type switch
    {
        VersionType.Release => "Release",
        VersionType.Snapshot => "Snapshot",
        VersionType.OldBeta => "Beta",
        VersionType.OldAlpha => "Alpha",
        _ => "Other"
    };

    public string ReleaseDateFormatted => ReleaseTime.ToString("yyyy-MM-dd");
}

public sealed class LoaderVersionInfo
{
    public LoaderType Loader { get; set; }
    public string MinecraftVersion { get; set; } = string.Empty;
    public string LoaderVersion { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Channel { get; set; } = "Release";
    public bool IsRecommended { get; set; }
    public bool IsCompatible { get; set; } = true;
    public string? DownloadUrl { get; set; }
    public string? MetadataUrl { get; set; }
    public string? ExtraInfo { get; set; }
    public string? Sha1 { get; set; }
}

public sealed class LoaderInstallRequest
{
    public string MinecraftVersion { get; set; } = string.Empty;
    public LoaderVersionInfo SelectedLoader { get; set; } = new();
    public string? YarnVersion { get; set; }
    public string GameDirectory { get; set; } = string.Empty;
    public string ProfileDirectory { get; set; } = string.Empty;
    public string? JavaExecutable { get; set; }
    public bool InstallAsSecondaryMod { get; set; }
}

public sealed class LoaderInstallResult
{
    public bool Success { get; set; }
    public string VersionId { get; set; } = string.Empty;
    public string? VersionJsonPath { get; set; }
    public string? MainClass { get; set; }
    public List<ResolvedLibrary> Libraries { get; set; } = [];
    public List<string> ExtraJvmArgs { get; set; } = [];
    public List<string> ExtraGameArgs { get; set; } = [];
    public string? PlacedModPath { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class ResolvedLibrary
{
    public string Name { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? Sha1 { get; set; }
    public long Size { get; set; }
    public bool IsNative { get; set; }
}

// --- Mojang Piston Meta DTOs ---

public sealed class PistonManifestDto
{
    [JsonPropertyName("latest")]
    public PistonLatestDto? Latest { get; set; }

    [JsonPropertyName("versions")]
    public List<PistonVersionDto> Versions { get; set; } = [];
}

public sealed class PistonLatestDto
{
    [JsonPropertyName("release")]
    public string Release { get; set; } = string.Empty;

    [JsonPropertyName("snapshot")]
    public string Snapshot { get; set; } = string.Empty;
}

public sealed class PistonVersionDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "release";

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("releaseTime")]
    public DateTimeOffset ReleaseTime { get; set; }

    [JsonPropertyName("sha1")]
    public string Sha1 { get; set; } = string.Empty;
}

public sealed class VersionDetailsDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("inheritsFrom")]
    public string? InheritsFrom { get; set; }

    [JsonPropertyName("mainClass")]
    public string MainClass { get; set; } = string.Empty;

    [JsonPropertyName("minecraftArguments")]
    public string? MinecraftArguments { get; set; }

    [JsonPropertyName("arguments")]
    public VersionArgumentsDto? Arguments { get; set; }

    [JsonPropertyName("assetIndex")]
    public AssetIndexDto? AssetIndex { get; set; }

    [JsonPropertyName("assets")]
    public string? Assets { get; set; }

    [JsonPropertyName("downloads")]
    public VersionDownloadsDto? Downloads { get; set; }

    [JsonPropertyName("javaVersion")]
    public JavaVersionRequirementDto? JavaVersion { get; set; }

    [JsonPropertyName("libraries")]
    public List<VersionLibraryDto> Libraries { get; set; } = [];
}

public sealed class VersionArgumentsDto
{
    [JsonPropertyName("game")]
    public List<JsonElement> Game { get; set; } = [];

    [JsonPropertyName("jvm")]
    public List<JsonElement> Jvm { get; set; } = [];
}

public sealed class AssetIndexDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("sha1")]
    public string Sha1 { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;
}

public sealed class VersionDownloadsDto
{
    [JsonPropertyName("client")]
    public DownloadFileDto? Client { get; set; }

    [JsonPropertyName("server")]
    public DownloadFileDto? Server { get; set; }
}

public sealed class DownloadFileDto
{
    [JsonPropertyName("sha1")]
    public string Sha1 { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string? Path { get; set; }
}

public sealed class JavaVersionRequirementDto
{
    [JsonPropertyName("majorVersion")]
    public int MajorVersion { get; set; } = 17;
}

public sealed class VersionLibraryDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("downloads")]
    public LibraryDownloadsDto? Downloads { get; set; }

    [JsonPropertyName("natives")]
    public Dictionary<string, string>? Natives { get; set; }

    [JsonPropertyName("rules")]
    public List<LibraryRuleDto>? Rules { get; set; }
}

public sealed class LibraryDownloadsDto
{
    [JsonPropertyName("artifact")]
    public DownloadFileDto? Artifact { get; set; }

    [JsonPropertyName("classifiers")]
    public Dictionary<string, DownloadFileDto>? Classifiers { get; set; }
}

public sealed class LibraryRuleDto
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "allow";

    [JsonPropertyName("os")]
    public LibraryRuleOsDto? Os { get; set; }
}

public sealed class LibraryRuleOsDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("arch")]
    public string? Arch { get; set; }
}

public sealed class AssetObjectsIndexDto
{
    [JsonPropertyName("objects")]
    public Dictionary<string, AssetObjectDto> Objects { get; set; } = [];
}

public sealed class AssetObjectDto
{
    [JsonPropertyName("hash")]
    public string Hash { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}
